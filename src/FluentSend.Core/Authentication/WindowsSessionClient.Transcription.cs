using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using FluentSend.Core.Voice;

namespace FluentSend.Core.Authentication;

public sealed partial class WindowsSessionClient
{
    private const string TranscriptionPath = "/api/v1/voice/transcribe";

    // Match fixed schema names so reflected input cannot escape via a response key.
    private static readonly string[] TranscriptionFields =
    [
        "transcript", "request_id", "language_requested", "language_detected", "duration_seconds",
        "stt_provider", "stt_model", "stt_latency_ms", "charged", "error", "error_id", "detail", "text"
    ];

    private static readonly string[] TranscriptionErrorFields =
    [
        "error", "message", "error_id", "request_id", "retryable", "charged", "quota_remaining",
        "credits_remaining", "min_seconds", "max_seconds", "max_bytes"
    ];

    public async Task<VoiceTranscription> TranscribeAsync(VoiceClip clip, VoiceLanguage language,
        CancellationToken cancellationToken = default)
    {
        if (clip.Pcm16Mono.Length < VoiceClip.MinimumBytes)
            throw new WindowsApiException("Record between 0.3 and 30 seconds of audio.");
        var languageCode = language switch
        {
            VoiceLanguage.Auto => "auto",
            VoiceLanguage.English => "en",
            VoiceLanguage.Hindi => "hi",
            VoiceLanguage.Hinglish => "hinglish",
            _ => throw new WindowsApiException("Choose a supported transcription language.")
        };
        var id = Guid.NewGuid().ToString("D");
        var wav = clip.ToWave();
        IReadOnlyList<string> fields = [];
        WindowsApiException? voiceFailure = null;
        try
        {
            return await WithSessionAsync(async (bearer, stop) =>
            {
                fields = [];
                try
                {
                    var result = await SendAsync<TranscriptionResponse>(HttpMethod.Post, TranscriptionPath, stop,
                        bearer: bearer, content: CreateUpload, observeResponse: json => fields = ObserveFields(json));
                    if (string.IsNullOrWhiteSpace(result.Transcript) || result.Charged != false)
                        throw new WindowsApiException(InvalidResponse().Message, (int)HttpStatusCode.OK, "invalid_response");
                    var provider = result.SttProvider switch
                    {
                        "deepinfra" or "sarvam" or "openai" => result.SttProvider,
                        _ => "unknown"
                    };
                    return new VoiceTranscription(result.Transcript, provider, result.SttLatencyMs, false)
                    {
                        Diagnostic = new((int)HttpStatusCode.OK, null, fields, _buildVersion)
                    };
                }
                catch (WindowsApiException error)
                {
                    voiceFailure = error;
                    throw;
                }
            }, cancellationToken, retryOnlyKnownAuthFailure: true);
        }
        catch (WindowsApiException error)
        {
            // A refresh failure must not inherit response fields from a previous STT attempt.
            var fromVoice = ReferenceEquals(error, voiceFailure) ||
                error.ErrorCode == "quota_exceeded" && voiceFailure?.ErrorCode == "quota_exceeded";
            var diagnostic = new VoiceTranscriptionDiagnostic(error.HttpStatus, error.ErrorCode,
                fromVoice ? fields : [], _buildVersion);
            throw new VoiceTranscriptionException(TranscriptionMessage(error, fromVoice), diagnostic);
        }
        finally { CryptographicOperations.ZeroMemory(wav); }

        MultipartFormDataContent CreateUpload()
        {
            var upload = new MultipartFormDataContent();
            var audio = new ByteArrayContent(wav);
            audio.Headers.ContentType = new("audio/wav");
            upload.Add(audio, "audio", "mic.wav");
            upload.Add(new StringContent(languageCode), "language");
            upload.Add(new StringContent(id), "client_request_id");
            return upload;
        }
    }

    private static IReadOnlyList<string> ObserveFields(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object) return [];
        var fields = new List<string>();
        foreach (var field in TranscriptionFields)
            if (json.TryGetProperty(field, out _)) fields.Add(field);
        if (json.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.Object)
        {
            foreach (var field in TranscriptionErrorFields)
                if (detail.TryGetProperty(field, out _)) fields.Add($"detail.{field}");
        }
        return fields;
    }

    private static string TranscriptionMessage(WindowsApiException error, bool fromVoice) => error.ErrorCode switch
    {
        "invalid_response" when !fromVoice => "The server returned an unexpected Windows session response. Open Account and check the connection before trying again.",
        "invalid_response" => "FluentSend received an invalid transcription response. Record a new take and try again.",
        "quota_exceeded" => "Your account is out of shared rewrite credits. Check your allowance in Account before trying again.",
        "pair_required" => "Pair this PC from Account to transcribe.",
        "session_revoked" => "Your Windows session has expired or was revoked. Pair this PC again from Account.",
        "request_timeout" or "stt_timeout" => "Transcription timed out. Record a new take and try again.",
        var code when code?.StartsWith("NameResolutionError", StringComparison.Ordinal) == true ||
            code?.StartsWith("ConnectionError", StringComparison.Ordinal) == true =>
            "Could not reach FluentSend. Check your internet connection, then record a new take.",
        _ when error.HttpStatus is (int)HttpStatusCode.RequestTimeout or (int)HttpStatusCode.GatewayTimeout =>
            "Transcription timed out. Record a new take and try again.",
        _ => error.Message
    };

    private sealed class TranscriptionResponse
    {
        public string? Transcript { get; init; }
        public string? SttProvider { get; init; }
        public int? SttLatencyMs { get; init; }
        public bool? Charged { get; init; }
    }
}
