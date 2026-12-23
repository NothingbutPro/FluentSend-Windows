using System.Text;
using System.Threading.Channels;
using FluentSend.Core.Voice;
using Xunit;

namespace FluentSend.Core.Tests;

public sealed class ModelPackAndProtocolTests
{
    [Fact]
    public void Model_pack_verifier_validates_hashes_and_rejects_tampering_and_traversal()
    {
        var dir = Directory.CreateTempSubdirectory("FluentSend-model-");
        try
        {
            var encoderPath = Path.Combine(dir.FullName, "encoder.int8.onnx");
            var tokensPath = Path.Combine(dir.FullName, "tokens.txt");
            File.WriteAllBytes(encoderPath, "encoder-data"u8.ToArray());
            File.WriteAllText(tokensPath, "a\nb\n", Encoding.UTF8);

            var files = new[]
            {
                new ModelPackFile("encoder.int8.onnx", new FileInfo(encoderPath).Length, ModelPackVerifier.ComputeFileSha256(encoderPath), "encoder"),
                new ModelPackFile("tokens.txt", new FileInfo(tokensPath).Length, ModelPackVerifier.ComputeFileSha256(tokensPath), "tokens")
            };
            var manifest = new ModelPackManifest(
                SchemaVersion: 1,
                ModelId: "test-asr",
                Version: "1.0.0",
                DisplayName: "Test ASR",
                Runtime: "sherpa-onnx",
                License: "Apache-2.0",
                Languages: ["auto", "en", "hi", "hinglish"],
                Streaming: true,
                VadRequired: true,
                TotalBytes: files.Sum(f => f.SizeBytes),
                Sha256Tree: ModelPackVerifier.ComputeTreeDigest(files),
                Files: files);

            Assert.Empty(ModelPackVerifier.VerifyDirectory(manifest, dir.FullName));

            // Path traversal must be rejected.
            Assert.False(ModelPackVerifier.TryValidateRelativePath("../secret.bin", out _));
            Assert.False(ModelPackVerifier.TryValidateRelativePath("/abs/path.bin", out _));
            Assert.True(ModelPackVerifier.TryValidateRelativePath("sub/model.onnx", out var normalized));
            Assert.Equal("sub/model.onnx", normalized);

            // Tampering fails SHA-256 verification.
            File.WriteAllBytes(encoderPath, "tampered-dat"u8.ToArray());
            var errors = ModelPackVerifier.VerifyDirectory(manifest, dir.FullName);
            Assert.Contains(errors, err => err.Contains("SHA-256 mismatch", StringComparison.Ordinal));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Worker_protocol_round_trips_and_redacts_sensitive_fields()
    {
        var message = new SpeechWorkerMessage(
            SpeechWorkerCommands.ResponseSegment,
            RequestId: "req-1",
            SessionId: "sess-1",
            Text: "secret spoken phrase",
            PcmBase64: "AAAA",
            IsFinal: true,
            LatencyMs: 95,
            EngineId: "sherpa-onnx-cpu");

        Assert.DoesNotContain("secret spoken phrase", message.ToString());
        Assert.DoesNotContain("AAAA", message.ToString());

        using var buffer = new MemoryStream();
        await SpeechWorkerProtocol.WriteAsync(buffer, message);
        buffer.Position = 0;

        var decoded = await SpeechWorkerProtocol.ReadAsync(buffer);
        Assert.NotNull(decoded);
        Assert.Equal("secret spoken phrase", decoded.Text);
        Assert.Equal(true, decoded.IsFinal);
        Assert.Equal(95, decoded.LatencyMs);
        Assert.Null(await SpeechWorkerProtocol.ReadAsync(buffer)); // Clean EOF
    }

    [Fact]
    public async Task Worker_protocol_rejects_oversized_frame_header()
    {
        using var buffer = new MemoryStream();
        buffer.Write(BitConverter.GetBytes(SpeechWorkerProtocol.MaxFrameBytes + 1));
        buffer.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => SpeechWorkerProtocol.ReadAsync(buffer));
    }

    [Fact]
    public async Task Hybrid_router_falls_back_to_cloud_when_local_unavailable()
    {
        var local = new StubEngine("local", SpeechEngineKind.Local, SpeechEngineStatus.Unavailable, "model_not_installed");
        var cloud = new StubEngine("cloud", SpeechEngineKind.Cloud, SpeechEngineStatus.Ready, null);
        var router = new HybridSpeechRouter(local, cloud, SpeechRoutingMode.LocalPreferred);

        var health = await router.GetHealthAsync();
        Assert.Equal(SpeechEngineStatus.Degraded, health.Status);
        Assert.Equal("cloud", health.EngineId);
        Assert.Equal("primary_unavailable_using_fallback", health.ReasonCode);

        await using var session = await router.StartStreamingAsync(VoiceLanguage.Hinglish);
        var final = await session.CompleteAsync();
        Assert.Equal("cloud", final?.Provider);
        Assert.Equal(1, cloud.StartCount);
        Assert.Equal(0, local.StartCount);
    }

    [Fact]
    public async Task Hybrid_router_local_only_does_not_fall_back_to_cloud()
    {
        var local = new StubEngine("local", SpeechEngineKind.Local, SpeechEngineStatus.Unavailable, "model_not_installed");
        var cloud = new StubEngine("cloud", SpeechEngineKind.Cloud, SpeechEngineStatus.Ready, null);
        var router = new HybridSpeechRouter(local, cloud, SpeechRoutingMode.LocalOnly);

        var health = await router.GetHealthAsync();
        Assert.Equal(SpeechEngineStatus.Unavailable, health.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => router.StartStreamingAsync(VoiceLanguage.English));
        Assert.Equal(0, cloud.StartCount);
    }

    private sealed class StubEngine(string id, SpeechEngineKind kind, SpeechEngineStatus status, string? reason) : ISpeechEngine
    {
        public int StartCount { get; private set; }
        public string EngineId => id;
        public SpeechEngineCapabilities Capabilities => new(kind, true, true, false, kind == SpeechEngineKind.Local,
            [VoiceLanguage.Auto, VoiceLanguage.English, VoiceLanguage.Hindi, VoiceLanguage.Hinglish], null);

        public Task<SpeechEngineHealth> GetHealthAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new SpeechEngineHealth(status, id, ReasonCode: reason));

        public Task<IStreamingSpeechSession> StartStreamingAsync(VoiceLanguage language, CancellationToken cancellationToken = default)
        {
            StartCount++;
            return Task.FromResult<IStreamingSpeechSession>(new StubSession(id, language));
        }
    }

    private sealed class StubSession(string provider, VoiceLanguage language) : IStreamingSpeechSession
    {
        private readonly Channel<SpeechTranscriptSegment> _channel = Channel.CreateUnbounded<SpeechTranscriptSegment>();
        public ChannelReader<SpeechTranscriptSegment> Segments => _channel.Reader;
        public ValueTask WriteAudioAsync(ReadOnlyMemory<byte> pcm16Mono16k, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public Task<SpeechTranscriptSegment?> CompleteAsync(CancellationToken cancellationToken = default)
        {
            var seg = new SpeechTranscriptSegment("stub transcript", true, language, 5, provider);
            _channel.Writer.TryComplete();
            return Task.FromResult<SpeechTranscriptSegment?>(seg);
        }
        public Task CancelAsync()
        {
            _channel.Writer.TryComplete();
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
