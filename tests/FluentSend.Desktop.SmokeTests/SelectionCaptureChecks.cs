using FluentSend.Desktop.Services;

namespace FluentSend.Desktop.SmokeTests;

internal static class SelectionCaptureChecks
{
    public static async Task RunAsync()
    {
        const string selectedText = "selection fixture";
        var captured = new SelectionCaptureResult(SelectionCaptureStatus.Captured, selectedText);
        if (captured.ToString().Contains(selectedText, StringComparison.Ordinal))
            throw new InvalidOperationException("Formatting a capture result disclosed the selected text.");

        var absent = await new WindowsSelectionCapture().CaptureAsync(0);
        if (absent.Status != SelectionCaptureStatus.Unavailable || absent.Text is not null)
            throw new InvalidOperationException("A missing foreground window must not produce a capture.");

        if (WindowsSelectionCapture.CanAttemptReplacement(captured, DateTimeOffset.UtcNow))
            throw new InvalidOperationException("Validation must reject target with 0 window handle.");

        var deadHwndCapture = new SelectionCaptureResult(SelectionCaptureStatus.Captured, "test", (nint)999999, 1234, "nonexistent.exe", "control", DateTimeOffset.UtcNow, null);
        if (WindowsSelectionCapture.CanAttemptReplacement(deadHwndCapture, DateTimeOffset.UtcNow))
            throw new InvalidOperationException("Validation must reject targets without a captured text range.");

        CheckSelectionIdentity();
        await CheckClipboardRestorationAsync();
        CheckProtectedFields();
        CheckEdgeCases();

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var capture = new WindowsSelectionCapture((_, _) =>
        {
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            release.Task.Wait(TimeSpan.FromSeconds(5));
            return captured;
        });

        try
        {
            var pending = capture.CaptureAsync(1);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var timedOut = await pending.WaitAsync(TimeSpan.FromSeconds(3));
            var second = await capture.CaptureAsync(1);
            if (timedOut.Status != SelectionCaptureStatus.Unavailable || timedOut.Text is not null ||
                second.Status != SelectionCaptureStatus.Unavailable || second.Text is not null || Volatile.Read(ref calls) != 1)
                throw new InvalidOperationException("A timed-out provider must retain its worker slot until it returns.");
        }
        finally
        {
            release.SetResult();
        }
    }

    private static void CheckSelectionIdentity()
    {
        var original = new SelectionCaptureResult(SelectionCaptureStatus.Captured, "same words", 12, 34, "fixture", "1,2");
        if (!WindowsSelectionCapture.HasSameSelection(original, original) ||
            WindowsSelectionCapture.HasSameSelection(original, original with { TargetControlIdentity = "1,3" }) ||
            WindowsSelectionCapture.HasSameSelection(original, original with { TargetProcessId = 35 }) ||
            WindowsSelectionCapture.HasSameSelection(original, original with { TargetWindow = 13 }) ||
            WindowsSelectionCapture.HasSameSelection(original, original with { Text = "different words" }) ||
            WindowsSelectionCapture.HasSameSelection(original, original with { Status = SelectionCaptureStatus.Unsupported }))
            throw new InvalidOperationException("Replacement requires the original window, process, control and text.");
    }

    private static async Task CheckClipboardRestorationAsync()
    {
        var original = ClipboardPaste.Capture()
            ?? throw new InvalidOperationException("Cannot safely seed the test with the current clipboard formats.");
        try
        {
            var fixture = new System.Windows.DataObject();
            fixture.SetData(System.Windows.DataFormats.Html, "<b>Rich fixture</b>");
            fixture.SetData(System.Windows.DataFormats.UnicodeText, "Plain fixture");
            fixture.SetImage(System.Windows.Media.Imaging.BitmapSource.Create(1, 1, 96, 96,
                System.Windows.Media.PixelFormats.Bgra32, null, new byte[] { 10, 20, 30, 255 }, 4));
            System.Windows.Clipboard.SetDataObject(fixture, true);
            CheckFixture("seeding");
            if (ClipboardPaste.Capture() is null)
                throw new InvalidOperationException("Unable to snapshot fixture formats: " +
                    string.Join(", ", System.Windows.Clipboard.GetDataObject()!.GetFormats(false)));

            var editor = new System.Windows.Controls.TextBox { Text = "before selected after" };
            editor.Select(7, 8);
            var result = await ClipboardPaste.RunAsync("replacement", _ =>
            {
                editor.Paste();
                return Task.FromResult(true);
            }, CancellationToken.None);
            if (!result.Sent || !result.ClipboardRestored || editor.Text != "before replacement after")
                throw new InvalidOperationException($"Actual paste failed. Sent={result.Sent}, restored={result.ClipboardRestored}, editor matched={editor.Text == "before replacement after"}.");
            CheckFixture("successful paste");

            var failure = await ClipboardPaste.RunAsync("replacement",
                _ => throw new InvalidOperationException("Simulated paste failure."), CancellationToken.None);
            if (failure.Sent || !failure.ClipboardRestored)
                throw new InvalidOperationException("Rejected paste must restore the clipboard.");
            CheckFixture("failed paste");

            var concurrent = await ClipboardPaste.RunAsync("replacement", _ =>
            {
                System.Windows.Clipboard.SetText("new clipboard owner fixture");
                return Task.FromResult(false);
            }, CancellationToken.None);
            if (concurrent.ClipboardRestored || System.Windows.Clipboard.GetText() != "new clipboard owner fixture")
                throw new InvalidOperationException("Clipboard cleanup must preserve a newer clipboard owner.");
        }
        finally
        {
            original.Restore();
        }

        static void CheckFixture(string stage)
        {
            var restored = System.Windows.Clipboard.GetDataObject();
            var html = (string?)restored?.GetData(System.Windows.DataFormats.Html) == "<b>Rich fixture</b>";
            var text = (string?)restored?.GetData(System.Windows.DataFormats.UnicodeText) == "Plain fixture";
            var bitmap = System.Windows.Clipboard.ContainsImage();
            if (!html || !text || !bitmap)
                throw new InvalidOperationException($"Clipboard fixture mismatch after {stage}. HTML={html}, Unicode={text}, bitmap={bitmap}.");
        }
    }

    private static void CheckProtectedFields()
    {
        var protectedCapture = new SelectionCaptureResult(SelectionCaptureStatus.Protected, null);
        if (protectedCapture.Text != null)
            throw new InvalidOperationException("Protected field capture must never expose text.");

        if (WindowsSelectionCapture.CanAttemptReplacement(protectedCapture, DateTimeOffset.UtcNow))
            throw new InvalidOperationException("Protected fields must never be validated for replacement.");
    }

    private static void CheckEdgeCases()
    {
        // 1. Empty selection
        var emptyCapture = new SelectionCaptureResult(SelectionCaptureStatus.NoSelection, null);
        if (WindowsSelectionCapture.CanAttemptReplacement(emptyCapture, DateTimeOffset.UtcNow))
            throw new InvalidOperationException("Empty selection must not allow replacement.");

    }
}
