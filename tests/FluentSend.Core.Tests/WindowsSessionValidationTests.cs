using System.Net;
using System.Net.Http.Json;
using FluentSend.Core.Authentication;
using FluentSend.Core.Rewrite;
using Xunit;

namespace FluentSend.Core.Tests;

public sealed class WindowsSessionValidationTests
{
    private const string Device = "win-0123456789abcdef0123456789abcdef";
    private const string RefreshPath = "/api/v1/auth/refresh-session";
    private const string UsagePath = "/api/v1/usage/me";
    private const string RewritePath = "/api/v1/ai/rewrite";
    private static readonly RewriteRequest Draft = new("private fixture", RewriteTone.Neutral);

    [Fact]
    public async Task Revoked_cached_session_is_checked_before_sending_another_draft()
    {
        var calls = new List<string>();
        var store = new CredentialStore();
        using var http = CreateHttp((request, _) =>
        {
            calls.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(calls.Count switch
            {
                1 => Tokens(),
                2 => Rewrite(),
                3 => Error(HttpStatusCode.Unauthorized, "invalid_auth_token"),
                4 => Error(HttpStatusCode.Unauthorized, "invalid_refresh_session"),
                _ => throw new InvalidOperationException("Unexpected request.")
            });
        });
        var session = new WindowsSessionClient(http, store, "1.0.0");
        var clearObserved = false;
        session.StateChanged += () =>
        {
            if (!session.HasSession)
                clearObserved = store.Value is null && session.SharedCreditsRemaining is null;
        };
        await session.RewriteAsync(Draft);

        await Assert.ThrowsAnyAsync<WindowsApiException>(() => session.RewriteAsync(Draft));

        Assert.Equal(new[] { RefreshPath, RewritePath, UsagePath, RefreshPath }, calls);
        Assert.False(session.HasSession);
        Assert.True(clearObserved);
        Assert.Null(store.Value);
    }

    [Fact]
    public async Task Startup_validation_clears_the_rejected_credential_without_a_provider_request()
    {
        var store = new CredentialStore();
        using var http = CreateHttp((request, _) =>
        {
            Assert.Equal(RefreshPath, request.RequestUri!.AbsolutePath);
            return Task.FromResult(Error(HttpStatusCode.Unauthorized, "invalid_refresh_session"));
        });
        var session = new WindowsSessionClient(http, store, "1.0.0");

        Assert.Equal(WindowsSessionStatus.RePairRequired, await session.ValidateSessionAsync());
        Assert.False(session.HasSession);
        Assert.Null(store.Value);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(401, "unrecognized_auth_error")]
    [InlineData(403, "not_allowed")]
    [InlineData(503, "service_unavailable")]
    public async Task Unconfirmed_failures_keep_the_credential_and_allow_recovery(int? status, string? code)
    {
        var store = new CredentialStore();
        var reachable = false;
        using var http = CreateHttp((request, _) =>
        {
            Assert.Equal(RefreshPath, request.RequestUri!.AbsolutePath);
            if (reachable) return Task.FromResult(Tokens());
            if (status is int value) return Task.FromResult(Error((HttpStatusCode)value, code!));
            throw new HttpRequestException(HttpRequestError.ConnectionError, "fixture offline");
        });
        var session = new WindowsSessionClient(http, store, "1.0.0");
        var original = store.Value;

        Assert.Equal(WindowsSessionStatus.Unavailable, await session.ValidateSessionAsync());
        Assert.True(session.HasSession);
        Assert.Same(original, store.Value);

        reachable = true;
        Assert.Equal(WindowsSessionStatus.Active, await session.ValidateSessionAsync());
        Assert.Equal("rotated-refresh", store.Value?.RefreshToken);
    }

    [Fact]
    public async Task Concurrent_validation_cancels_an_in_flight_action_and_prevents_a_queued_action()
    {
        var store = new CredentialStore();
        var providerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var providerCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var revoked = false;
        var providerCalls = 0;
        using var http = CreateHttp(async (request, stop) =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case RefreshPath:
                    return revoked ? Error(HttpStatusCode.Unauthorized, "invalid_refresh_session") : Tokens();
                case UsagePath:
                    Assert.Equal(HttpMethod.Get, request.Method);
                    Assert.Equal("fixture-access", request.Headers.Authorization?.Parameter);
                    return revoked ? Error(HttpStatusCode.Unauthorized, "invalid_auth_token") : Usage();
                case RewritePath:
                    Interlocked.Increment(ref providerCalls);
                    providerStarted.TrySetResult();
                    try { await Task.Delay(Timeout.InfiniteTimeSpan, stop); }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested)
                    {
                        providerCanceled.TrySetResult();
                        throw;
                    }
                    return Rewrite();
                default:
                    throw new InvalidOperationException("Unexpected endpoint.");
            }
        });
        var session = new WindowsSessionClient(http, store, "1.0.0");
        Assert.Equal(WindowsSessionStatus.Active, await session.ValidateSessionAsync());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var active = session.RewriteAsync(Draft);
        await providerStarted.Task.WaitAsync(timeout.Token);
        var queued = session.RewriteAsync(Draft);
        revoked = true;

        Assert.Equal(WindowsSessionStatus.RePairRequired, await session.ValidateSessionAsync(timeout.Token));
        await providerCanceled.Task.WaitAsync(timeout.Token);
        var activeError = await Assert.ThrowsAsync<WindowsApiException>(() => active.WaitAsync(TimeSpan.FromSeconds(5)));
        var queuedError = await Assert.ThrowsAsync<WindowsApiException>(() => queued.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("session_revoked", activeError.ErrorCode);
        Assert.Equal("session_revoked", queuedError.ErrorCode);
        Assert.Equal(1, providerCalls);
        Assert.Null(store.Value);
    }

    [Fact]
    public async Task Revocation_keeps_live_features_disconnected_if_windows_cannot_delete_the_saved_credential()
    {
        var store = new CredentialStore { FailRemoval = true };
        var requests = 0;
        using var http = CreateHttp((request, _) =>
        {
            ++requests;
            Assert.Equal(RefreshPath, request.RequestUri!.AbsolutePath);
            return Task.FromResult(Error(HttpStatusCode.Unauthorized, "invalid_refresh_session"));
        });
        var session = new WindowsSessionClient(http, store, "1.0.0");

        Assert.Equal(WindowsSessionStatus.RePairRequired, await session.ValidateSessionAsync());

        Assert.False(session.HasSession);
        Assert.Null(session.SharedCreditsRemaining);
        Assert.True(store.ClearAttempted);
        var error = await Assert.ThrowsAsync<WindowsApiException>(() => session.RewriteAsync(Draft));
        Assert.Equal("session_revoked", error.ErrorCode);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task Caller_cancellation_still_cancels_the_request_without_disconnecting_the_session()
    {
        var store = new CredentialStore();
        var providerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = CreateHttp(async (request, stop) =>
        {
            if (request.RequestUri!.AbsolutePath == RefreshPath) return Tokens();
            Assert.Equal(RewritePath, request.RequestUri!.AbsolutePath);
            providerStarted.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, stop);
            return Rewrite();
        });
        var session = new WindowsSessionClient(http, store, "1.0.0");
        using var cancellation = new CancellationTokenSource();
        var pending = session.RewriteAsync(Draft, cancellation.Token);
        await providerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(WindowsSessionStatus.Active, session.SessionStatus);
        Assert.NotNull(store.Value);
    }

    private static HttpResponseMessage Tokens() => Json(HttpStatusCode.OK, new
    {
        device_id = Device, access_token = "fixture-access", refresh_token = "rotated-refresh",
        token_type = "bearer", expires_in_seconds = 900, quota_remaining = 8
    });

    private static HttpResponseMessage Usage() => Json(HttpStatusCode.OK, new
    {
        device_id = Device, quota_remaining = 8
    });

    private static HttpResponseMessage Rewrite() => Json(HttpStatusCode.OK, new
    {
        output_text = "Result.", quota_remaining = 7
    });

    private static HttpResponseMessage Error(HttpStatusCode status, string code) => Json(status, new
    {
        error = true, error_id = "fixture", detail = new { error = code, message = "Fixture response." }
    });

    private static HttpResponseMessage Json(HttpStatusCode status, object body) => new(status)
    {
        Content = JsonContent.Create(body)
    };

    private static HttpClient CreateHttp(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        => new(new Handler(send)) { BaseAddress = new Uri("https://backend.test") };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request, cancellationToken);
    }

    private sealed class CredentialStore : IRefreshCredentialStore
    {
        public RefreshCredential? Value { get; private set; } = new(Device, "saved-refresh");
        public RefreshCredential? Load() => Value;
        public void Save(RefreshCredential credential) => Value = credential;
        public bool FailRemoval { get; init; }
        public bool ClearAttempted { get; private set; }

        public void Clear()
        {
            ClearAttempted = true;
            if (FailRemoval) throw new IOException("Fixture: Windows could not delete the file.");
            Value = null;
        }
    }
}
