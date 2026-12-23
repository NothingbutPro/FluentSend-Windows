using FluentSend.Core.Diagnostics;
using Xunit;

namespace FluentSend.Core.Tests;

public sealed class RedactedLogTests
{
    [Fact]
    public void Ring_buffer_bounds_capacity_and_sanitizes_tokens()
    {
        var log = new RedactedLog(capacity: 16);
        for (var i = 0; i < 20; i++)
            log.Record(DiagnosticLevel.Info, "app", $"step_{i}");

        var snapshot = log.Snapshot();
        Assert.Equal(16, snapshot.Count);
        Assert.Equal("step_4", snapshot[0].EventCode);
        Assert.Equal("step_19", snapshot[^1].EventCode);

        log.Record(DiagnosticLevel.Warning, "http / secret", "err?token=abc", httpStatus: 503, elapsedMilliseconds: 42);
        var last = log.Snapshot()[^1];
        Assert.Equal("httpsecret", last.Component);
        Assert.Equal("errtokenabc", last.EventCode);
        Assert.Equal(503, last.HttpStatus);
        Assert.Equal(42, last.ElapsedMilliseconds);
        Assert.Contains("[WARN] httpsecret.errtokenabc status=503 elapsed_ms=42", last.FormatLine());
    }

    [Fact]
    public void Sink_receives_entries_and_can_be_detached()
    {
        var received = new List<DiagnosticEntry>();
        var log = new RedactedLog(16, clock: null, sink: received.Add);
        log.Record(DiagnosticLevel.Error, "ui", "unhandled.InvalidOperationException");
        log.SetSink(null);
        log.Record(DiagnosticLevel.Info, "ui", "ignored");
        Assert.Single(received);
        Assert.Equal("unhandled.InvalidOperationException", received[0].EventCode);
    }
}
