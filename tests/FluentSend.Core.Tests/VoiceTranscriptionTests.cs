using System.Net;
using System.Text;
using System.Text.Json;
using FluentSend.Core.Authentication;
using FluentSend.Core.Presentation;
using FluentSend.Core.Voice;
using Xunit;

namespace FluentSend.Core.Tests;

public sealed class VoiceTranscriptionTests
{
    private const string AppVersion = "2.3.4";
    private const string BuildVersion = "2.3.4-prerelease+0123456789012345678901234567890123456789";
    private const string DeviceId = "win-00000000000000000000000000000001";
    private const string PrivateValue = "private fixture";
    private const string Tokens = """
        {"device_id":"win-00000000000000000000000000000001","access_token":"access",
         "refresh_token":"rotated","token_type":"bearer","expires_in_seconds":3600,"quota_remaining":8}
        """;

    [Fact]
    public async Task Success_keeps_transcript_exact_and_shows_only_safe_response_metadata()
    {
        using var handler = new Backend(_ => Json(HttpStatusCode.OK, """
            {"transcript":"  private fixture\r\n","request_id":"fixture-id",
             "language_requested":"en","language_detected":null,"duration_seconds":0.3,
             "stt_provider":"deepinfra","stt_model":"openai/whisper-large-v3-turbo",
             "stt_latency_ms":42,"charged":false,"secret-fixture-key":"discard"}
            """));
        using var http = CreateHttp(handler);
        var voice = await TranscribeAsync(http);

        Assert.Equal(VoiceState.Preview, voice.State);
        Assert.Equal("  private fixture\r\n", voice.RawTranscript);
        Assert.Equal(1, handler.VoiceCalls);
        Assert.Contains("HTTP 200", voice.TranscriptionDiagnostic);
        Assert.Contains(BuildVersion, voice.TranscriptionDiagnostic);
        Assert.Contains("transcript", voice.TranscriptionDiagnostic);
        Assert.Contains("stt_model", voice.TranscriptionDiagnostic);
        Assert.Contains("Provider 42 ms", voice.TranscriptionDiagnostic);
        Assert.DoesNotContain(PrivateValue, voice.TranscriptionDiagnostic);
        Assert.DoesNotContain("fixture-id", voice.TranscriptionDiagnostic);
        Assert.DoesNotContain("secret-fixture-key", voice.TranscriptionDiagnostic);
        Assert.DoesNotContain("deepinfra", voice.TranscriptionDiagnostic);
        Assert.DoesNotContain("whisper", voice.TranscriptionDiagnostic);
    }

    [Theory]
    [InlineData("""{"text":"private fixture","charged":false}""", "text")]
    [InlineData("""{"transcript":"private fixture","charged":"no"}""", "charged")]
    [InlineData("""{"transcript":"private fixture","charged":true}""", "charged")]
    [InlineData("""{"transcript":"private fixture","charged":false""", null)]
    [InlineData("null", null)]
    public async Task Invalid_success_response_reports_status_and_safe_schema_without_retrying(string payload, string? field)
    {
        using var handler = new Backend(_ => Json(HttpStatusCode.OK, payload));
        using var http = CreateHttp(handler);
        var voice = await TranscribeAsync(http);

        Assert.Equal(VoiceState.Error, voice.State);
        Assert.Empty(voice.Transcript);
        Assert.Contains("invalid transcription response", voice.Message);
        Assert.Contains("HTTP 200", voice.TranscriptionDiagnostic);
        Assert.Contains("invalid_response", voice.TranscriptionDiagnostic);
        Assert.Contains(BuildVersion, voice.TranscriptionDiagnostic);
        if (field is not null) Assert.Contains(field, voice.TranscriptionDiagnostic);
        Assert.DoesNotContain(PrivateValue, voice.Message);
        Assert.DoesNotContain(PrivateValue, voice.TranscriptionDiagnostic);
        Assert.Equal(1, handler.VoiceCalls);
    }

    [Theory]
    [InlineData(HttpStatusCode.UnprocessableEntity, "no_speech_detected", "microphone")]
    [InlineData(HttpStatusCode.TooManyRequests, "quota_exceeded", "shared rewrite credits")]
    [InlineData(HttpStatusCode.GatewayTimeout, "stt_timeout", "timed out")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "stt_unavailable", "unavailable")]
    public async Task Backend_failure_shows_action_and_safe_diagnostics_without_retrying(
        HttpStatusCode status, string code, string expectedAction)
    {
        using var handler = new Backend(_ => Json(status, $$$"""
            {"error":true,"error_id":"fixture-id",
             "detail":{"error":"{{{code}}}","message":"{{{PrivateValue}}}","request_id":"provider-id",
                       "retryable":true,"charged":false,"quota_remaining":0}}
            """));
        using var http = CreateHttp(handler);
        var voice = await TranscribeAsync(http);

        Assert.Equal(VoiceState.Error, voice.State);
        Assert.Contains(expectedAction, voice.Message);
        Assert.Contains($"HTTP {(int)status}", voice.TranscriptionDiagnostic);
        Assert.Contains(code, voice.TranscriptionDiagnostic);
        Assert.Contains("detail.error", voice.TranscriptionDiagnostic);
        Assert.DoesNotContain(PrivateValue, voice.Message);
        Assert.DoesNotContain(PrivateValue, voice.TranscriptionDiagnostic);
        Assert.DoesNotContain("fixture-id", voice.TranscriptionDiagnostic);
        Assert.DoesNotContain("provider-id", voice.TranscriptionDiagnostic);
        Assert.Equal(1, handler.VoiceCalls);
    }

    [Fact]
    public async Task Connection_failure_explains_how_to_recover_without_exposing_exception_text()
    {
        using var handler = new Backend(_ => throw new HttpRequestException(HttpRequestError.NameResolutionError, PrivateValue));
        using var http = CreateHttp(handler);
        var voice = await TranscribeAsync(http);

        Assert.Equal(VoiceState.Error, voice.State);
        Assert.Contains("internet connection", voice.Message);
        Assert.Contains("NameResolutionError", voice.TranscriptionDiagnostic);
        Assert.DoesNotContain(PrivateValue, voice.Message);
        Assert.DoesNotContain(PrivateValue, voice.TranscriptionDiagnostic);
        Assert.Equal(1, handler.VoiceCalls);
    }

    [Fact]
    public async Task Request_timeout_shows_how_to_recover_without_resending_voice()
    {
        using var handler = new Backend(_ => throw new TaskCanceledException(PrivateValue));
        using var http = CreateHttp(handler);
        var voice = await TranscribeAsync(http);

        Assert.Equal(VoiceState.Error, voice.State);
        Assert.Contains("timed out", voice.Message);
        Assert.Contains("request_timeout", voice.TranscriptionDiagnostic);
        Assert.DoesNotContain(PrivateValue, voice.Message);
        Assert.DoesNotContain(PrivateValue, voice.TranscriptionDiagnostic);
        Assert.Equal(1, handler.VoiceCalls);
    }

    [Fact]
    public async Task Unknown_unauthorized_response_does_not_refresh_and_resend_voice()
    {
        using var handler = new Backend(_ => Json(HttpStatusCode.Unauthorized, """
            {"detail":{"error":"unexpected-credential-shaped-value","message":"private fixture"}}
            """));
        using var http = CreateHttp(handler);
        var voice = await TranscribeAsync(http);

        Assert.Equal(VoiceState.Error, voice.State);
        Assert.Contains("HTTP 401", voice.TranscriptionDiagnostic);
        Assert.Contains("http_error", voice.TranscriptionDiagnostic);
        Assert.DoesNotContain("unexpected-credential-shaped-value", voice.TranscriptionDiagnostic);
        Assert.Equal(1, handler.VoiceCalls);
        Assert.Equal(1, handler.RefreshCalls);
    }

    [Fact]
    public async Task Documented_pre_provider_auth_failure_refreshes_once()
    {
        var attempts = 0;
        using var handler = new Backend(_ => ++attempts == 1
            ? Json(HttpStatusCode.Unauthorized, """{"detail":{"error":"invalid_auth_token"}}""")
            : Json(HttpStatusCode.OK, """{"transcript":"Fixed","charged":false}"""));
        using var http = CreateHttp(handler);
        var voice = await TranscribeAsync(http);

        Assert.Equal(VoiceState.Preview, voice.State);
        Assert.Contains("HTTP 200", voice.TranscriptionDiagnostic);
        Assert.DoesNotContain("detail", voice.TranscriptionDiagnostic);
        Assert.Equal(2, handler.VoiceCalls);
        Assert.Equal(2, handler.RefreshCalls);
    }

    [Fact]
    public async Task Revoked_refresh_requires_pairing_again_without_resending_voice()
    {
        using var handler = new Backend(
            _ => Json(HttpStatusCode.Unauthorized, """{"detail":{"error":"invalid_auth_token"}}"""),
            count => count == 1
                ? Json(HttpStatusCode.OK, Tokens)
                : Json(HttpStatusCode.Unauthorized, """
                    {"detail":{"error":"invalid_refresh_session","message":"private fixture"}}
                    """));
        using var http = CreateHttp(handler);
        var voice = await TranscribeAsync(http);

        Assert.Equal(VoiceState.Error, voice.State);
        Assert.Contains("revoked", voice.Message);
        Assert.Contains("Pair this PC", voice.Message);
        Assert.Contains("session_revoked", voice.TranscriptionDiagnostic);
        Assert.DoesNotContain("detail.error", voice.TranscriptionDiagnostic);
        Assert.DoesNotContain(PrivateValue, voice.Message);
        Assert.Equal(1, handler.VoiceCalls);
        Assert.Equal(2, handler.RefreshCalls);
    }

    private static async Task<VoiceSession> TranscribeAsync(HttpClient http)
    {
        var client = new WindowsSessionClient(http, new Store(), AppVersion, buildVersion: BuildVersion);
        var voice = new VoiceSession(new Microphone(), client, new Clipboard());
        voice.SetLiveAvailable(true);
        await voice.RecordAsync();
        await voice.TranscribeAsync();
        return voice;
    }

    private static HttpClient CreateHttp(Backend handler) => new(handler) { BaseAddress = new("https://fixture.invalid") };
    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Backend(Func<HttpRequestMessage, HttpResponseMessage> voiceResponse,
        Func<int, HttpResponseMessage>? refreshResponse = null) : HttpMessageHandler
    {
        public int VoiceCalls { get; private set; }
        public int RefreshCalls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/auth/refresh-session")
            {
                RefreshCalls++;
                using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(stop));
                Assert.Equal(AppVersion, payload.RootElement.GetProperty("app_version").GetString());
                return refreshResponse?.Invoke(RefreshCalls) ?? Json(HttpStatusCode.OK, Tokens);
            }
            Assert.Equal("/api/v1/voice/transcribe", request.RequestUri.AbsolutePath);
            VoiceCalls++;
            return voiceResponse(request);
        }
    }

    private sealed class Store : IRefreshCredentialStore
    {
        private RefreshCredential? _credential = new(DeviceId, "refresh");
        public RefreshCredential? Load() => _credential;
        public void Save(RefreshCredential credential) => _credential = credential;
        public void Clear() => _credential = null;
    }

    private sealed class Microphone : IMicrophoneCapture
    {
        public string? DefaultInputName() => "Fixture input";
        public Task<VoiceClip> RecordAsync(Action<string> started, CancellationToken stop)
        {
            started(DefaultInputName()!);
            var samples = new byte[VoiceClip.MinimumBytes];
            samples[0] = 1;
            return Task.FromResult(new VoiceClip(samples, samples.Length));
        }
    }

    private sealed class Clipboard : IClipboardService
    {
        public void SetText(string text) => throw new InvalidOperationException("Copy was not requested.");
    }
}
