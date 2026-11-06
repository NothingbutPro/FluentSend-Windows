using FluentSend.Core.Presentation;
using FluentSend.Core.Voice;
using Xunit;

namespace FluentSend.Core.Tests;

public sealed class VoiceSessionTests
{
    [Fact]
    public async Task Recording_starts_only_on_request_and_clears_audio_after_stop()
    {
        var microphone = new TestMicrophone();
        var model = new VoiceSession(microphone, new SampleTranscriptionClient(), new Clipboard());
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
    public async Task Cancel_discards_the_audio_and_never_prepares_a_sample()
    {
        var microphone = new TestMicrophone();
        var clipboard = new Clipboard();
        var model = new VoiceSession(microphone, new SampleTranscriptionClient(), clipboard) { UseSample = true };
        var pending = model.RecordAsync();
        model.Cancel();
        await pending;

        Assert.Equal(VoiceState.Cancelled, model.State);
        Assert.Empty(model.Transcript);
        model.CopyTranscript();
        Assert.Null(clipboard.Value);
        Assert.All(microphone.Buffer, value => Assert.Equal(0, value));
    }

    [Fact]
    public async Task Sample_preview_requires_explicit_copy()
    {
        var microphone = new TestMicrophone();
        var clipboard = new Clipboard();
        var model = new VoiceSession(microphone, new SampleTranscriptionClient(), clipboard) { UseSample = true };
        var pending = model.RecordAsync();
        model.Stop();
        await pending;

        Assert.Equal(VoiceState.Preview, model.State);
        Assert.NotEmpty(model.Transcript);
        Assert.Null(clipboard.Value);
        model.CopyTranscript();
        Assert.Equal(model.Transcript, clipboard.Value);
    }

    [Theory]
    [InlineData(VoiceFailure.NoDevice, "microphone")]
    [InlineData(VoiceFailure.PermissionDenied, "Privacy")]
    [InlineData(VoiceFailure.DeviceUnavailable, "unavailable")]
    public async Task Capture_failure_is_safe_and_actionable(VoiceFailure failure, string expected)
    {
        var model = new VoiceSession(new TestMicrophone(failure), new SampleTranscriptionClient(), new Clipboard());
        await model.RecordAsync();
        Assert.Equal(VoiceState.Error, model.State);
        Assert.Contains(expected, model.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Recording_limit_stops_the_microphone()
    {
        var model = new VoiceSession(new TestMicrophone(), new SampleTranscriptionClient(), new Clipboard(),
            TimeSpan.FromMilliseconds(50));
        await model.RecordAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(VoiceState.Captured, model.State);
        Assert.Contains("limit", model.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Malformed_audio_is_discarded_without_a_preview()
    {
        var microphone = new TestMicrophone(sampleLength: 3);
        var model = new VoiceSession(microphone, new SampleTranscriptionClient(), new Clipboard()) { UseSample = true };
        var pending = model.RecordAsync();
        model.Stop();
        await pending;
        Assert.Equal(VoiceState.Error, model.State);
        Assert.Empty(model.Transcript);
        Assert.All(microphone.Buffer, value => Assert.Equal(0, value));
    }

    private sealed class Clipboard : IClipboardService
    {
        public string? Value { get; private set; }
        public void SetText(string text) => Value = text;
    }

    private sealed class TestMicrophone(VoiceFailure? failure = null, int sampleLength = 4) : IMicrophoneCapture
    {
        public byte[] Buffer { get; } = [1, 2, 3, 4];
        public int Starts { get; private set; }
        public string? DefaultInputName() => "Test microphone";

        public async Task<VoiceClip> RecordAsync(Action<string> started, CancellationToken stop)
        {
            Starts++;
            if (failure is { } error) throw new VoiceCaptureException(error);
            started("Test microphone");
            try { await Task.Delay(Timeout.InfiniteTimeSpan, stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            return new VoiceClip(Buffer, sampleLength);
        }
    }
}
