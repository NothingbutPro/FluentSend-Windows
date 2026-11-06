using System.Security.Cryptography;

namespace FluentSend.Core.Voice;

public sealed class VoiceClip(byte[] samples, int length) : IDisposable
{
    public const int SampleRate = 16_000;
    public const int BytesPerFrame = 2;
    public const int MaxSeconds = 30;
    public const int MaxBytes = SampleRate * BytesPerFrame * MaxSeconds;
    private byte[]? _samples = samples;

    public bool IsValid => _samples is { } buffer && length > 0 && length <= MaxBytes &&
        length <= buffer.Length && length % BytesPerFrame == 0;
    public ReadOnlyMemory<byte> Pcm16Mono => IsValid ? _samples!.AsMemory(0, length) : ReadOnlyMemory<byte>.Empty;
    public TimeSpan Duration => TimeSpan.FromSeconds(Pcm16Mono.Length / (double)(SampleRate * BytesPerFrame));

    public void Dispose()
    {
        if (_samples is { } buffer) CryptographicOperations.ZeroMemory(buffer);
        _samples = null;
    }
}

public enum VoiceFailure { NoDevice, PermissionDenied, DeviceUnavailable }

public sealed class VoiceCaptureException(VoiceFailure failure) : Exception
{
    public VoiceFailure Failure { get; } = failure;
}

public interface IMicrophoneCapture
{
    string? DefaultInputName();
    // The caller owns the returned PCM and disposes it. Stop requests end capture and return the available frames.
    Task<VoiceClip> RecordAsync(Action<string> started, CancellationToken stop);
}

// Local interface only. A live client requires a separately verified backend contract.
public interface ISpeechTranscriptionClient
{
    Task<string> TranscribeAsync(VoiceClip clip, CancellationToken cancellationToken);
}

public sealed class SampleTranscriptionClient : ISpeechTranscriptionClient
{
    public Task<string> TranscribeAsync(VoiceClip clip, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult("Sample transcript for testing the preview and Copy button.");
    }
}
