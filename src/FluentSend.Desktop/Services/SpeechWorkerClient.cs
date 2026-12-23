using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading.Channels;
using FluentSend.Core.Diagnostics;
using FluentSend.Core.Voice;

namespace FluentSend.Desktop.Services;

/// <summary>
/// Manages the out-of-process <c>FluentSend.SpeechWorker.exe</c> lifecycle over a
/// current-user-only Named Pipe, isolating native ONNX inference crashes and memory.
/// </summary>
internal sealed class SpeechWorkerClient : ISpeechEngine, IDisposable
{
    public const string DefaultEngineId = "sherpa-onnx-cpu";

    private readonly string _workerExecutablePath;
    private readonly string _modelsRootDirectory;
    private readonly IDiagnosticLog? _diagnostics;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private Process? _process;
    private NamedPipeServerStream? _pipe;
    private string? _loadedModelDir;
    private int _loadedThreads;
    private bool _disposed;

    public SpeechWorkerClient(
        string? workerExecutablePath = null,
        string? modelsRootDirectory = null,
        IDiagnosticLog? diagnostics = null)
    {
        _workerExecutablePath = workerExecutablePath ?? Path.Combine(AppContext.BaseDirectory, "FluentSend.SpeechWorker.exe");
        _modelsRootDirectory = modelsRootDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FluentSend", "Models");
        _diagnostics = diagnostics;
    }

    public string EngineId => DefaultEngineId;
    public string ModelsRootDirectory => _modelsRootDirectory;

    public SpeechEngineCapabilities Capabilities { get; } = new(
        Kind: SpeechEngineKind.Local,
        SupportsStreaming: true,
        SupportsPartialTranscripts: true,
        SupportsVoiceActivityDetection: false,
        SupportsOffline: true,
        SupportedLanguages: [VoiceLanguage.Auto, VoiceLanguage.English, VoiceLanguage.Hindi, VoiceLanguage.Hinglish],
        MaxClipDuration: null);

    public async Task<SpeechEngineHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
            return new SpeechEngineHealth(SpeechEngineStatus.Unavailable, EngineId, ReasonCode: "disposed");
        if (!File.Exists(_workerExecutablePath))
            return new SpeechEngineHealth(SpeechEngineStatus.Unavailable, EngineId, ReasonCode: "worker_missing");

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_pipe is null || !_pipe.IsConnected || _process is null || _process.HasExited)
            {
                var hasModel = FindInstalledModelDirectory() is not null;
                return new SpeechEngineHealth(
                    hasModel ? SpeechEngineStatus.Uninitialized : SpeechEngineStatus.Unavailable,
                    EngineId,
                    ReasonCode: hasModel ? "worker_idle" : "model_not_installed");
            }

            var response = await SendLockedAsync(new SpeechWorkerMessage(SpeechWorkerCommands.Health, RequestId: NewId()), cancellationToken)
                .ConfigureAwait(false);
            return ParseHealth(response);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            CleanupLocked();
            _diagnostics?.Record(DiagnosticLevel.Warning, "speech_worker", "health_check_failed");
            return new SpeechEngineHealth(SpeechEngineStatus.Faulted, EngineId, ReasonCode: "ipc_error");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SpeechEngineHealth> EnsureModelLoadedAsync(string modelDirectory, int threads = 0, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureConnectedLockedAsync(cancellationToken).ConfigureAwait(false);
            var response = await SendLockedAsync(new SpeechWorkerMessage(
                SpeechWorkerCommands.LoadModel,
                RequestId: NewId(),
                ModelDir: modelDirectory,
                Threads: threads), cancellationToken).ConfigureAwait(false);
            var health = ParseHealth(response);
            if (health.Status == SpeechEngineStatus.Ready)
            {
                _loadedModelDir = modelDirectory;
                _loadedThreads = threads;
                _diagnostics?.Record(DiagnosticLevel.Info, "speech_worker", "model_loaded");
            }
            else
            {
                _diagnostics?.Record(DiagnosticLevel.Warning, "speech_worker", health.ReasonCode ?? "model_load_failed");
            }
            return health;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IStreamingSpeechSession> StartStreamingAsync(VoiceLanguage language, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureConnectedLockedAsync(cancellationToken).ConfigureAwait(false);
            if (_loadedModelDir is null)
            {
                var installed = FindInstalledModelDirectory()
                    ?? throw new InvalidOperationException("No verified local speech model is installed.");
                var loaded = await SendLockedAsync(new SpeechWorkerMessage(
                    SpeechWorkerCommands.LoadModel,
                    RequestId: NewId(),
                    ModelDir: installed,
                    Threads: _loadedThreads), cancellationToken).ConfigureAwait(false);
                var health = ParseHealth(loaded);
                if (health.Status != SpeechEngineStatus.Ready)
                    throw new InvalidOperationException($"Local speech model failed to load ({health.ReasonCode ?? health.Status.ToString()}).");
                _loadedModelDir = installed;
            }

            var sessionId = NewId();
            var langCode = language switch
            {
                VoiceLanguage.English => "en",
                VoiceLanguage.Hindi => "hi",
                VoiceLanguage.Hinglish => "hinglish",
                _ => "auto"
            };
            var response = await SendLockedAsync(new SpeechWorkerMessage(
                SpeechWorkerCommands.StartSession,
                RequestId: NewId(),
                SessionId: sessionId,
                Language: langCode), cancellationToken).ConfigureAwait(false);
            if (response.Type != SpeechWorkerCommands.ResponseOk)
                throw new InvalidOperationException($"Could not start speech session ({response.ReasonCode ?? "unknown"}).");

            return new WorkerStreamingSession(this, sessionId, language);
        }
        finally
        {
            _gate.Release();
        }
    }

    private string? FindInstalledModelDirectory()
    {
        if (!Directory.Exists(_modelsRootDirectory)) return null;
        return Directory.EnumerateFiles(_modelsRootDirectory, ModelPackVerifier.ManifestFileName, SearchOption.AllDirectories)
            .Select(Path.GetDirectoryName)
            .FirstOrDefault(dir => dir is not null);
    }

    private async Task EnsureConnectedLockedAsync(CancellationToken cancellationToken)
    {
        if (_pipe is { IsConnected: true } && _process is { HasExited: false })
            return;

        CleanupLocked();
        if (!File.Exists(_workerExecutablePath))
            throw new FileNotFoundException("Speech worker executable not found.", _workerExecutablePath);

        var pipeName = "FluentSendSpeech_" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        var startInfo = new ProcessStartInfo(_workerExecutablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(_workerExecutablePath) ?? AppContext.BaseDirectory
        };
        startInfo.ArgumentList.Add("--pipe");
        startInfo.ArgumentList.Add(pipeName);

        Process process;
        try
        {
            process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Failed to start FluentSend.SpeechWorker.");
        }
        catch
        {
            server.Dispose();
            throw;
        }

        using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectTimeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await server.WaitForConnectionAsync(connectTimeout.Token).ConfigureAwait(false);
        }
        catch
        {
            server.Dispose();
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            process.Dispose();
            throw;
        }

        _pipe = server;
        _process = process;
        _diagnostics?.Record(DiagnosticLevel.Info, "speech_worker", "connected");
    }

    private async Task<SpeechWorkerMessage> SendLockedAsync(SpeechWorkerMessage message, CancellationToken cancellationToken)
    {
        if (_pipe is null || !_pipe.IsConnected)
            throw new IOException("Speech worker pipe is disconnected.");

        await SpeechWorkerProtocol.WriteAsync(_pipe, message, cancellationToken).ConfigureAwait(false);
        return await SpeechWorkerProtocol.ReadAsync(_pipe, cancellationToken).ConfigureAwait(false)
            ?? throw new EndOfStreamException("Speech worker closed the IPC pipe unexpectedly.");
    }

    private SpeechEngineHealth ParseHealth(SpeechWorkerMessage response)
    {
        if (!Enum.TryParse<SpeechEngineStatus>(response.Status, ignoreCase: true, out var status))
            status = SpeechEngineStatus.Faulted;
        return new SpeechEngineHealth(status, response.EngineId ?? EngineId, response.ModelId, response.ReasonCode);
    }

    private void CleanupLocked()
    {
        _pipe?.Dispose();
        _pipe = null;
        if (_process is not null)
        {
            try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
            _process.Dispose();
            _process = null;
        }
    }

    private static string NewId() => Guid.NewGuid().ToString("N");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _gate.Wait();
        try
        {
            if (_pipe is { IsConnected: true })
            {
                try
                {
                    SpeechWorkerProtocol.WriteAsync(_pipe, new SpeechWorkerMessage(SpeechWorkerCommands.Shutdown, RequestId: NewId()))
                        .GetAwaiter().GetResult();
                }
                catch { }
            }
            CleanupLocked();
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private sealed class WorkerStreamingSession(
        SpeechWorkerClient owner,
        string sessionId,
        VoiceLanguage language) : IStreamingSpeechSession
    {
        private readonly Channel<SpeechTranscriptSegment> _segments =
            Channel.CreateUnbounded<SpeechTranscriptSegment>(new UnboundedChannelOptions { SingleWriter = true });
        private bool _ended;

        public ChannelReader<SpeechTranscriptSegment> Segments => _segments.Reader;

        public async ValueTask WriteAudioAsync(ReadOnlyMemory<byte> pcm16Mono16k, CancellationToken cancellationToken = default)
        {
            if (_ended || pcm16Mono16k.IsEmpty) return;
            var base64 = Convert.ToBase64String(pcm16Mono16k.Span);
            await owner._gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_ended) return;
                var response = await owner.SendLockedAsync(new SpeechWorkerMessage(
                    SpeechWorkerCommands.AudioChunk,
                    RequestId: NewId(),
                    SessionId: sessionId,
                    PcmBase64: base64), cancellationToken).ConfigureAwait(false);
                if (response.Type == SpeechWorkerCommands.ResponseSegment && !string.IsNullOrEmpty(response.Text))
                {
                    _segments.Writer.TryWrite(new SpeechTranscriptSegment(
                        response.Text, IsFinal: false, language, response.LatencyMs, response.EngineId));
                }
                else if (response.Type == SpeechWorkerCommands.ResponseError)
                {
                    throw new InvalidOperationException($"Speech worker rejected audio chunk ({response.ReasonCode ?? "unknown"}).");
                }
            }
            finally
            {
                owner._gate.Release();
            }
        }

        public async Task<SpeechTranscriptSegment?> CompleteAsync(CancellationToken cancellationToken = default)
        {
            if (_ended) return null;
            _ended = true;
            await owner._gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var response = await owner.SendLockedAsync(new SpeechWorkerMessage(
                    SpeechWorkerCommands.CompleteSession,
                    RequestId: NewId(),
                    SessionId: sessionId), cancellationToken).ConfigureAwait(false);
                if (response.Type == SpeechWorkerCommands.ResponseError)
                    throw new InvalidOperationException($"Speech worker failed to finalize ({response.ReasonCode ?? "unknown"}).");

                SpeechTranscriptSegment? final = null;
                if (!string.IsNullOrEmpty(response.Text))
                {
                    final = new SpeechTranscriptSegment(response.Text, IsFinal: true, language, response.LatencyMs, response.EngineId);
                    _segments.Writer.TryWrite(final);
                }
                return final;
            }
            finally
            {
                owner._gate.Release();
                _segments.Writer.TryComplete();
            }
        }

        public async Task CancelAsync()
        {
            if (_ended) return;
            _ended = true;
            try
            {
                await owner._gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (owner._pipe is { IsConnected: true })
                    {
                        await owner.SendLockedAsync(new SpeechWorkerMessage(
                            SpeechWorkerCommands.CancelSession,
                            RequestId: NewId(),
                            SessionId: sessionId), CancellationToken.None).ConfigureAwait(false);
                    }
                }
                finally
                {
                    owner._gate.Release();
                }
            }
            catch { }
            finally
            {
                _segments.Writer.TryComplete();
            }
        }

        public async ValueTask DisposeAsync() => await CancelAsync().ConfigureAwait(false);
    }
}
