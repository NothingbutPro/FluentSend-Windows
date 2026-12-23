using FluentSend.Core.Authentication;
using FluentSend.Core.Voice;
using Xunit;

namespace FluentSend.Core.Tests;

public sealed class SpeechEngineContractsTests
{
    [Fact]
    public void Transcript_segment_redacts_text_in_ToString()
    {
        var segment = new SpeechTranscriptSegment("private spoken words", IsFinal: true, VoiceLanguage.English, 120, "local");
        Assert.Equal("private spoken words", segment.Text);
        Assert.DoesNotContain("private spoken words", segment.ToString());
    }

    [Fact]
    public void Capabilities_and_health_records_capture_engine_metadata()
    {
        var capabilities = new SpeechEngineCapabilities(
            SpeechEngineKind.Local,
            SupportsStreaming: true,
            SupportsPartialTranscripts: true,
            SupportsVoiceActivityDetection: true,
            SupportsOffline: true,
            SupportedLanguages: [VoiceLanguage.Auto, VoiceLanguage.English, VoiceLanguage.Hindi, VoiceLanguage.Hinglish],
            MaxClipDuration: null);
        var health = new SpeechEngineHealth(SpeechEngineStatus.Ready, "local-stub", "model-v1");

        Assert.True(capabilities.SupportsStreaming && capabilities.SupportsOffline);
        Assert.Equal(4, capabilities.SupportedLanguages.Count);
        Assert.Equal(SpeechEngineStatus.Ready, health.Status);
    }

    [Fact]
    public void WindowsSessionClient_dispose_is_idempotent()
    {
        using var http = new HttpClient { BaseAddress = new Uri("https://backend.test") };
        var client = new WindowsSessionClient(http, new EmptyStore(), "0.1.2");
        client.Dispose();
        client.Dispose();
    }

    private sealed class EmptyStore : IRefreshCredentialStore
    {
        public RefreshCredential? Load() => null;
        public void Save(RefreshCredential credential) { }
        public void Clear() { }
    }
}
