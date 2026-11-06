using System.ComponentModel;
using System.Diagnostics;
using FluentSend.Core.Presentation;

namespace FluentSend.Core.Voice;

public enum VoiceState { Idle, Starting, Recording, Stopping, Captured, Preview, Cancelled, Error }

public sealed class VoiceSession(IMicrophoneCapture microphone, SampleTranscriptionClient sample, IClipboardService clipboard,
    TimeSpan? recordingLimit = null) : INotifyPropertyChanged
{
    private readonly TimeSpan _limit = recordingLimit ?? TimeSpan.FromSeconds(VoiceClip.MaxSeconds);
    private Recording? _recording;
    private bool _useSample;
    private TimeSpan _duration;
    public event PropertyChangedEventHandler? PropertyChanged;
    public VoiceState State { get; private set; }
    public bool IsRecording => State == VoiceState.Recording;
    public bool CanStart => _recording is null;
    public bool CanStop => _recording is { StopRequested: false };
    public bool CanCancel => _recording is { Discard: false };
    public bool CanCopy => State == VoiceState.Preview && Transcript.Length > 0;
    public string InputName { get; private set; } = "Windows default microphone";
    public string Message { get; private set; } = "Ready to record.";
    public string Transcript { get; private set; } = "";
    public string Elapsed => (_recording?.Clock.Elapsed ?? _duration).ToString(@"mm\:ss");
    public bool UseSample
    {
        get => _useSample;
        set
        {
            if (!CanStart || _useSample == value) return;
            _useSample = value;
            Notify();
        }
    }

    public void RefreshInput()
    {
        if (!CanStart) return;
        InputName = microphone.DefaultInputName() ?? "No default microphone found";
        Notify();
    }

    public async Task RecordAsync()
    {
        if (!CanStart) return;
        using var cancellation = new CancellationTokenSource(_limit);
        var recording = new Recording(cancellation);
        var showSample = UseSample;
        var context = SynchronizationContext.Current;
        _recording = recording;
        _duration = TimeSpan.Zero;
        Transcript = "";
        State = VoiceState.Starting;
        Message = "Opening the microphone…";
        Notify();

        try
        {
            using var clip = await microphone.RecordAsync(name =>
            {
                if (context is null || ReferenceEquals(context, SynchronizationContext.Current))
                    Started(name);
                else
                    context.Post(_ => Started(name), null);
            }, cancellation.Token);
            recording.Clock.Stop();
            if (recording.Discard) return;
            if (!clip.IsValid)
            {
                State = VoiceState.Error;
                Message = "No usable audio was captured. Hold the button a little longer and try again.";
                return;
            }

            _duration = clip.Duration;
            var limit = recording.StopRequested ? "" : "Recording limit reached. ";
            ISpeechTranscriptionClient preview = sample;
            Transcript = showSample ? await preview.TranscribeAsync(clip, CancellationToken.None) : "";
            if (recording.Discard) return;
            State = showSample ? VoiceState.Preview : VoiceState.Captured;
            Message = limit + (showSample ? "Sample preview ready. Review it before copying."
                : "Recording finished and audio was discarded. Live transcription is unavailable.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!recording.Discard)
            {
                State = VoiceState.Cancelled;
                Message = "Recording stopped before the microphone was ready.";
            }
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
            if (recording.Discard)
            {
                _duration = TimeSpan.Zero;
                Transcript = "";
                State = VoiceState.Cancelled;
                Message = "Recording cancelled. Audio discarded.";
            }
            _recording = null;
            Notify();
        }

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

    public void Stop()
    {
        if (_recording is not { StopRequested: false } recording) return;
        recording.StopRequested = true;
        State = VoiceState.Stopping;
        Message = "Finishing recording…";
        recording.Cancellation.Cancel();
        Notify();
    }

    public void Cancel()
    {
        if (_recording is not { } recording) return;
        recording.Discard = true;
        Stop();
    }

    public void UpdateElapsed() => PropertyChanged?.Invoke(this, new(nameof(Elapsed)));

    public void CopyTranscript()
    {
        if (!CanCopy) return;
        try
        {
            clipboard.SetText(Transcript);
            Message = "Sample transcript copied.";
        }
        catch (Exception)
        {
            Message = "Clipboard unavailable. Try Copy again.";
        }
        Notify();
    }

    private void Notify() => PropertyChanged?.Invoke(this, new(null));

    private sealed class Recording(CancellationTokenSource cancellation)
    {
        public CancellationTokenSource Cancellation { get; } = cancellation;
        public Stopwatch Clock { get; } = new();
        public bool StopRequested { get; set; }
        public bool Discard { get; set; }
    }
}
