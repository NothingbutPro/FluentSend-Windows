namespace FluentSend.Core.Voice;

public enum SpeechRoutingMode { LocalPreferred, CloudPreferred, LocalOnly, CloudOnly }

/// <summary>
/// Routes streaming speech requests between a local CPU engine and an optional cloud engine
/// based on user preference and live health status.
/// </summary>
public sealed class HybridSpeechRouter(
    ISpeechEngine? localEngine,
    ISpeechEngine? cloudEngine,
    SpeechRoutingMode mode = SpeechRoutingMode.LocalPreferred) : ISpeechEngine
{
    public string EngineId => "hybrid-router";

    public SpeechEngineCapabilities Capabilities => new(
        Kind: localEngine is not null && cloudEngine is not null ? SpeechEngineKind.Hybrid
            : localEngine is not null ? SpeechEngineKind.Local
            : SpeechEngineKind.Cloud,
        SupportsStreaming: (localEngine?.Capabilities.SupportsStreaming == true) || (cloudEngine?.Capabilities.SupportsStreaming == true),
        SupportsPartialTranscripts: (localEngine?.Capabilities.SupportsPartialTranscripts == true) || (cloudEngine?.Capabilities.SupportsPartialTranscripts == true),
        SupportsVoiceActivityDetection: localEngine?.Capabilities.SupportsVoiceActivityDetection == true,
        SupportsOffline: localEngine?.Capabilities.SupportsOffline == true,
        SupportedLanguages: [VoiceLanguage.Auto, VoiceLanguage.English, VoiceLanguage.Hindi, VoiceLanguage.Hinglish],
        MaxClipDuration: null);

    public SpeechRoutingMode Mode { get; set; } = mode;

    public async Task<SpeechEngineHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        var (primary, fallback) = OrderedEngines();
        if (primary is not null)
        {
            var primaryHealth = await SafeHealthAsync(primary, cancellationToken).ConfigureAwait(false);
            if (primaryHealth.Status is SpeechEngineStatus.Ready or SpeechEngineStatus.Degraded)
                return primaryHealth;
            if (fallback is not null)
            {
                var fallbackHealth = await SafeHealthAsync(fallback, cancellationToken).ConfigureAwait(false);
                if (fallbackHealth.Status is SpeechEngineStatus.Ready or SpeechEngineStatus.Degraded)
                    return fallbackHealth with { Status = SpeechEngineStatus.Degraded, ReasonCode = "primary_unavailable_using_fallback" };
            }
            return primaryHealth;
        }
        return new SpeechEngineHealth(SpeechEngineStatus.Unavailable, EngineId, ReasonCode: "no_engine_configured");
    }

    public async Task<IStreamingSpeechSession> StartStreamingAsync(VoiceLanguage language, CancellationToken cancellationToken = default)
    {
        var (primary, fallback) = OrderedEngines();
        if (primary is null)
            throw new InvalidOperationException("No speech engine is configured for the selected routing mode.");

        var primaryHealth = await SafeHealthAsync(primary, cancellationToken).ConfigureAwait(false);
        if (primaryHealth.Status is SpeechEngineStatus.Ready or SpeechEngineStatus.Degraded)
            return await primary.StartStreamingAsync(language, cancellationToken).ConfigureAwait(false);

        if (fallback is not null)
        {
            var fallbackHealth = await SafeHealthAsync(fallback, cancellationToken).ConfigureAwait(false);
            if (fallbackHealth.Status is SpeechEngineStatus.Ready or SpeechEngineStatus.Degraded)
                return await fallback.StartStreamingAsync(language, cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException($"Speech recognition unavailable ({primaryHealth.ReasonCode ?? primaryHealth.Status.ToString()}).");
    }

    private (ISpeechEngine? Primary, ISpeechEngine? Fallback) OrderedEngines() => Mode switch
    {
        SpeechRoutingMode.LocalOnly => (localEngine, null),
        SpeechRoutingMode.CloudOnly => (cloudEngine, null),
        SpeechRoutingMode.CloudPreferred => (cloudEngine ?? localEngine, cloudEngine is not null ? localEngine : null),
        _ => (localEngine ?? cloudEngine, localEngine is not null ? cloudEngine : null)
    };

    private static async Task<SpeechEngineHealth> SafeHealthAsync(ISpeechEngine engine, CancellationToken cancellationToken)
    {
        try
        {
            return await engine.GetHealthAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return new SpeechEngineHealth(SpeechEngineStatus.Faulted, engine.EngineId, ReasonCode: "health_check_failed");
        }
    }
}
