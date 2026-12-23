using System.Diagnostics;
using System.IO.Pipes;
using FluentSend.Core.Voice;
using FluentSend.SpeechWorker;

if (args.Contains("--check", StringComparer.OrdinalIgnoreCase))
{
    Console.WriteLine($"FluentSend.SpeechWorker ready (runtime=sherpa-onnx, engine={SherpaOnlineEngine.Id}, cpu_cores={Environment.ProcessorCount})");
    return 0;
}

string? pipeName = null;
for (var i = 0; i < args.Length - 1; i++)
{
    if (string.Equals(args[i], "--pipe", StringComparison.OrdinalIgnoreCase))
    {
        pipeName = args[i + 1];
        break;
    }
}

if (string.IsNullOrWhiteSpace(pipeName))
{
    Console.Error.WriteLine("Usage: FluentSend.SpeechWorker --pipe <name> | --check");
    return 2;
}

using var engine = new SherpaOnlineEngine();
using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

try
{
    await pipe.ConnectAsync(10_000).ConfigureAwait(false);
}
catch
{
    return 1;
}

while (pipe.IsConnected)
{
    SpeechWorkerMessage? message;
    try
    {
        message = await SpeechWorkerProtocol.ReadAsync(pipe).ConfigureAwait(false);
    }
    catch
    {
        break;
    }

    if (message is null) break;

    var started = Stopwatch.GetTimestamp();
    SpeechWorkerMessage response;
    switch (message.Type)
    {
        case SpeechWorkerCommands.Health:
            response = HealthResponse(engine.Health(), message.RequestId);
            break;

        case SpeechWorkerCommands.LoadModel:
            var loaded = string.IsNullOrWhiteSpace(message.ModelDir)
                ? new SpeechEngineHealth(SpeechEngineStatus.Unavailable, SherpaOnlineEngine.Id, ReasonCode: "model_dir_missing")
                : engine.LoadModel(message.ModelDir, message.Threads ?? 0);
            response = HealthResponse(loaded, message.RequestId);
            break;

        case SpeechWorkerCommands.UnloadModel:
            engine.Unload();
            response = HealthResponse(engine.Health(), message.RequestId);
            break;

        case SpeechWorkerCommands.StartSession:
            var startError = string.IsNullOrWhiteSpace(message.SessionId)
                ? "session_id_missing"
                : engine.StartSession(message.SessionId, message.Language);
            response = startError is null
                ? new SpeechWorkerMessage(SpeechWorkerCommands.ResponseOk, RequestId: message.RequestId, SessionId: message.SessionId)
                : new SpeechWorkerMessage(SpeechWorkerCommands.ResponseError, RequestId: message.RequestId, SessionId: message.SessionId, ReasonCode: startError);
            break;

        case SpeechWorkerCommands.AudioChunk:
            if (string.IsNullOrWhiteSpace(message.SessionId) || string.IsNullOrWhiteSpace(message.PcmBase64))
            {
                response = new SpeechWorkerMessage(SpeechWorkerCommands.ResponseError, RequestId: message.RequestId, SessionId: message.SessionId, ReasonCode: "invalid_audio_chunk");
                break;
            }
            var (partial, pushError) = engine.PushAudio(message.SessionId, message.PcmBase64);
            var pushLatency = (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            response = pushError is not null
                ? new SpeechWorkerMessage(SpeechWorkerCommands.ResponseError, RequestId: message.RequestId, SessionId: message.SessionId, ReasonCode: pushError)
                : partial is not null
                    ? new SpeechWorkerMessage(SpeechWorkerCommands.ResponseSegment, RequestId: message.RequestId, SessionId: message.SessionId,
                        Text: partial, IsFinal: false, LatencyMs: pushLatency, EngineId: SherpaOnlineEngine.Id)
                    : new SpeechWorkerMessage(SpeechWorkerCommands.ResponseOk, RequestId: message.RequestId, SessionId: message.SessionId);
            break;

        case SpeechWorkerCommands.CompleteSession:
            if (string.IsNullOrWhiteSpace(message.SessionId))
            {
                response = new SpeechWorkerMessage(SpeechWorkerCommands.ResponseError, RequestId: message.RequestId, ReasonCode: "session_id_missing");
                break;
            }
            var (finalText, completeError) = engine.CompleteSession(message.SessionId);
            var finalLatency = (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            response = completeError is not null
                ? new SpeechWorkerMessage(SpeechWorkerCommands.ResponseError, RequestId: message.RequestId, SessionId: message.SessionId, ReasonCode: completeError)
                : new SpeechWorkerMessage(SpeechWorkerCommands.ResponseSegment, RequestId: message.RequestId, SessionId: message.SessionId,
                    Text: finalText ?? "", IsFinal: true, LatencyMs: finalLatency, EngineId: SherpaOnlineEngine.Id);
            break;

        case SpeechWorkerCommands.CancelSession:
            if (!string.IsNullOrWhiteSpace(message.SessionId))
                engine.CancelSession(message.SessionId);
            response = new SpeechWorkerMessage(SpeechWorkerCommands.ResponseOk, RequestId: message.RequestId, SessionId: message.SessionId);
            break;

        case SpeechWorkerCommands.Shutdown:
            await SpeechWorkerProtocol.WriteAsync(pipe, new SpeechWorkerMessage(SpeechWorkerCommands.ResponseOk, RequestId: message.RequestId)).ConfigureAwait(false);
            return 0;

        default:
            response = new SpeechWorkerMessage(SpeechWorkerCommands.ResponseError, RequestId: message.RequestId, ReasonCode: "unknown_command");
            break;
    }

    try
    {
        await SpeechWorkerProtocol.WriteAsync(pipe, response).ConfigureAwait(false);
    }
    catch
    {
        break;
    }
}

return 0;

static SpeechWorkerMessage HealthResponse(SpeechEngineHealth health, string? requestId) => new(
    SpeechWorkerCommands.ResponseHealth,
    RequestId: requestId,
    Status: health.Status.ToString(),
    EngineId: health.EngineId,
    ModelId: health.ModelId,
    ReasonCode: health.ReasonCode);
