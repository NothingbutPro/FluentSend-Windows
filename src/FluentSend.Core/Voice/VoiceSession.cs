using System.ComponentModel;
using System.Diagnostics;
using FluentSend.Core.Authentication;
using FluentSend.Core.Presentation;
using FluentSend.Core.Rewrite;

namespace FluentSend.Core.Voice;

public enum VoiceState { Idle, Starting, Recording, Stopping, Captured, Processing, Preview, Cancelled, Error }

public sealed class VoiceSession(IMicrophoneCapture microphone, ISpeechTranscriptionClient? transcription,
    IClipboardService clipboard, IRewriteService? polish = null, TimeSpan? recordingLimit = null,
    bool transcribeOnStop = false) : INotifyPropertyChanged
{
    public const int WaveformBarCount = VoiceWaveform.BarCount;
    private readonly TimeSpan _limit = recordingLimit ?? TimeSpan.FromSeconds(VoiceClip.MaxSeconds);
    private Recording? _recording;
    private VoiceClip? _clip;
    private CancellationTokenSource? _processing;
    private TimeSpan _duration;
    private bool _liveAvailable;
    private bool _captureFailed;
    private string _transcript = "";

    public event PropertyChangedEventHandler? PropertyChanged;
    public VoiceState State { get; private set; }
    public bool IsRecording => State == VoiceState.Recording;
    public bool CanStart => _recording is null && _processing is null;
    public bool CanRetryRecording => CanStart && State == VoiceState.Error && _captureFailed;
    public bool CanStop => _recording is { StopRequested: false };
    public bool CanChooseLanguage => CanStart || CanStop;
    public bool CanCancel => _recording is { Discard: false } || _clip is not null ||
        _processing is { IsCancellationRequested: false };
    public bool CanTranscribe => CanStart && _clip is not null && _liveAvailable && transcription is not null;
    public bool CanCopy => State == VoiceState.Preview && !string.IsNullOrWhiteSpace(Transcript);
    public bool CanPolish => CanCopy && _liveAvailable && polish is not null && Transcript.Length <= RewriteLimits.LiveMaxInputLength;
    public bool IsTranscriptReadOnly => State != VoiceState.Preview;
    public VoiceLanguage Language { get; set; } = VoiceLanguage.English;
    public string InputName { get; private set; } = "Windows default microphone";
    public string Message { get; private set; } = "Ready to record.";
    public string RawTranscript { get; private set; } = "";
    public string TranscriptionDiagnostic { get; private set; } = "";
    public bool HasTranscriptionDiagnostic => TranscriptionDiagnostic.Length > 0;
    public string Elapsed => (_recording?.Clock.Elapsed ?? _duration).ToString(@"mm\:ss");

    public string Transcript
    {
        get => _transcript;
        set
        {
            if (IsTranscriptReadOnly || _transcript == value) return;
            _transcript = value;
            Notify();
        }
    }

    public void SetLiveAvailable(bool available)
    {
        if (_liveAvailable == available) return;
        _liveAvailable = available;
        if (!available && _clip is not null) { Cancel(); return; }
        Notify();
    }

    public void RefreshInput()
    {
        if (!CanStart) return;
        InputName = microphone.DefaultInputName() ?? "No default microphone found";
        Notify();
    }

    public Task RetryRecordingAsync() => CanRetryRecording ? RecordAsync() : Task.CompletedTask;

    // Copy recent normalized levels in chronological order, padding unused bars with zeros.
    public void CopyWaveformLevels(Span<float> destination)
    {
        destination.Clear();
        if (IsRecording && _recording is { } recording)
            recording.Waveform.CopyLevels(destination);
    }

    public async Task RecordAsync()
    {
        if (!CanStart) return;
        DiscardClip();
        using var cancellation = new CancellationTokenSource(_limit);
        var recording = new Recording(cancellation);
        var context = SynchronizationContext.Current;
        _recording = recording;
        _captureFailed = false;
        _duration = TimeSpan.Zero;
        _transcript = "";
        RawTranscript = "";
        TranscriptionDiagnostic = "";
        State = VoiceState.Starting;
        Message = "Opening the microphone…";
        Notify();

        VoiceClip? captured = null;
        try
        {
            captured = await microphone.RecordAsync(name =>
            {
                if (context is null || ReferenceEquals(context, SynchronizationContext.Current))
                    Started(name);
                else
                    context.Post(_ => Started(name), null);
            }, recording.Waveform.Observe, cancellation.Token);
            recording.Clock.Stop();
            if (recording.Discard) return;
            if (captured.Pcm16Mono.Length < VoiceClip.MinimumBytes)
            {
                State = VoiceState.Error;
                Message = "Hold a little longer. A recording needs at least 0.3 seconds of audio.";
                return;
            }

            _duration = captured.Duration;
            var limit = recording.StopRequested ? "" : "Recording limit reached. ";
            State = VoiceState.Captured;
            if (_liveAvailable && transcription is not null)
            {
                _clip = captured;
                captured = null;
                Message = limit + "Recording ready. Choose Transcribe to send it to FluentSend for speech recognition.";
            }
            else
            {
                Message = limit + "Audio discarded. Pair this PC and turn off local mock mode to transcribe.";
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            State = VoiceState.Cancelled;
            Message = "Recording stopped before the microphone was ready.";
        }
        catch (VoiceCaptureException error)
        {
            State = VoiceState.Error;
            Message = error.Failure switch
            {
                VoiceFailure.NoDevice => "Connect a microphone and choose it as your default Windows input.",
                VoiceFailure.PermissionDenied => "Windows denied microphone access. Check Privacy & security → Microphone.",
                _ => "The microphone is unavailable. Check your Windows input and try again."
            };
        }
        catch (Exception)
        {
            State = VoiceState.Error;
            Message = "Recording could not be completed. Try again.";
        }
        finally
        {
            captured?.Dispose();
            if (recording.Discard)
            {
                _duration = TimeSpan.Zero;
                State = VoiceState.Cancelled;
                Message = "Recording cancelled. Audio discarded.";
            }
            _captureFailed = State == VoiceState.Error;
            _recording = null;
            Notify();
        }

        if (transcribeOnStop && !recording.Discard && recording.StopRequested)
            await TranscribeAsync(recording.StoppedAt);

        void Started(string name)
        {
            if (!ReferenceEquals(_recording, recording) || cancellation.IsCancellationRequested) return;
            InputName = name;
            recording.Clock.Start();
            State = VoiceState.Recording;
            Message = "Recording…";
            Notify();
        }
    }

    public Task TranscribeAsync() => TranscribeAsync(Stopwatch.GetTimestamp());

    private async Task TranscribeAsync(long started)
    {
        if (!CanTranscribe || _clip is not { } clip || transcription is null) return;
        _clip = null;
        using (clip)
        {
            var language = Language;
            await ProcessAsync("Transcribing…", VoiceState.Error, async stop =>
            {
                var result = await transcription.TranscribeAsync(clip, language, stop);
                stop.ThrowIfCancellationRequested();
                RawTranscript = _transcript = result.Text;
                Message = "Transcript ready. Review it before copying.";
                TranscriptionDiagnostic = FormatDiagnostic(result.Diagnostic, started, result.ProviderLatencyMs);
            }, started);
        }
    }

    public Task PolishAsync()
    {
        if (!CanPolish || polish is null) return Task.CompletedTask;
        var draft = Transcript;
        return ProcessAsync("Polishing…", VoiceState.Preview, async stop =>
        {
            var result = await polish.RewriteAsync(new(draft, RewriteTone.Neutral), stop);
            stop.ThrowIfCancellationRequested();
            _transcript = result.Text;
            Message = "Polished draft ready. Review before copying.";
        });
    }

    private static string FormatDiagnostic(VoiceTranscriptionDiagnostic? diagnostic, long started, int? providerLatency = null)
    {
        var parts = new List<string>();
        if (diagnostic?.HttpStatus is int status) parts.Add($"HTTP {status}");
        if (diagnostic?.ErrorCode is { } errorCode) parts.Add(errorCode);
        if (diagnostic is { } response)
        {
            if (response.ResponseFields.Count > 0)
                parts.Add($"Fields {string.Join(", ", response.ResponseFields)}");
            parts.Add($"Build {response.BuildVersion}");
        }
        var elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        parts.Add($"End-to-end {elapsed} ms");
        if (providerLatency is >= 0) parts.Add($"Provider {providerLatency} ms");
        return string.Join(" · ", parts);
    }

    private async Task ProcessAsync(string status, VoiceState failureState, Func<CancellationToken, Task> process,
        long? transcriptionStarted = null)
    {
        using var cancellation = new CancellationTokenSource();
        _processing = cancellation;
        State = VoiceState.Processing;
        Message = status;
        Notify();
        try
        {
            await process(cancellation.Token);
            State = VoiceState.Preview;
        }
        catch (Exception) when (cancellation.IsCancellationRequested)
        {
            State = failureState == VoiceState.Preview ? VoiceState.Preview : VoiceState.Cancelled;
            Message = failureState == VoiceState.Preview ? "Polish cancelled. Transcript kept." : "Transcription cancelled. Audio discarded.";
        }
        catch (VoiceTranscriptionException error) when (transcriptionStarted is long started)
        {
            State = failureState;
            Message = error.Message;
            TranscriptionDiagnostic = FormatDiagnostic(error.Diagnostic, started);
        }
        catch (WindowsApiException error)
        {
            State = failureState;
            var diagnostic = error.ErrorCode is not { } code ? ""
                : error.HttpStatus is int httpStatus ? $" · HTTP {httpStatus} · {code}" : $" · {code}";
            Message = error.Message + diagnostic;
        }
        catch (Exception)
        {
            State = failureState;
            Message = failureState == VoiceState.Preview ? "Could not polish the transcript." : "Could not transcribe the recording.";
        }
        finally
        {
            _processing = null;
            Notify();
        }
    }

    public void Stop()
    {
        if (_recording is not { StopRequested: false } recording) return;
        recording.StoppedAt = Stopwatch.GetTimestamp();
        recording.StopRequested = true;
        State = VoiceState.Stopping;
        Message = "Finishing recording…";
        recording.Cancellation.Cancel();
        Notify();
    }

    public void CancelRecording()
    {
        if (_recording is not { } recording) return;
        recording.Discard = true;
        Stop();
    }

    public void Cancel()
    {
        CancelRecording();
        _processing?.Cancel();
        if (_clip is null) return;
        DiscardClip();
        _duration = TimeSpan.Zero;
        State = VoiceState.Cancelled;
        Message = "Recording discarded.";
        Notify();
    }

    private void DiscardClip()
    {
        _clip?.Dispose();
        _clip = null;
    }

    public void UpdateElapsed() => PropertyChanged?.Invoke(this, new(nameof(Elapsed)));

    public void CopyTranscript()
    {
        if (!CanCopy) return;
        try
        {
            clipboard.SetText(Transcript);
            Message = "Transcript copied.";
        }
        catch (Exception)
        {
            Message = "Clipboard unavailable. Try Copy again.";
        }
        Notify();
    }

    private void Notify(params string[] propertyNames)
    {
        var handler = PropertyChanged;
        if (handler is null) return;
        if (propertyNames.Length == 0)
        {
            handler(this, new PropertyChangedEventArgs(null));
            return;
        }
        foreach (var name in propertyNames)
            handler(this, new PropertyChangedEventArgs(name));
    }

    private sealed class Recording(CancellationTokenSource cancellation)
    {
        public CancellationTokenSource Cancellation { get; } = cancellation;
        public Stopwatch Clock { get; } = new();
        public VoiceWaveform Waveform { get; } = new();
        public bool StopRequested { get; set; }
        public long StoppedAt { get; set; }
        public bool Discard { get; set; }
    }
}
