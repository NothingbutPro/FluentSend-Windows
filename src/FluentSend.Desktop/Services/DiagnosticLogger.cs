using System.IO;
using System.Text;
using FluentSend.Core.Diagnostics;

namespace FluentSend.Desktop.Services;

/// <summary>
/// Writes redacted diagnostic entries to a bounded rotating file under LocalAppData.
/// Never records user text, transcripts, audio, or credentials.
/// </summary>
internal sealed class DiagnosticLogger : IDiagnosticLog, IDisposable
{
    private const long MaxFileBytes = 512 * 1024;
    private readonly RedactedLog _buffer = new(256);
    private readonly string _logPath;
    private readonly string _archivePath;
    private readonly Lock _fileGate = new();
    private bool _disposed;

    public DiagnosticLogger(string? directory = null)
    {
        directory ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FluentSend", "Logs");
        _logPath = Path.Combine(directory, "fluentsend.log");
        _archivePath = Path.Combine(directory, "fluentsend.1.log");
        _buffer.SetSink(WriteLine);
    }

    public void Record(DiagnosticLevel level, string component, string eventCode,
        int? httpStatus = null, long? elapsedMilliseconds = null)
        => _buffer.Record(level, component, eventCode, httpStatus, elapsedMilliseconds);

    public IReadOnlyList<DiagnosticEntry> Snapshot() => _buffer.Snapshot();

    private void WriteLine(DiagnosticEntry entry)
    {
        if (_disposed) return;
        lock (_fileGate)
        {
            if (_disposed) return;
            try
            {
                var directory = Path.GetDirectoryName(_logPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                if (File.Exists(_logPath) && new FileInfo(_logPath).Length >= MaxFileBytes)
                    File.Move(_logPath, _archivePath, overwrite: true);
                File.AppendAllText(_logPath, entry.FormatLine() + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Logging must never interrupt user workflows.
            }
        }
    }

    public void Dispose()
    {
        lock (_fileGate)
        {
            _disposed = true;
            _buffer.SetSink(null);
        }
    }
}
