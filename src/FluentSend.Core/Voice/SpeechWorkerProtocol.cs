using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FluentSend.Core.Voice;

/// <summary>
/// Length-prefixed JSON envelope exchanged between FluentSend Desktop and FluentSend.SpeechWorker
/// over a current-user-only Named Pipe.
/// </summary>
public sealed record SpeechWorkerMessage(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("request_id")] string? RequestId = null,
    [property: JsonPropertyName("session_id")] string? SessionId = null,
    [property: JsonPropertyName("language")] string? Language = null,
    [property: JsonPropertyName("pcm_base64")] string? PcmBase64 = null,
    [property: JsonPropertyName("model_dir")] string? ModelDir = null,
    [property: JsonPropertyName("threads")] int? Threads = null,
    [property: JsonPropertyName("status")] string? Status = null,
    [property: JsonPropertyName("engine_id")] string? EngineId = null,
    [property: JsonPropertyName("model_id")] string? ModelId = null,
    [property: JsonPropertyName("text")] string? Text = null,
    [property: JsonPropertyName("is_final")] bool? IsFinal = null,
    [property: JsonPropertyName("latency_ms")] int? LatencyMs = null,
    [property: JsonPropertyName("reason_code")] string? ReasonCode = null)
{
    // Never leak raw audio or transcript text in logs or exception messages.
    public override string ToString() => $"{nameof(SpeechWorkerMessage)} {{ Type = {Type}, Status = {Status}, ReasonCode = {ReasonCode} }}";
}

public static class SpeechWorkerCommands
{
    public const string Health = "health";
    public const string LoadModel = "load_model";
    public const string UnloadModel = "unload_model";
    public const string StartSession = "start_session";
    public const string AudioChunk = "audio_chunk";
    public const string CompleteSession = "complete_session";
    public const string CancelSession = "cancel_session";
    public const string Shutdown = "shutdown";

    public const string ResponseOk = "ok";
    public const string ResponseSegment = "segment";
    public const string ResponseError = "error";
    public const string ResponseHealth = "health";
}

public static class SpeechWorkerProtocol
{
    public const int MaxFrameBytes = 4 * 1024 * 1024; // 4 MiB hard cap

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static async Task WriteAsync(Stream stream, SpeechWorkerMessage message, CancellationToken cancellationToken = default)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        if (payload.Length > MaxFrameBytes)
            throw new InvalidDataException($"IPC frame size {payload.Length} exceeds limit of {MaxFrameBytes} bytes.");
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<SpeechWorkerMessage?> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        var header = new byte[4];
        var read = await ReadExactAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (read == 0) return null; // Clean EOF
        if (read < 4) throw new EndOfStreamException("Truncated IPC frame header.");

        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > MaxFrameBytes)
            throw new InvalidDataException($"Invalid IPC frame length: {length}");

        var payload = new byte[length];
        var payloadRead = await ReadExactAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        if (payloadRead < length) throw new EndOfStreamException("Truncated IPC frame payload.");

        return JsonSerializer.Deserialize<SpeechWorkerMessage>(payload, JsonOptions)
            ?? throw new InvalidDataException("Empty IPC message.");
    }

    private static async Task<int> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken).ConfigureAwait(false);
            if (count == 0) return offset;
            offset += count;
        }
        return offset;
    }
}
