using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentSend.Core.Rewrite;

namespace FluentSend.Core.Authentication;

public sealed record PairingDisplay(string QrPayload, string ConfirmationCode, DateTimeOffset ExpiresAt)
{
    public override string ToString() => nameof(PairingDisplay);
}

public sealed record RefreshCredential(string DeviceId, string RefreshToken)
{
    public override string ToString() => nameof(RefreshCredential);
}

public interface IRefreshCredentialStore
{
    RefreshCredential? Load();
    void Save(RefreshCredential credential);
    void Clear();
}

public class WindowsApiException(string message) : Exception(message);

public enum PairingProgress { Connecting, WaitingForApproval, ConnectionLost, Approved }

public sealed record BackendFailure(string Method, string EndpointPath, int? HttpStatus,
    string ErrorCode, long ElapsedMilliseconds);

public sealed class WindowsSessionClient(HttpClient http, IRefreshCredentialStore store, string appVersion,
    TimeProvider? clock = null) : IRewriteService
{
    private const string PairingPath = "/api/v1/pairing/sessions";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private RefreshCredential? _refresh;
    private string? _accessToken;
    private DateTimeOffset _accessExpiresAt;
    private bool _loaded;

    public event Action? StateChanged;
    public event Action<BackendFailure>? RequestFailed;
    public bool HasSession => _refresh is not null;
    public int? SharedCreditsRemaining { get; private set; }

    public void LoadSavedSession()
    {
        if (_loaded) return;
        _refresh = store.Load();
        _loaded = true;
        StateChanged?.Invoke();
    }

    public async Task PairAsync(string deviceName, Action<PairingDisplay?> show, CancellationToken cancellationToken = default,
        Action<PairingProgress>? reportProgress = null)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            LoadSavedSession();
            if (HasSession) throw new WindowsApiException("This PC already has a Windows session.");
            reportProgress?.Invoke(PairingProgress.Connecting);
            var pairing = await SendAsync<PairingResponse>(HttpMethod.Post, PairingPath, cancellationToken,
                body: new { platform = "windows", device_name = deviceName }, expectedStatus: HttpStatusCode.Created);
            if (!Guid.TryParseExact(pairing.PairingId, "D", out _) ||
                !Regex.IsMatch(pairing.PairingSecret ?? "", @"\Aps_[A-Za-z0-9_-]{1,197}\z") ||
                !Regex.IsMatch(pairing.ConfirmationCode ?? "", @"\A[0-9]{6}\z") ||
                !Regex.IsMatch(pairing.QrPayload ?? "", @"\Avoxora://pair\?v=1&pid=" + pairing.PairingId + @"&code=pa_[A-Za-z0-9_-]{1,197}\z") ||
                !DateTimeOffset.TryParse(pairing.ExpiresAt, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var expiresAt) ||
                pairing.PollIntervalSeconds is < 1 or > 60)
                throw InvalidResponse();

            cancellationToken.ThrowIfCancellationRequested();
            var remaining = expiresAt - _clock.GetUtcNow();
            if (remaining <= TimeSpan.Zero) throw ExpiredPairing();
            if (remaining > TimeSpan.FromMinutes(20)) throw InvalidResponse();
            using var expiry = new CancellationTokenSource(remaining, _clock);
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, expiry.Token);
            show(new(pairing.QrPayload!, pairing.ConfirmationCode!, expiresAt));
            reportProgress?.Invoke(PairingProgress.WaitingForApproval);
            var path = $"{PairingPath}/{pairing.PairingId}";
            var pollInterval = TimeSpan.FromSeconds(pairing.PollIntervalSeconds);
            var nextDelay = pollInterval;
            var connectionLost = false;
            try
            {
                while (true)
                {
                    var timeLeft = expiresAt - _clock.GetUtcNow();
                    if (timeLeft <= TimeSpan.Zero) throw PairingDeadlineReached(connectionLost);
                    if (nextDelay < timeLeft)
                    {
                        await Task.Delay(nextDelay, _clock, waiting.Token);
                    }
                    else
                    {
                        while (_clock.GetUtcNow() < expiresAt)
                        {
                            var rem = expiresAt - _clock.GetUtcNow();
                            if (rem <= TimeSpan.Zero) break;
                            await Task.Delay(rem, _clock, waiting.Token);
                        }
                        throw PairingDeadlineReached(connectionLost);
                    }
                    if (_clock.GetUtcNow() >= expiresAt) throw PairingDeadlineReached(connectionLost);
                    PairingStatusResponse response;
                    try
                    {
                        response = await SendAsync<PairingStatusResponse>(HttpMethod.Get, path, waiting.Token,
                            pairingSecret: pairing.PairingSecret);
                    }
                    catch (ApiFailure error) when (error.IsTransient)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!connectionLost) reportProgress?.Invoke(PairingProgress.ConnectionLost);
                        connectionLost = true;
                        var backoff = TimeSpan.FromSeconds(Math.Max(pollInterval.TotalSeconds,
                            Math.Min(15, nextDelay.TotalSeconds * 2)));
                        nextDelay = error.RetryAfter > backoff ? error.RetryAfter.Value : backoff;
                        continue;
                    }
                    waiting.Token.ThrowIfCancellationRequested();
                    if (_clock.GetUtcNow() >= expiresAt) throw ExpiredPairing();
                    if (response.PairingId != pairing.PairingId) throw InvalidResponse();
                    if (response.Status == "approved") break;
                    if (response.Status != "pending")
                        throw response.Status switch
                        {
                            "expired" => ExpiredPairing(),
                            "rejected" => new WindowsApiException("Pairing was declined on Android. Start a new session to try again."),
                            "locked" => new WindowsApiException("Too many approval attempts. Start a new pairing session."),
                            "redeemed" => new WindowsApiException("This pairing session was already used. Start a new session."),
                            _ => InvalidResponse()
                        };
                    if (connectionLost) reportProgress?.Invoke(PairingProgress.WaitingForApproval);
                    connectionLost = false;
                    nextDelay = pollInterval;
                }
            }
            catch (OperationCanceledException) when (expiry.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw PairingDeadlineReached(connectionLost);
            }

            show(null);
            cancellationToken.ThrowIfCancellationRequested();
            if (_clock.GetUtcNow() >= expiresAt) throw ExpiredPairing();
            reportProgress?.Invoke(PairingProgress.Approved);
            // Exchange consumes the challenge. Finish saving the new session once the request starts.
            TokenResponse tokens;
            try
            {
                tokens = await SendAsync<TokenResponse>(HttpMethod.Post, $"{path}/exchange", CancellationToken.None,
                    body: new { pairing_secret = pairing.PairingSecret, app_version = appVersion });
            }
            catch (ApiFailure error) when (error.Status is null)
            {
                throw new WindowsApiException("Connection lost during exchange. Windows could not confirm that pairing completed. Check linked devices on Android before trying again.");
            }
            SaveSession(tokens);
        }
        finally
        {
            _gate.Release();
            show(null);
        }
    }

    public async Task<RewriteResult> RewriteAsync(RewriteRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > RewriteLimits.LiveMaxInputLength)
            throw new WindowsApiException("Enter between 1 and 4,000 characters for a live rewrite.");
        var tone = request.Tone switch
        {
            RewriteTone.Neutral => "fix_grammar",
            RewriteTone.Professional => "professional",
            RewriteTone.Friendly => "casual",
            RewriteTone.Concise => "shorten",
            _ => throw new WindowsApiException("Choose a supported tone.")
        };
        var isTranslate = !string.IsNullOrWhiteSpace(request.Language) &&
                          !request.Language.Equals("Original", StringComparison.OrdinalIgnoreCase) &&
                          !request.Language.Equals("Auto", StringComparison.OrdinalIgnoreCase);
        object body = isTranslate
            ? new { raw_text = request.Text, tone, save_history = false, client_request_id = Guid.NewGuid().ToString("D"), output_language = request.Language!.ToLowerInvariant(), language_mode = "translate" }
            : new { raw_text = request.Text, tone, save_history = false, client_request_id = Guid.NewGuid().ToString("D") };
        await _gate.WaitAsync(cancellationToken);
        try
        {
            LoadSavedSession();
            if (!HasSession) throw PairRequired();
            cancellationToken.ThrowIfCancellationRequested();
            if (_accessToken is null || _accessExpiresAt <= _clock.GetUtcNow().AddSeconds(30))
                await RefreshAsync();
            cancellationToken.ThrowIfCancellationRequested();
            RewriteResponse result;
            try
            {
                result = await SendAsync<RewriteResponse>(HttpMethod.Post, "/api/v1/ai/rewrite", cancellationToken,
                    body: body, bearer: _accessToken);
            }
            catch (ApiFailure error) when (error.Status == HttpStatusCode.Unauthorized)
            {
                _accessToken = null;
                cancellationToken.ThrowIfCancellationRequested();
                await RefreshAsync();
                cancellationToken.ThrowIfCancellationRequested();
                result = await SendAsync<RewriteResponse>(HttpMethod.Post, "/api/v1/ai/rewrite", cancellationToken,
                    body: body, bearer: _accessToken);
            }
            if (string.IsNullOrWhiteSpace(result.OutputText)) throw InvalidResponse();
            SharedCreditsRemaining = result.QuotaRemaining ?? result.CloudRemaining;
            StateChanged?.Invoke();
            return new(result.OutputText, false);
        }
        catch (ApiFailure error) when (error.IsQuotaExceeded)
        {
            SharedCreditsRemaining = error.CreditsRemaining;
            StateChanged?.Invoke();
            throw new WindowsApiException("Your account is out of shared rewrite credits.");
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RefreshAsync()
    {
        var credential = _refresh ?? throw PairRequired();
        // Once a refresh starts, keep its rotated credential even if the rewrite is cancelled.
        try
        {
            var tokens = await SendAsync<TokenResponse>(HttpMethod.Post, "/api/v1/auth/refresh-session", CancellationToken.None,
                body: new { device_id = credential.DeviceId, refresh_token = credential.RefreshToken, platform = "windows", app_version = appVersion });
            if (tokens.DeviceId != credential.DeviceId) throw InvalidResponse();
            SaveSession(tokens);
        }
        catch (ApiFailure error) when (error.Status == HttpStatusCode.Unauthorized)
        {
            _accessToken = null;
            _refresh = null;
            SharedCreditsRemaining = null;
            StateChanged?.Invoke();
            store.Clear();
            throw PairRequired();
        }
    }

    private void SaveSession(TokenResponse tokens)
    {
        if (!Regex.IsMatch(tokens.DeviceId ?? "", @"\Awin-[0-9a-f]{32}\z") ||
            !Regex.IsMatch(tokens.AccessToken ?? "", @"\A[A-Za-z0-9._~+/-]+=*\z") ||
            string.IsNullOrWhiteSpace(tokens.RefreshToken) || tokens.RefreshToken.Length > 300 ||
            !string.Equals(tokens.TokenType, "bearer", StringComparison.OrdinalIgnoreCase) ||
            tokens.ExpiresInSeconds <= 0)
            throw InvalidResponse();
        var credential = new RefreshCredential(tokens.DeviceId!, tokens.RefreshToken);
        store.Save(credential);
        _refresh = credential;
        _accessToken = tokens.AccessToken;
        _accessExpiresAt = _clock.GetUtcNow().AddSeconds(tokens.ExpiresInSeconds);
        SharedCreditsRemaining = tokens.QuotaRemaining;
        StateChanged?.Invoke();
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, CancellationToken cancellationToken,
        object? body = null, string? pairingSecret = null, string? bearer = null, HttpStatusCode expectedStatus = HttpStatusCode.OK)
    {
        var started = Stopwatch.GetTimestamp();
        HttpStatusCode? status = null;
        try
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null) request.Content = JsonContent.Create(body);
            if (pairingSecret is not null) request.Headers.Add("X-Pairing-Secret", pairingSecret);
            if (bearer is not null) request.Headers.Authorization = new("Bearer", bearer);
            using var response = await http.SendAsync(request, cancellationToken);
            status = response.StatusCode;
            if (status != expectedStatus)
            {
                var failure = await ReadFailureAsync(response, cancellationToken);
                throw Report(failure);
            }
            return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken) ?? throw InvalidResponse();
        }
        catch (JsonException)
        {
            throw Report(new ApiFailure(status, "invalid_response", InvalidResponse().Message));
        }
        catch (HttpRequestException error)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var code = error.HttpRequestError.ToString();
            for (var inner = error.InnerException; inner is not null; inner = inner.InnerException)
            {
                if (inner is not SocketException socket) continue;
                code += $".{socket.SocketErrorCode}";
                break;
            }
            var transient = error.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError
                or HttpRequestError.ResponseEnded or HttpRequestError.HttpProtocolError or HttpRequestError.Unknown;
            var message = error.HttpRequestError == HttpRequestError.SecureConnectionError
                ? "Could not establish a secure connection to the backend."
                : "Connection lost. Could not reach the backend. Try again.";
            throw Report(new ApiFailure(status, code, message, transient));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Report(new ApiFailure(status, "request_timeout", "Connection lost. The backend took too long to respond.", true));
        }

        ApiFailure Report(ApiFailure failure)
        {
            var endpoint = path.StartsWith(PairingPath + "/", StringComparison.Ordinal)
                ? PairingPath + (path.EndsWith("/exchange", StringComparison.Ordinal) ? "/{id}/exchange" : "/{id}")
                : path;
            RequestFailed?.Invoke(new(method.Method, endpoint, (int?)failure.Status, failure.Code,
                (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds));
            return failure;
        }
    }

    private async Task<ApiFailure> ReadFailureAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        // Read only the known error fields. Backend message text can contain reflected input.
        var status = response.StatusCode;
        ErrorDetail? detail = null;
        try
        {
            detail = (await response.Content.ReadFromJsonAsync<ErrorEnvelope>(JsonOptions, cancellationToken))?.Detail;
        }
        catch (JsonException) { }
        var code = detail?.Error switch
        {
            "pairing_not_found" or "not_found" or "pairing_not_approved" or "pairing_already_redeemed"
                or "pairing_expired" or "invalid_refresh_session" or "invalid_auth_token" or "quota_exceeded"
                or "rate_limit_exceeded" or "unsupported_platform" => detail.Error,
            _ => response.IsSuccessStatusCode ? "unexpected_status" : "http_error"
        };
        var message = code switch
        {
            "pairing_expired" => ExpiredPairing().Message,
            "pairing_not_found" => "This pairing session is no longer available. Start pairing again.",
            "pairing_not_approved" => "Android approval could not be confirmed. Start pairing again.",
            "pairing_already_redeemed" => "This pairing session was already used. Check linked devices on Android.",
            _ => status switch
            {
                HttpStatusCode.Unauthorized => "The Windows session was rejected. Try again or pair this PC again.",
                HttpStatusCode.NotFound => "The backend endpoint is unavailable.",
                HttpStatusCode.TooManyRequests => "The backend is rate limiting requests. Wait before trying again.",
                _ => "The backend could not complete the request. Try again."
            }
        };
        var transient = status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
            or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;
        var retryAfter = response.Headers.RetryAfter?.Delta;
        if (retryAfter is null && response.Headers.RetryAfter?.Date is DateTimeOffset date)
            retryAfter = date - _clock.GetUtcNow();
        return new ApiFailure(status, code, message, transient, retryAfter,
            code == "quota_exceeded" ? detail?.QuotaRemaining : null);
    }

    private static WindowsApiException PairRequired() => new("Pair this PC with your account to use live rewriting.");
    private static WindowsApiException ExpiredPairing() => new("The pairing QR expired. Start a new pairing session.");
    private static WindowsApiException PairingDeadlineReached(bool connectionLost) => connectionLost
        ? new("Connection lost. The pairing window ended before Windows could reconnect. Start pairing again.")
        : ExpiredPairing();
    private static WindowsApiException InvalidResponse() => new("The backend returned an invalid response.");

    private sealed class ApiFailure(HttpStatusCode? status, string code, string message, bool isTransient = false,
        TimeSpan? retryAfter = null, int? creditsRemaining = null)
        : WindowsApiException(message)
    {
        public HttpStatusCode? Status { get; } = status;
        public string Code { get; } = code;
        public bool IsTransient { get; } = isTransient;
        public TimeSpan? RetryAfter { get; } = retryAfter;
        public bool IsQuotaExceeded => Code == "quota_exceeded";
        public int? CreditsRemaining { get; } = creditsRemaining;
    }

    private sealed class PairingResponse
    {
        public string? PairingId { get; init; }
        public string? PairingSecret { get; init; }
        public string? QrPayload { get; init; }
        public string? ConfirmationCode { get; init; }
        public string? ExpiresAt { get; init; }
        public int PollIntervalSeconds { get; init; }
    }

    private sealed class PairingStatusResponse
    {
        public string? PairingId { get; init; }
        public string? Status { get; init; }
    }

    private sealed class TokenResponse
    {
        public string? DeviceId { get; init; }
        public string? AccessToken { get; init; }
        public string? RefreshToken { get; init; }
        public string? TokenType { get; init; }
        public int ExpiresInSeconds { get; init; }
        public int? QuotaRemaining { get; init; }
    }

    private sealed class RewriteResponse
    {
        public string? OutputText { get; init; }
        public int? QuotaRemaining { get; init; }
        public int? CloudRemaining { get; init; }
    }

    private sealed class ErrorEnvelope
    {
        public ErrorDetail? Detail { get; init; }
    }

    private sealed class ErrorDetail
    {
        public string? Error { get; init; }
        public int? QuotaRemaining { get; init; }
    }
}
