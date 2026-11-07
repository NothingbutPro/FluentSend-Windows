using System.Buffers.Binary;
using System.Security.Cryptography;
using FluentSend.Core.Authentication;

namespace FluentSend.Core.Voice;

public sealed class VoiceClip(byte[] samples, int length) : IDisposable
{
    public const int SampleRate = 16_000;
    public const int BytesPerFrame = 2;
    public const int MaxSeconds = 30;
    public const int MaxBytes = SampleRate * BytesPerFrame * MaxSeconds;
    public const int MinimumBytes = SampleRate * BytesPerFrame * 3 / 10;
    private byte[]? _samples = samples;

    public bool IsValid => _samples is { } buffer && length > 0 && length <= MaxBytes &&
        length <= buffer.Length && length % BytesPerFrame == 0;
    public ReadOnlyMemory<byte> Pcm16Mono => IsValid ? _samples!.AsMemory(0, length) : ReadOnlyMemory<byte>.Empty;
    public TimeSpan Duration => TimeSpan.FromSeconds(Pcm16Mono.Length / (double)(SampleRate * BytesPerFrame));

    internal byte[] ToWave()
    {
        var pcm = Pcm16Mono.Span;
        var wav = new byte[44 + pcm.Length];
        "RIFF"u8.CopyTo(wav);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), wav.Length - 8);
        "WAVEfmt "u8.CopyTo(wav.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24), SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28), SampleRate * BytesPerFrame);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32), BytesPerFrame);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34), 16);
        "data"u8.CopyTo(wav.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40), pcm.Length);
        pcm.CopyTo(wav.AsSpan(44));
        return wav;
    }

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

    // Capture implementations may report complete PCM frames synchronously while recording.
    Task<VoiceClip> RecordAsync(Action<string> started, Action<ReadOnlySpan<byte>> observePcm, CancellationToken stop)
        => RecordAsync(started, stop);
}

public enum VoiceLanguage { Auto, English, Hindi, Hinglish }

public sealed record VoiceTranscription(string Text, string Provider, int? ProviderLatencyMs, bool Charged)
{
    internal VoiceTranscriptionDiagnostic? Diagnostic { get; init; }
    public override string ToString() => nameof(VoiceTranscription);
}

internal sealed record VoiceTranscriptionDiagnostic(int? HttpStatus, string? ErrorCode,
    IReadOnlyList<string> ResponseFields, string BuildVersion);

internal sealed class VoiceTranscriptionException(string message, VoiceTranscriptionDiagnostic diagnostic)
    : WindowsApiException(message, diagnostic.HttpStatus, diagnostic.ErrorCode)
{
    public VoiceTranscriptionDiagnostic Diagnostic { get; } = diagnostic;
}

public interface ISpeechTranscriptionClient
{
    Task<VoiceTranscription> TranscribeAsync(VoiceClip clip, VoiceLanguage language, CancellationToken cancellationToken);
}
