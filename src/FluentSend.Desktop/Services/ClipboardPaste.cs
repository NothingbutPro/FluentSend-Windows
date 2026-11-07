using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;

namespace FluentSend.Desktop.Services;

internal readonly record struct PasteResult(bool Sent, bool ClipboardRestored);

internal static class ClipboardPaste
{
    internal const string ExcludeFromHistory = "ExcludeClipboardContentFromMonitorProcessing";
    private static readonly string[] TextFormats =
        [DataFormats.Text, DataFormats.UnicodeText, DataFormats.OemText, DataFormats.Html, DataFormats.Rtf, DataFormats.CommaSeparatedValue];

    internal sealed class Snapshot(DataObject? data, uint sequence)
    {
        internal uint Sequence { get; } = sequence;

        internal void Restore()
        {
            if (data is null) Clipboard.Clear();
            else Clipboard.SetDataObject(data, true);
        }
    }

    internal static Snapshot? Capture()
    {
        var sequence = SequenceNumber();
        if (sequence == 0) return null;
        var source = Clipboard.GetDataObject();
        if (source is null) return new(null, sequence);
        var formats = source.GetFormats(false);
        if (formats.Length == 0) return new(null, sequence);

        // The source can be a delayed OLE provider. Materialize the formats we can preserve
        // while its clipboard is still current. Unknown formats require the manual Copy flow.
        var copy = new DataObject();
        foreach (var format in formats)
        {
            // WPF advertises these aliases alongside their native formats.
            if ((format == DataFormats.StringFormat && formats.Contains(DataFormats.UnicodeText)) ||
                (format == "System.Drawing.Bitmap" && formats.Contains(DataFormats.Bitmap)))
                continue;

            if (TextFormats.Contains(format, StringComparer.OrdinalIgnoreCase) &&
                source.GetData(format, false) is string text)
            {
                copy.SetData(format, text, false);
            }
            else if (format == DataFormats.Bitmap || format == DataFormats.Dib)
            {
                var image = Clipboard.GetImage();
                if (image is null) return null;
                var pixels = new WriteableBitmap(image);
                pixels.Freeze();
                copy.SetImage(pixels);
            }
            else if (format == DataFormats.FileDrop && source.GetData(format, false) is string[] files)
            {
                copy.SetData(format, files.ToArray(), false);
            }
            else if (format == DataFormats.Locale && source.GetData(format, false) is MemoryStream { Length: 4 } locale)
            {
                // Windows text editors can attach the native four-byte LCID to copied text.
                copy.SetData(format, new MemoryStream(locale.ToArray(), writable: false), false);
            }
            else if (format == "PNG" && source.GetData(format, false) is MemoryStream png)
            {
                copy.SetData(format, new MemoryStream(png.ToArray(), writable: false), false);
            }
            else
            {
                return null;
            }
        }
        return SequenceNumber() == sequence ? new(copy, sequence) : null;
    }

    // Called on the UI dispatcher. The paste delegate must verify ownership before sending input.
    internal static async Task<PasteResult> RunAsync(string text, Func<uint, Task<bool>> paste, CancellationToken stop)
    {
        Snapshot? original = null;
        DataObject? temporary = null;
        uint temporarySequence = 0;
        var sent = false;
        var restored = true;
        try
        {
            original = Capture();
            if (stop.IsCancellationRequested || original is null || SequenceNumber() != original.Sequence)
                return new(false, true);

            temporary = new DataObject(DataFormats.UnicodeText, text);
            // The temporary paste is not an explicit Copy and must stay out of Windows clipboard history and sync.
            temporary.SetData(ExcludeFromHistory, new MemoryStream([0], writable: false), autoConvert: false);
            Clipboard.SetDataObject(temporary, false);
            if (!Clipboard.IsCurrent(temporary)) return new(false, true);
            temporarySequence = SequenceNumber();

            sent = temporarySequence != 0 && await paste(temporarySequence);
            if (sent)
                // SendInput queues a paste. Give the target time to consume the clipboard, even when closing.
                await Task.Delay(200);
        }
        catch (Exception)
        {
            // Clipboard access and cross-process input can fail. Keep Copy available.
        }
        finally
        {
            if (temporary is not null)
            {
                restored = false;
                try
                {
                    // Another clipboard owner wins. Do not replace their clipboard during cleanup.
                    if (original is not null && Clipboard.IsCurrent(temporary))
                    {
                        original.Restore();
                        restored = true;
                    }
                }
                catch (Exception) { }
            }
        }

        return new(sent, restored);
    }

    [DllImport("user32.dll", EntryPoint = "GetClipboardSequenceNumber", ExactSpelling = true)]
    internal static extern uint SequenceNumber();
}
