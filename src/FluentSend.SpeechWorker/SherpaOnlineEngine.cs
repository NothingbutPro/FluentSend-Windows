using System.Buffers.Binary;
using System.Security.Cryptography;
using FluentSend.Core.Voice;
using SherpaOnnx;

namespace FluentSend.SpeechWorker;

/// <summary>
/// Manages a CPU-only sherpa-onnx streaming transducer model inside the isolated worker process.
/// Zero audio or transcript persistence.
/// </summary>
internal sealed class SherpaOnlineEngine : IDisposable
{
    public const string Id = "sherpa-onnx-cpu";
    private const int SampleRate = VoiceClip.SampleRate;
    private const int FlushSilenceSamples = SampleRate * 7 / 10; // 700 ms encoder flush tail

    private readonly Lock _gate = new();
    private OnlineRecognizer? _recognizer;
    private OnlineStream? _activeStream;
    private string? _activeSessionId;
    private string _lastPartial = "";
    private string? _loadedModelId;
    private SpeechEngineStatus _status = SpeechEngineStatus.Uninitialized;
    private string? _reasonCode = "model_not_loaded";

    public SpeechEngineHealth Health()
    {
        lock (_gate)
            return new SpeechEngineHealth(_status, Id, _loadedModelId, _reasonCode);
    }

    public SpeechEngineHealth LoadModel(string modelDirectory, int requestedThreads)
    {
        lock (_gate)
        {
            CancelActiveLocked();
            UnloadLocked();
            _status = SpeechEngineStatus.Loading;
            _reasonCode = null;

            var manifestPath = Path.Combine(modelDirectory, ModelPackVerifier.ManifestFileName);
            if (!File.Exists(manifestPath))
            {
                _status = SpeechEngineStatus.Unavailable;
                _reasonCode = "manifest_missing";
                return new SpeechEngineHealth(_status, Id, null, _reasonCode);
            }

            ModelPackManifest manifest;
            try
            {
                manifest = ModelPackVerifier.LoadManifest(manifestPath);
            }
            catch
            {
                _status = SpeechEngineStatus.Faulted;
                _reasonCode = "manifest_invalid";
                return new SpeechEngineHealth(_status, Id, null, _reasonCode);
            }

            if (!string.Equals(manifest.Runtime, "sherpa-onnx", StringComparison.Ordinal))
            {
                _status = SpeechEngineStatus.Unavailable;
                _reasonCode = "runtime_mismatch";
                return new SpeechEngineHealth(_status, Id, manifest.ModelId, _reasonCode);
            }

            var errors = ModelPackVerifier.VerifyDirectory(manifest, modelDirectory);
            if (errors.Count > 0)
            {
                _status = SpeechEngineStatus.Faulted;
                _reasonCode = "model_verification_failed";
                return new SpeechEngineHealth(_status, Id, manifest.ModelId, _reasonCode);
            }

            string? RolePath(string role) => manifest.Files
                .FirstOrDefault(f => string.Equals(f.Role, role, StringComparison.OrdinalIgnoreCase)) is { } entry
                && ModelPackVerifier.TryValidateRelativePath(entry.Path, out var rel)
                ? Path.Combine(modelDirectory, rel.Replace('/', Path.DirectorySeparatorChar))
                : null;

            var encoder = RolePath("encoder");
            var decoder = RolePath("decoder");
            var joiner = RolePath("joiner");
            var tokens = RolePath("tokens");
            if (encoder is null || decoder is null || joiner is null || tokens is null)
            {
                _status = SpeechEngineStatus.Unavailable;
                _reasonCode = "unsupported_model_layout";
                return new SpeechEngineHealth(_status, Id, manifest.ModelId, _reasonCode);
            }

            try
            {
                var threads = Math.Clamp(requestedThreads <= 0 ? Math.Max(1, Environment.ProcessorCount / 2) : requestedThreads,
                    1, Math.Max(1, Environment.ProcessorCount));
                var config = new OnlineRecognizerConfig();
                config.FeatConfig.SampleRate = SampleRate;
                config.FeatConfig.FeatureDim = 80;
                config.ModelConfig.Transducer.Encoder = encoder;
                config.ModelConfig.Transducer.Decoder = decoder;
                config.ModelConfig.Transducer.Joiner = joiner;
                config.ModelConfig.Tokens = tokens;
                config.ModelConfig.Provider = "cpu";
                config.ModelConfig.NumThreads = threads;
                config.EnableEndpoint = 0;
                config.DecodingMethod = "greedy_search";

                var recognizer = new OnlineRecognizer(config);
                using (var probe = recognizer.CreateStream())
                {
                    if (probe.Handle == IntPtr.Zero)
                    {
                        recognizer.Dispose();
                        throw new InvalidOperationException("Recognizer stream probe failed.");
                    }
                }

                _recognizer = recognizer;
                _loadedModelId = manifest.ModelId;
                _status = SpeechEngineStatus.Ready;
                _reasonCode = null;
            }
            catch
            {
                _status = SpeechEngineStatus.Faulted;
                _reasonCode = "model_load_failed";
            }

            return new SpeechEngineHealth(_status, Id, _loadedModelId, _reasonCode);
        }
    }

    public void Unload()
    {
        lock (_gate)
        {
            CancelActiveLocked();
            UnloadLocked();
        }
    }

    public string? StartSession(string sessionId, string? language)
    {
        lock (_gate)
        {
            if (_recognizer is null || _status != SpeechEngineStatus.Ready)
                return "model_not_ready";

            CancelActiveLocked();
            var stream = _recognizer.CreateStream();
            if (stream.Handle == IntPtr.Zero)
            {
                stream.Dispose();
                return "stream_create_failed";
            }

            if (!string.IsNullOrWhiteSpace(language) && !string.Equals(language, "auto", StringComparison.OrdinalIgnoreCase))
            {
                try { stream.SetOption("language", language); }
                catch
                {
                    // Not all exported models accept a runtime language option.
                }
            }

            _activeStream = stream;
            _activeSessionId = sessionId;
            _lastPartial = "";
            return null;
        }
    }

    public (string? Partial, string? Error) PushAudio(string sessionId, string pcmBase64)
    {
        byte[]? pcmBytes = null;
        try
        {
            pcmBytes = Convert.FromBase64String(pcmBase64);
            if (pcmBytes.Length == 0 || pcmBytes.Length % 2 != 0)
                return (null, "invalid_pcm_frame");

            var sampleCount = pcmBytes.Length / 2;
            var samples = new float[sampleCount];
            for (var i = 0; i < sampleCount; i++)
                samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcmBytes.AsSpan(i * 2)) / 32768f;

            lock (_gate)
            {
                if (_recognizer is null || _activeStream is null || _activeSessionId != sessionId)
                    return (null, "session_not_active");

                _activeStream.AcceptWaveform(SampleRate, samples);
                while (_recognizer.IsReady(_activeStream))
                    _recognizer.Decode(_activeStream);

                var text = _recognizer.GetResult(_activeStream).Text.Trim();
                if (text.Length > 0 && !string.Equals(text, _lastPartial, StringComparison.Ordinal))
                {
                    _lastPartial = text;
                    return (text, null);
                }
                return (null, null);
            }
        }
        catch (FormatException)
        {
            return (null, "invalid_base64");
        }
        finally
        {
            if (pcmBytes is not null) CryptographicOperations.ZeroMemory(pcmBytes);
        }
    }

    public (string? FinalText, string? Error) CompleteSession(string sessionId)
    {
        lock (_gate)
        {
            if (_recognizer is null || _activeStream is null || _activeSessionId != sessionId)
                return (null, "session_not_active");

            try
            {
                var silence = new float[FlushSilenceSamples];
                _activeStream.AcceptWaveform(SampleRate, silence);
                _activeStream.InputFinished();
                while (_recognizer.IsReady(_activeStream))
                    _recognizer.Decode(_activeStream);
                var text = _recognizer.GetResult(_activeStream).Text.Trim();
                return (text, null);
            }
            finally
            {
                CancelActiveLocked();
            }
        }
    }

    public void CancelSession(string sessionId)
    {
        lock (_gate)
        {
            if (_activeSessionId == sessionId)
                CancelActiveLocked();
        }
    }

    private void CancelActiveLocked()
    {
        _activeStream?.Dispose();
        _activeStream = null;
        _activeSessionId = null;
        _lastPartial = "";
    }

    private void UnloadLocked()
    {
        _recognizer?.Dispose();
        _recognizer = null;
        _loadedModelId = null;
        _status = SpeechEngineStatus.Uninitialized;
        _reasonCode = "model_not_loaded";
    }

    public void Dispose()
    {
        lock (_gate)
        {
            CancelActiveLocked();
            UnloadLocked();
        }
    }
}
