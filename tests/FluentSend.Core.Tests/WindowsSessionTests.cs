using System.Net;
using System.Text;
using System.Text.Json;
using FluentSend.Core.Authentication;
using FluentSend.Core.Rewrite;
using FluentSend.Core.Voice;
using Xunit;

namespace FluentSend.Core.Tests;

public sealed class WindowsSessionTests
{
    private const string PairingId = "d4b951ec-5359-4233-9a33-90cb8f42c4ea";
    private const string QrPayload = "voxora://pair?v=1&pid=" + PairingId + "&code=pa_scan";
    private const string Secret = "ps_windows_only";
    private const string DeviceId = "win-00000000000000000000000000000001";

    [Fact]
    public async Task Voice_upload_uses_authenticated_wav_and_does_not_change_shared_credits()
    {
        var calls = 0;
        using var http = CreateHttp(async (request, stop) =>
        {
            if (++calls == 1) return Tokens("access", "rotated");
            Assert.Equal("/api/v1/voice/transcribe", request.RequestUri!.AbsolutePath);
            Assert.Equal("Bearer access", request.Headers.Authorization!.ToString());
            var parts = Assert.IsType<MultipartFormDataContent>(request.Content)
                .ToDictionary(part => part.Headers.ContentDisposition!.Name!.Trim('"'));
            Assert.Equal(3, parts.Count);
            Assert.Equal("hinglish", await parts["language"].ReadAsStringAsync(stop));
            Assert.True(Guid.TryParseExact(await parts["client_request_id"].ReadAsStringAsync(stop), "D", out _));
            var audio = parts["audio"];
            Assert.Equal("mic.wav", audio.Headers.ContentDisposition!.FileName!.Trim('"'));
            Assert.Equal("audio/wav", audio.Headers.ContentType!.MediaType);
            var wav = await audio.ReadAsByteArrayAsync(stop);
            Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
            Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
            Assert.Equal(16000, BitConverter.ToInt32(wav, 24));
            Assert.Equal(1, BitConverter.ToInt16(wav, 22));
            Assert.Equal(16, BitConverter.ToInt16(wav, 34));
            Assert.Equal(9600, BitConverter.ToInt32(wav, 40));
            Assert.Equal(9644, wav.Length);
            return Json(HttpStatusCode.OK, new { transcript = "Fixture transcript", stt_provider = "deepinfra",
                stt_latency_ms = 42, charged = false });
        });
        var session = new WindowsSessionClient(http, new CredentialStore { Value = new(DeviceId, "refresh") }, "1.0.0");
        using var clip = new VoiceClip(new byte[9600], 9600);
        var result = await session.TranscribeAsync(clip, VoiceLanguage.Hinglish);
        Assert.Equal("Fixture transcript", result.Text);
        Assert.Equal("deepinfra", result.Provider);
        Assert.False(result.Charged);
        Assert.Equal(8, session.SharedCreditsRemaining);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Voice_provider_failure_is_sanitized_and_not_retried()
    {
        var calls = 0;
        using var http = CreateHttp((_, _) => Task.FromResult(++calls == 1
            ? Tokens("access", "rotated")
            : Json(HttpStatusCode.ServiceUnavailable, new { detail = new { error = "stt_unavailable",
                message = "private fixture", retryable = true } })));
        var session = new WindowsSessionClient(http, new CredentialStore { Value = new(DeviceId, "refresh") }, "1.0.0");
        BackendFailure? diagnostic = null;
        session.RequestFailed += failure => diagnostic = failure;
        using var clip = new VoiceClip(new byte[9600], 9600);
        var error = await Assert.ThrowsAnyAsync<WindowsApiException>(() => session.TranscribeAsync(clip, VoiceLanguage.English));
        Assert.DoesNotContain("private fixture", error.Message);
        Assert.Equal("stt_unavailable", diagnostic?.ErrorCode);
        Assert.Equal(503, diagnostic?.HttpStatus);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Unpaired_rewrite_sends_no_request()
    {
        using var http = CreateHttp((_, _) => throw new InvalidOperationException("Unexpected request."));
        var session = new WindowsSessionClient(http, new CredentialStore(), "1.0.0");
        var error = await Assert.ThrowsAsync<WindowsApiException>(() => session.RewriteAsync(new("draft", RewriteTone.Neutral)));
        Assert.Contains("Pair", error.Message);
    }

    [Fact]
    public async Task Pairing_exchanges_after_approval_and_rewrites_using_shared_credits()
    {
        var calls = 0;
        using var http = CreateHttp(async (request, cancellationToken) =>
        {
            switch (++calls)
            {
                case 1:
                    Assert.Equal("POST", request.Method.Method);
                    Assert.Equal("/api/v1/pairing/sessions", request.RequestUri!.AbsolutePath);
                    using (var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync()))
                        Assert.Equal("windows", body.RootElement.GetProperty("platform").GetString());
                    return CreatePairing(DateTimeOffset.UtcNow.AddMinutes(1));
                case 2:
                    Assert.Equal("GET", request.Method.Method);
                    Assert.Equal($"/api/v1/pairing/sessions/{PairingId}", request.RequestUri!.PathAndQuery);
                    Assert.Equal(Secret, Assert.Single(request.Headers.GetValues("X-Pairing-Secret")));
                    return Json(HttpStatusCode.OK, new { pairing_id = PairingId, status = "approved" });
                case 3:
                    Assert.Equal($"/api/v1/pairing/sessions/{PairingId}/exchange", request.RequestUri!.PathAndQuery);
                    using (var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync()))
                        Assert.Equal(Secret, body.RootElement.GetProperty("pairing_secret").GetString());
                    return Tokens("access", "refresh");
                case 4:
                    Assert.Equal("/api/v1/usage/me", request.RequestUri!.AbsolutePath);
                    Assert.Equal("Bearer access", request.Headers.Authorization!.ToString());
                    return Json(HttpStatusCode.OK, new { device_id = DeviceId, quota_remaining = 8 });
                case 5:
                    Assert.Equal("/api/v1/ai/rewrite", request.RequestUri!.AbsolutePath);
                    Assert.Equal("Bearer access", request.Headers.Authorization!.ToString());
                    using (var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync()))
                    {
                        Assert.Equal("draft", body.RootElement.GetProperty("raw_text").GetString());
                        Assert.Equal("shorten", body.RootElement.GetProperty("tone").GetString());
                        Assert.False(body.RootElement.GetProperty("save_history").GetBoolean());
                        Assert.True(Guid.TryParse(body.RootElement.GetProperty("client_request_id").GetString(), out _));
                        Assert.False(body.RootElement.TryGetProperty("device_id", out _));
                    }
                    return Json(HttpStatusCode.OK, new { output_text = "Draft.", quota_remaining = 7 });
                default:
                    throw new InvalidOperationException("Unexpected request.");
            }
        });
        var store = new CredentialStore();
        var session = new WindowsSessionClient(http, store, "1.0.0");
        var previews = new List<PairingDisplay?>();
        await session.PairAsync("Test PC", previews.Add);
        Assert.Equal(QrPayload, previews[0]!.QrPayload);
        Assert.Equal("012345", previews[0]!.ConfirmationCode);
        Assert.Null(previews[^1]);
        Assert.Equal("refresh", store.Value!.RefreshToken);
        Assert.Equal(DeviceId, store.Value.DeviceId);
        var result = await session.RewriteAsync(new("draft", RewriteTone.Concise));
        Assert.False(result.IsMock);
        Assert.Equal("Draft.", result.Text);
        Assert.Equal(7, session.SharedCreditsRemaining);
        Assert.Equal(5, calls);
    }

    [Fact]
    public async Task Expiry_clears_the_qr_and_never_polls_or_exchanges_after_deadline()
    {
        var calls = 0;
        using var http = CreateHttp((_, _) => Task.FromResult(++calls == 1
            ? CreatePairing(DateTimeOffset.UtcNow.AddMilliseconds(400))
            : throw new InvalidOperationException("Unexpected poll or exchange.")));
        var previews = new List<PairingDisplay?>();
        var session = new WindowsSessionClient(http, new CredentialStore(), "1.0.0");
        var error = await Assert.ThrowsAsync<WindowsApiException>(() => session.PairAsync("Test PC", previews.Add));
        Assert.Contains("expired", error.Message);
        Assert.Contains(previews, preview => preview?.QrPayload == QrPayload);
        Assert.Null(previews[^1]);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Cancellation_clears_the_qr_and_discards_late_approval()
    {
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        using var http = CreateHttp((_, _) => Task.FromResult(++calls switch
        {
            1 => CreatePairing(DateTimeOffset.UtcNow.AddMinutes(1)),
            2 => ApproveAfterCancellation(),
            _ => throw new InvalidOperationException("Unexpected exchange.")
        }));
        var store = new CredentialStore();
        var session = new WindowsSessionClient(http, store, "1.0.0");
        var previews = new List<PairingDisplay?>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.PairAsync("Test PC", previews.Add, cancellation.Token));
        Assert.Null(previews[^1]);
        Assert.Null(store.Value);
        Assert.Equal(2, calls);

        HttpResponseMessage ApproveAfterCancellation()
        {
            cancellation.Cancel();
            return Json(HttpStatusCode.OK, new { pairing_id = PairingId, status = "approved" });
        }
    }

    [Fact]
    public async Task Closing_during_exchange_keeps_the_session_created_by_the_backend()
    {
        using var closing = new CancellationTokenSource();
        var calls = 0;
        using var http = CreateHttp((_, _) => Task.FromResult(++calls switch
        {
            1 => CreatePairing(DateTimeOffset.UtcNow.AddMinutes(1)),
            2 => Json(HttpStatusCode.OK, new { pairing_id = PairingId, status = "approved" }),
            3 => CompleteExchange(),
            _ => throw new InvalidOperationException("Unexpected request.")
        }));
        var store = new CredentialStore();
        var session = new WindowsSessionClient(http, store, "1.0.0");
        await session.PairAsync("Test PC", _ => { }, closing.Token);
        Assert.Equal("refresh", store.Value!.RefreshToken);
        Assert.True(session.HasSession);
        Assert.Equal(3, calls);

        HttpResponseMessage CompleteExchange()
        {
            closing.Cancel();
            return Tokens("access", "refresh");
        }
    }

    [Fact]
    public async Task Transient_poll_failure_keeps_the_original_qr_and_resumes_until_approval()
    {
        var calls = 0;
        var previews = new List<PairingDisplay?>();
        using var http = CreateHttp((request, _) => Task.FromResult(++calls switch
        {
            1 => CreatePairing(DateTimeOffset.UtcNow.AddMinutes(1)),
            2 => throw new HttpRequestException(HttpRequestError.ConnectionError, "connection dropped"),
            3 => RecoveredPoll(request),
            4 => Tokens("access", "refresh"),
            _ => throw new InvalidOperationException("Unexpected request.")
        }));
        var session = new WindowsSessionClient(http, new CredentialStore(), "1.0.0");
        await session.PairAsync("Test PC", previews.Add);
        Assert.True(session.HasSession);
        Assert.Equal(4, calls);

        HttpResponseMessage RecoveredPoll(HttpRequestMessage request)
        {
            Assert.NotNull(Assert.Single(previews));
            Assert.Equal($"/api/v1/pairing/sessions/{PairingId}", request.RequestUri!.PathAndQuery);
            Assert.Equal(Secret, Assert.Single(request.Headers.GetValues("X-Pairing-Secret")));
            return Json(HttpStatusCode.OK, new { pairing_id = PairingId, status = "approved" });
        }
    }

    [Fact]
    public async Task Lost_exchange_response_does_not_retry_the_single_use_post()
    {
        var calls = 0;
        using var http = CreateHttp((_, _) => Task.FromResult(++calls switch
        {
            1 => CreatePairing(DateTimeOffset.UtcNow.AddMinutes(1)),
            2 => Json(HttpStatusCode.OK, new { pairing_id = PairingId, status = "approved" }),
            3 => throw new HttpRequestException(HttpRequestError.ResponseEnded, "sensitive fixture"),
            _ => throw new InvalidOperationException("Exchange must not be retried.")
        }));
        var session = new WindowsSessionClient(http, new CredentialStore(), "1.0.0");
        var failures = new List<BackendFailure>();
        session.RequestFailed += failures.Add;
        var error = await Assert.ThrowsAsync<WindowsApiException>(() => session.PairAsync("Test PC", _ => { }));
        Assert.Contains("Connection lost during exchange", error.Message);
        Assert.DoesNotContain("sensitive fixture", error.ToString());
        var failure = Assert.Single(failures);
        Assert.Equal("POST", failure.Method);
        Assert.Equal("/api/v1/pairing/sessions/{id}/exchange", failure.EndpointPath);
        Assert.Null(failure.HttpStatus);
        Assert.Equal("ResponseEnded", failure.ErrorCode);
        Assert.False(session.HasSession);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task Saved_session_rotates_refresh_token_before_sending_a_draft()
    {
        var calls = 0;
        var store = new CredentialStore { Value = new(DeviceId, "original-refresh") };
        using var http = CreateHttp(async (request, _) =>
        {
            if (++calls == 1)
            {
                Assert.Equal("/api/v1/auth/refresh-session", request.RequestUri!.AbsolutePath);
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                Assert.Equal(DeviceId, body.RootElement.GetProperty("device_id").GetString());
                Assert.Equal("windows", body.RootElement.GetProperty("platform").GetString());
                Assert.Equal("original-refresh", body.RootElement.GetProperty("refresh_token").GetString());
                return Tokens("fresh-access", "rotated-refresh");
            }
            Assert.Equal("rotated-refresh", store.Value!.RefreshToken);
            Assert.Equal("Bearer fresh-access", request.Headers.Authorization!.ToString());
            return Json(HttpStatusCode.OK, new { output_text = "Result." });
        });
        var session = new WindowsSessionClient(http, store, "1.0.0");
        Assert.Equal("Result.", (await session.RewriteAsync(new("draft", RewriteTone.Neutral))).Text);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Server_error_cannot_put_reflected_text_or_credentials_in_user_error()
    {
        using var http = CreateHttp((_, _) => Task.FromResult(Json(HttpStatusCode.Unauthorized,
            new { detail = new { error = "invalid_refresh_session", message = "original-refresh private-draft" } })));
        var store = new CredentialStore { Value = new(DeviceId, "original-refresh") };
        var session = new WindowsSessionClient(http, store, "1.0.0");
        var error = await Assert.ThrowsAsync<WindowsApiException>(() => session.RewriteAsync(new("private-draft", RewriteTone.Neutral)));
        Assert.DoesNotContain("original-refresh", error.ToString());
        Assert.DoesNotContain("private-draft", error.ToString());
        Assert.Null(store.Value);
    }

    [Fact]
    public async Task Rewrite_retries_a_rejected_access_token_with_the_same_request_id()
    {
        var calls = 0;
        string? firstRewrite = null;
        var store = new CredentialStore { Value = new(DeviceId, "original-refresh") };
        using var http = CreateHttp(async (request, _) =>
        {
            switch (++calls)
            {
                case 1:
                    return Tokens("first-access", "first-refresh");
                case 2:
                    Assert.Equal("first-access", request.Headers.Authorization?.Parameter);
                    firstRewrite = await request.Content!.ReadAsStringAsync();
                    return Json(HttpStatusCode.Unauthorized, new { });
                case 3:
                    Assert.Equal("/api/v1/auth/refresh-session", request.RequestUri!.AbsolutePath);
                    using (var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync()))
                        Assert.Equal("first-refresh", body.RootElement.GetProperty("refresh_token").GetString());
                    return Tokens("second-access", "second-refresh");
                case 4:
                    Assert.Equal("second-access", request.Headers.Authorization?.Parameter);
                    Assert.Equal(firstRewrite, await request.Content!.ReadAsStringAsync());
                    return Json(HttpStatusCode.OK, new { output_text = "Result." });
                default:
                    throw new InvalidOperationException("Unexpected request.");
            }
        });
        var session = new WindowsSessionClient(http, store, "1.0.0");
        Assert.Equal("Result.", (await session.RewriteAsync(new("draft", RewriteTone.Neutral))).Text);
        Assert.Equal("second-refresh", store.Value!.RefreshToken);
        Assert.Equal(4, calls);
    }

    [Fact]
    public async Task Shared_credit_exhaustion_is_reported_without_falling_back_to_mock()
    {
        var calls = 0;
        using var http = CreateHttp((_, _) => Task.FromResult(++calls == 1
            ? Tokens("access", "refresh")
            : Json(HttpStatusCode.TooManyRequests, new
            {
                detail = new { error = "quota_exceeded", quota_remaining = 0, message = "Do not surface server text." }
            })));
        var session = new WindowsSessionClient(http, new CredentialStore { Value = new(DeviceId, "refresh") }, "1.0.0");
        var error = await Assert.ThrowsAsync<WindowsApiException>(() => session.RewriteAsync(new("draft", RewriteTone.Neutral)));
        Assert.Contains("shared rewrite credits", error.Message);
        Assert.Equal(0, session.SharedCreditsRemaining);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Expired_access_and_rejected_refresh_block_the_next_draft()
    {
        var now = new TestClock(DateTimeOffset.UtcNow);
        var store = new CredentialStore { Value = new(DeviceId, "refresh") };
        var calls = 0;
        using var http = CreateHttp((request, _) => Task.FromResult(++calls switch
        {
            1 => Tokens("access", "rotated"),
            2 => Json(HttpStatusCode.OK, new { output_text = "Result.", quota_remaining = 7 }),
            3 => RejectExpiredSession(request),
            _ => throw new InvalidOperationException("Expired session must not send a rewrite.")
        }));
        var session = new WindowsSessionClient(http, store, "1.0.0", now);
        await session.RewriteAsync(new("first fixture", RewriteTone.Neutral));
        Assert.Equal(7, session.SharedCreditsRemaining);

        now.UtcNow = now.UtcNow.AddMinutes(16);
        var error = await Assert.ThrowsAsync<WindowsApiException>(
            () => session.RewriteAsync(new("second fixture", RewriteTone.Neutral)));
        Assert.Contains("Pair this PC", error.Message);
        Assert.Null(store.Value);
        Assert.False(session.HasSession);
        Assert.Equal(3, calls);

        static HttpResponseMessage RejectExpiredSession(HttpRequestMessage request)
        {
            Assert.Equal("/api/v1/auth/refresh-session", request.RequestUri!.AbsolutePath);
            return Json(HttpStatusCode.Unauthorized, new { detail = new { error = "invalid_refresh_session" } });
        }
    }

    private static HttpClient CreateHttp(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        => new(new Handler(handler)) { BaseAddress = new Uri("https://backend.test/") };

    private static HttpResponseMessage CreatePairing(DateTimeOffset expiry) => Json(HttpStatusCode.Created, new
    {
        pairing_id = PairingId, pairing_secret = Secret, qr_payload = QrPayload, confirmation_code = "012345",
        expires_at = expiry.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffff"), poll_interval_seconds = 1
    });

    private static HttpResponseMessage Tokens(string access, string refresh) => Json(HttpStatusCode.OK, new
    {
        device_id = DeviceId, access_token = access, refresh_token = refresh, token_type = "bearer",
        expires_in_seconds = 900, quota_remaining = 8
    });

    private static HttpResponseMessage Json(HttpStatusCode status, object body)
        => new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private sealed class CredentialStore : IRefreshCredentialStore
    {
        public RefreshCredential? Value { get; set; }
        public RefreshCredential? Load() => Value;
        public void Save(RefreshCredential value) => Value = value;
        public void Clear() => Value = null;
    }

    private sealed class TestClock(DateTimeOffset initial) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = initial;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request, cancellationToken);
    }
}
