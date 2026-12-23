namespace FluentSend.Core.Diagnostics;

public enum DiagnosticLevel { Info, Warning, Error }

/// <summary>
/// Privacy-safe structured event. Never include drafts, transcripts, audio bytes,
/// pairing secrets, access/refresh tokens, or raw exception messages.
/// </summary>
public readonly record struct DiagnosticEntry(
    DateTimeOffset Timestamp,
    DiagnosticLevel Level,
    string Component,
    string EventCode,
    int? HttpStatus = null,
    long? ElapsedMilliseconds = null)
{
    public string FormatLine()
    {
        var level = Level switch
        {
            DiagnosticLevel.Warning => "WARN",
            DiagnosticLevel.Error => "ERROR",
            _ => "INFO"
        };
        var http = HttpStatus is int code ? $" status={code}" : "";
        var elapsed = ElapsedMilliseconds is long ms ? $" elapsed_ms={ms}" : "";
        return $"{Timestamp:O} [{level}] {Component}.{EventCode}{http}{elapsed}";
    }
}

public interface IDiagnosticLog
{
    void Record(DiagnosticLevel level, string component, string eventCode,
        int? httpStatus = null, long? elapsedMilliseconds = null);
    IReadOnlyList<DiagnosticEntry> Snapshot();
}

/// <summary>
/// Thread-safe bounded ring buffer for redacted diagnostic events.
/// </summary>
public sealed class RedactedLog(int capacity = 256, TimeProvider? clock = null) : IDiagnosticLog
{
    private readonly int _capacity = Math.Max(16, capacity);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly Queue<DiagnosticEntry> _entries = new();
    private Action<DiagnosticEntry>? _sink;

    public RedactedLog(int capacity, TimeProvider? clock, Action<DiagnosticEntry>? sink)
        : this(capacity, clock)
    {
        _sink = sink;
    }

    public void SetSink(Action<DiagnosticEntry>? sink)
    {
        lock (_gate) _sink = sink;
    }

    public void Record(DiagnosticLevel level, string component, string eventCode,
        int? httpStatus = null, long? elapsedMilliseconds = null)
    {
        var safeComponent = SanitizeToken(component, "app");
        var safeCode = SanitizeToken(eventCode, "event");
        var entry = new DiagnosticEntry(_clock.GetUtcNow(), level, safeComponent, safeCode, httpStatus, elapsedMilliseconds);
        Action<DiagnosticEntry>? sink;
        lock (_gate)
        {
            if (_entries.Count >= _capacity) _entries.Dequeue();
            _entries.Enqueue(entry);
            sink = _sink;
        }
        sink?.Invoke(entry);
    }

    public IReadOnlyList<DiagnosticEntry> Snapshot()
    {
        lock (_gate) return _entries.ToArray();
    }

    private static string SanitizeToken(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        Span<char> buffer = stackalloc char[Math.Min(value.Length, 64)];
        var written = 0;
        foreach (var ch in value)
        {
            if (written == buffer.Length) break;
            if (char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.')
                buffer[written++] = ch;
        }
        return written == 0 ? fallback : new string(buffer[..written]);
    }
}
