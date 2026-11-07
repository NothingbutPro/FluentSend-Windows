using System.Buffers.Binary;
using FluentSend.Core.Presentation;
using FluentSend.Core.Rewrite;
using FluentSend.Core.Voice;
using Xunit;

namespace FluentSend.Core.Tests;

public sealed class VoiceSessionTests
{
    [Fact]
    public async Task Waveform_shows_recent_pcm_peaks_only_while_recording()
    {
        var microphone = new TestMicrophone();
        var model = new VoiceSession(microphone, null, new Clipboard());
        var levels = new float[VoiceSession.WaveformBarCount];
        var packet = new byte[640]; // 20 ms of 16 kHz mono PCM
        var recording = model.RecordAsync();
        BinaryPrimitives.WriteInt16LittleEndian(packet, -8192);
        microphone.WriteMeterPacket(packet.AsSpan(0, 320));
        microphone.WriteMeterPacket(packet.AsSpan(320));
        BinaryPrimitives.WriteInt16LittleEndian(packet, short.MinValue);
        microphone.WriteMeterPacket(packet);
        microphone.WriteMeterPacket(new byte[640]);

        model.CopyWaveformLevels(levels);

        Assert.All(levels[..^3], level => Assert.Equal(0f, level));
        Assert.Equal(new[] { 0.25f, 1f, 0f }, levels[^3..]);
        model.Stop();
        microphone.WriteMeterPacket(packet);
        model.CopyWaveformLevels(levels);
        Assert.All(levels, level => Assert.Equal(0f, level));
        await recording;

        recording = model.RecordAsync();
        model.CopyWaveformLevels(levels);
        Assert.All(levels, level => Assert.Equal(0f, level));
        model.Cancel();
        await recording;
    }

    [Fact]
    public async Task Microphone_failure_allows_an_explicit_new_recording()
    {
        var microphone = new TestMicrophone(VoiceFailure.DeviceUnavailable);
        var speech = new Speech();
        var model = new VoiceSession(microphone, speech, new Clipboard());
        model.SetLiveAvailable(true);

        await model.RecordAsync();

        Assert.True(model.CanRetryRecording);
        Assert.Equal(1, microphone.Starts);
        var retry = model.RetryRecordingAsync();
        Assert.Equal(VoiceState.Recording, model.State);
        Assert.False(model.CanRetryRecording);
        model.Stop();
        await retry;
        Assert.Equal(2, microphone.Starts);
        Assert.Equal(VoiceState.Captured, model.State);
        Assert.Equal(0, speech.Calls);
        model.Cancel();
    }

    [Fact]
    public async Task Failed_upload_discards_audio_and_cannot_be_retried()
    {
        var microphone = new TestMicrophone();
        var speech = new Speech(Task.FromException<VoiceTranscription>(new HttpRequestException()));
        var model = new VoiceSession(microphone, speech, new Clipboard(), transcribeOnStop: true);
        model.SetLiveAvailable(true);
        var recording = model.RecordAsync();
        model.Stop();
        await recording;

        Assert.Equal(VoiceState.Error, model.State);
        Assert.False(model.CanRetryRecording);
        Assert.False(model.CanTranscribe);
        Assert.All(microphone.Buffer, value => Assert.Equal(0, value));
        await model.RetryRecordingAsync();
        await model.TranscribeAsync();
        Assert.Equal(1, microphone.Starts);
        Assert.Equal(1, speech.Calls);
    }

    [Fact]
    public async Task Explicit_stop_can_transcribe_once_and_preserves_exact_raw_text()
    {
        const string raw = "  Asha  शायद 9:30.\r\n";
        var speech = new Speech(Task.FromResult(new VoiceTranscription(raw, "deepinfra", 42, false)));
        var model = new VoiceSession(new TestMicrophone(), speech, new Clipboard(), transcribeOnStop: true);
        model.SetLiveAvailable(true);
        var recording = model.RecordAsync();
        model.Stop();
        model.Stop();
        await recording;
        await model.TranscribeAsync();

        Assert.Equal(1, speech.Calls);
        Assert.Equal(raw, model.RawTranscript);
        model.Transcript = "Edited result";
        Assert.Equal(raw, model.RawTranscript);
        Assert.Contains("End-to-end", model.TranscriptionDiagnostic);
        Assert.Contains("Provider 42 ms", model.TranscriptionDiagnostic);
    }

    [Fact]
    public async Task Automatic_recording_limit_does_not_submit_without_explicit_stop()
    {
        var speech = new Speech();
        var model = new VoiceSession(new TestMicrophone(), speech, new Clipboard(),
            recordingLimit: TimeSpan.FromMilliseconds(50), transcribeOnStop: true);
        model.SetLiveAvailable(true);
        await model.RecordAsync().WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(0, speech.Calls);
        Assert.True(model.CanTranscribe);
        model.Cancel();
    }
    [Fact]
    public async Task Recording_starts_only_on_request_and_clears_audio_after_stop()
    {
        var microphone = new TestMicrophone();
        var model = new VoiceSession(microphone, null, new Clipboard());
        Assert.Equal(0, microphone.Starts);

        var pending = model.RecordAsync();
        Assert.True(model.IsRecording);
        model.Stop();
        await pending;

        Assert.Equal(1, microphone.Starts);
        Assert.Equal(VoiceState.Captured, model.State);
        Assert.Empty(model.Transcript);
        Assert.All(microphone.Buffer, value => Assert.Equal(0, value));
    }

    [Fact]
    public async Task Cancel_discards_the_audio_without_sending_it()
    {
        var microphone = new TestMicrophone();
        var clipboard = new Clipboard();
        var client = new Speech();
        var model = new VoiceSession(microphone, client, clipboard);
        model.SetLiveAvailable(true);
        var pending = model.RecordAsync();
        model.Cancel();
        await pending;

        Assert.Equal(VoiceState.Cancelled, model.State);
        Assert.Empty(model.Transcript);
        model.CopyTranscript();
        Assert.Null(clipboard.Value);
        Assert.Equal(0, client.Calls);
        Assert.All(microphone.Buffer, value => Assert.Equal(0, value));
    }

    [Fact]
    public async Task Transcription_requires_explicit_submission_and_edited_preview_requires_explicit_copy()
    {
        var microphone = new TestMicrophone();
        var clipboard = new Clipboard();
        var client = new Speech();
        var model = new VoiceSession(microphone, client, clipboard) { Language = VoiceLanguage.Hindi };
        model.SetLiveAvailable(true);
        var pending = model.RecordAsync();
        model.Stop();
        await pending;

        Assert.Equal(0, client.Calls);
        Assert.True(model.CanTranscribe);
        Assert.Empty(model.Transcript);
        await model.TranscribeAsync();
        Assert.Equal(VoiceState.Preview, model.State);
        Assert.Equal("Raw fixture", model.Transcript);
        Assert.Equal(VoiceLanguage.Hindi, client.Language);
        Assert.All(microphone.Buffer, value => Assert.Equal(0, value));
        Assert.Null(clipboard.Value);
        model.Transcript = "Edited fixture";
        model.CopyTranscript();
        Assert.Equal("Edited fixture", clipboard.Value);
        Assert.Contains("Provider 42 ms", model.TranscriptionDiagnostic);
    }

    [Fact]
    public async Task Cancelling_upload_ignores_a_late_response_and_disposes_audio()
    {
        var microphone = new TestMicrophone();
        var reply = new TaskCompletionSource<VoiceTranscription>(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = new VoiceSession(microphone, new Speech(reply.Task), new Clipboard());
        model.SetLiveAvailable(true);
        var recording = model.RecordAsync();
        model.Stop();
        await recording;
        var upload = model.TranscribeAsync();
        Assert.Equal(VoiceState.Processing, model.State);
        model.Cancel();
        reply.SetResult(new("Late fixture", "deepinfra", 1, false));
        await upload;
        Assert.Empty(model.Transcript);
        Assert.Equal(VoiceState.Cancelled, model.State);
        Assert.All(microphone.Buffer, value => Assert.Equal(0, value));
    }

    [Fact]
    public async Task Polish_is_separate_and_uses_the_edited_transcript()
    {
        var rewrite = new Polish();
        var model = new VoiceSession(new TestMicrophone(), new Speech(), new Clipboard(), rewrite);
        model.SetLiveAvailable(true);
        var recording = model.RecordAsync();
        model.Stop();
        await recording;
        await model.TranscribeAsync();
        model.Transcript = "We might meet on November 7.";
        Assert.Null(rewrite.Request);
        await model.PolishAsync();
        Assert.Equal("We might meet on November 7.", rewrite.Request?.Text);
        Assert.Equal("Polished fixture", model.Transcript);
    }

    [Theory]
    [InlineData(VoiceFailure.NoDevice, "microphone")]
    [InlineData(VoiceFailure.PermissionDenied, "Privacy")]
    [InlineData(VoiceFailure.DeviceUnavailable, "unavailable")]
    public async Task Capture_failure_is_safe_and_actionable(VoiceFailure failure, string expected)
    {
        var model = new VoiceSession(new TestMicrophone(failure), null, new Clipboard());
        await model.RecordAsync();
        Assert.Equal(VoiceState.Error, model.State);
        Assert.Contains(expected, model.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Recording_limit_stops_the_microphone()
    {
        var model = new VoiceSession(new TestMicrophone(), null, new Clipboard(),
            recordingLimit: TimeSpan.FromMilliseconds(50));
        await model.RecordAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(VoiceState.Captured, model.State);
        Assert.Contains("limit", model.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Malformed_audio_is_discarded_without_a_preview()
    {
        var microphone = new TestMicrophone(sampleLength: 3);
        var model = new VoiceSession(microphone, new Speech(), new Clipboard());
        model.SetLiveAvailable(true);
        var pending = model.RecordAsync();
        model.Stop();
        await pending;
        Assert.Equal(VoiceState.Error, model.State);
        Assert.True(model.CanRetryRecording);
        Assert.Empty(model.Transcript);
        Assert.All(microphone.Buffer, value => Assert.Equal(0, value));
    }

    private sealed class Clipboard : IClipboardService
    {
        public string? Value { get; private set; }
        public void SetText(string text) => Value = text;
    }

    private sealed class Speech(Task<VoiceTranscription>? reply = null) : ISpeechTranscriptionClient
    {
        public int Calls { get; private set; }
        public VoiceLanguage Language { get; private set; }
        public Task<VoiceTranscription> TranscribeAsync(VoiceClip clip, VoiceLanguage language, CancellationToken stop)
        {
            Calls++;
            Language = language;
            return reply ?? Task.FromResult(new VoiceTranscription("Raw fixture", "deepinfra", 42, false));
        }
    }

    private sealed class Polish : IRewriteService
    {
        public RewriteRequest? Request { get; private set; }
        public Task<RewriteResult> RewriteAsync(RewriteRequest request, CancellationToken stop = default)
        {
            Request = request;
            return Task.FromResult(new RewriteResult("Polished fixture", false));
        }
    }

    private sealed class TestMicrophone(VoiceFailure? failure = null, int sampleLength = VoiceClip.MinimumBytes) : IMicrophoneCapture
    {
        private Action<ReadOnlySpan<byte>>? _observePcm;

        public byte[] Buffer { get; } = Enumerable.Repeat((byte)1, VoiceClip.MinimumBytes).ToArray();
        public int Starts { get; private set; }
        public string? DefaultInputName() => "Test microphone";

        public Task<VoiceClip> RecordAsync(Action<string> started, Action<ReadOnlySpan<byte>> observePcm,
            CancellationToken stop)
        {
            _observePcm = observePcm;
            return RecordAsync(started, stop);
        }

        public void WriteMeterPacket(ReadOnlySpan<byte> pcm) => _observePcm?.Invoke(pcm);

        public async Task<VoiceClip> RecordAsync(Action<string> started, CancellationToken stop)
        {
            Starts++;
            if (Starts == 1 && failure is { } error) throw new VoiceCaptureException(error);
            started("Test microphone");
            try { await Task.Delay(Timeout.InfiniteTimeSpan, stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            return new VoiceClip(Buffer, sampleLength);
        }
    }
}
