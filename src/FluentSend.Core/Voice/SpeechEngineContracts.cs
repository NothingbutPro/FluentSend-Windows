using System.Threading.Channels;

namespace FluentSend.Core.Voice;

/// <summary>Execution location for a speech recognition engine.</summary>
public enum SpeechEngineKind { Cloud, Local, Hybrid }

/// <summary>Operational health state of a speech recognition engine.</summary>
public enum SpeechEngineStatus { Uninitialized, Loading, Ready, Degraded, Unavailable, Faulted }

/// <summary>Declares the runtime capabilities supported by an <see cref="ISpeechEngine"/>.</summary>
public sealed record SpeechEngineCapabilities(
    SpeechEngineKind Kind,
    bool SupportsStreaming,
    bool SupportsPartialTranscripts,
    bool SupportsVoiceActivityDetection,
    bool SupportsOffline,
    IReadOnlyList<VoiceLanguage> SupportedLanguages,
    TimeSpan? MaxClipDuration);

/// <summary>
/// Redacted health snapshot for diagnostics and UI readiness indicators.
/// Must not contain user text, file credentials, or sensitive paths.
/// </summary>
public sealed record SpeechEngineHealth(
    SpeechEngineStatus Status,
    string EngineId,
    string? ModelId = null,
    string? ReasonCode = null);

/// <summary>Partial or final transcription segment produced by a streaming session.</summary>
public sealed record SpeechTranscriptSegment(
    string Text,
    bool IsFinal,
    VoiceLanguage? DetectedLanguage = null,
    int? LatencyMilliseconds = null,
    string? Provider = null)
{
    // Redact speech text from accidental exception/log formatting.
    public override string ToString() => nameof(SpeechTranscriptSegment);
}

/// <summary>
/// Active single-utterance streaming recognition session.
/// Implementations must dispose audio buffers securely and honor cancellation.
/// </summary>
public interface IStreamingSpeechSession : IAsyncDisposable
{
    ChannelReader<SpeechTranscriptSegment> Segments { get; }
    ValueTask WriteAudioAsync(ReadOnlyMemory<byte> pcm16Mono16k, CancellationToken cancellationToken = default);
    Task<SpeechTranscriptSegment?> CompleteAsync(CancellationToken cancellationToken = default);
    Task CancelAsync();
}

/// <summary>
/// Replaceable contract for future local (e.g., sherpa-onnx worker), cloud, or hybrid speech engines.
/// Coexists cleanly with <see cref="ISpeechTranscriptionClient"/> for batch cloud transcription.
/// </summary>
public interface ISpeechEngine
{
    string EngineId { get; }
    SpeechEngineCapabilities Capabilities { get; }
    Task<SpeechEngineHealth> GetHealthAsync(CancellationToken cancellationToken = default);
    Task<IStreamingSpeechSession> StartStreamingAsync(VoiceLanguage language, CancellationToken cancellationToken = default);
}
