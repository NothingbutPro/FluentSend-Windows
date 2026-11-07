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
        await CheckCaretSafetyAsync();
        await CheckClipboardRestorationAsync();
        CheckProtectedFields();
        CheckEdgeCases();
        await CheckCaptureTimeoutAsync(captured);
    }

    private static async Task CheckCaptureTimeoutAsync(SelectionCaptureResult captured)
    {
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
            var caret = await capture.CaptureCaretAsync(1);
            if (timedOut.Status != SelectionCaptureStatus.Unavailable || timedOut.Text is not null ||
                second.Status != SelectionCaptureStatus.Unavailable || second.Text is not null ||
                caret.Status != SelectionCaptureStatus.Unavailable || caret.Text is not null || Volatile.Read(ref calls) != 1)
                throw new InvalidOperationException("A timed-out provider must retain its worker slot until it returns.");
        }
        finally
        {
            release.SetResult();
        }
    }

    private static async Task CheckCaretSafetyAsync()
    {
        var capture = new WindowsSelectionCapture();
        var absent = await capture.CaptureCaretAsync(0);
        if (absent.Status != SelectionCaptureStatus.Unavailable || absent.Text is not null)
            throw new InvalidOperationException("A missing foreground window must not produce a caret capture.");

        var now = DateTimeOffset.UtcNow;
        var unanchored = new SelectionCaptureResult(SelectionCaptureStatus.Caret, TargetWindow: 12,
            TargetProcessId: 34, TargetControlIdentity: "1,2", CapturedAt: now);
        if (WindowsSelectionCapture.CanAttemptInsertion(unanchored, now) ||
            WindowsSelectionCapture.CanAttemptInsertion(unanchored with { Status = SelectionCaptureStatus.CopyOnly }, now) ||
            WindowsSelectionCapture.CanAttemptInsertion(unanchored with { Status = SelectionCaptureStatus.Protected }, now))
            throw new InvalidOperationException("Caret insertion requires a verified range and must reject copy-only and protected targets.");

        var result = await capture.InsertAtCaretAsync(unanchored, "transcript fixture", 0, CancellationToken.None);
        if (result.Sent || !result.ClipboardRestored)
            throw new InvalidOperationException("An unanchored caret must reject insertion before accessing the clipboard.");

        // Target changed after recording blocks unsafe insertion
        var changedCapture = new WindowsSelectionCapture((_, _) =>
            unanchored with { TargetControlIdentity = "1,999" });
        var changedResult = await changedCapture.InsertAtCaretAsync(unanchored, "transcript fixture", 0, CancellationToken.None);
        if (changedResult.Sent || !changedResult.ClipboardRestored)
            throw new InvalidOperationException("A target control that changed after recording must abort insertion.");

        // Closing the target never redirects insertion into another application
        var closedCapture = new WindowsSelectionCapture((_, _) =>
            new(SelectionCaptureStatus.Unavailable));
        var closedResult = await closedCapture.InsertAtCaretAsync(unanchored, "transcript fixture", 0, CancellationToken.None);
        if (closedResult.Sent || !closedResult.ClipboardRestored)
            throw new InvalidOperationException("A target that closed after recording must abort insertion without dispatching input.");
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
        var rfhToken = new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF };
        var sourceUrl = System.Text.Encoding.UTF8.GetBytes("https://example.com/test-rfh");
        try
        {
            var fixture = new System.Windows.DataObject();
            fixture.SetData(System.Windows.DataFormats.Html, "<b>Rich fixture</b>");
            fixture.SetData(System.Windows.DataFormats.UnicodeText, "Plain fixture");
            fixture.SetData(System.Windows.DataFormats.Locale, new System.IO.MemoryStream([9, 4, 0, 0]), false);
            fixture.SetData("Chromium internal source RFH token", new System.IO.MemoryStream(rfhToken), false);
            fixture.SetData("Chromium internal source URL", new System.IO.MemoryStream(sourceUrl), false);
            fixture.SetImage(System.Windows.Media.Imaging.BitmapSource.Create(1, 1, 96, 96,
                System.Windows.Media.PixelFormats.Bgra32, null, new byte[] { 10, 20, 30, 255 }, 4));
            System.Windows.Clipboard.SetDataObject(fixture, true);
            CheckFixture("seeding");
            if (ClipboardPaste.Capture() is null)
            {
                var fixtureData = System.Windows.Clipboard.GetDataObject()!;
                throw new InvalidOperationException("Unable to snapshot fixture formats: " +
                    string.Join(", ", fixtureData.GetFormats(false).Select(format =>
                        $"{format} ({fixtureData.GetData(format, false)?.GetType().Name ?? "unavailable"})")));
            }

            var editor = new System.Windows.Controls.TextBox { Text = "before selected after" };
            editor.Select(7, 8);
            var historyExcluded = false;
            var result = await ClipboardPaste.RunAsync("replacement", _ =>
            {
                historyExcluded = System.Windows.Clipboard.GetDataObject()?.GetDataPresent(ClipboardPaste.ExcludeFromHistory, false) is true;
                editor.Paste();
                return Task.FromResult(true);
            }, CancellationToken.None);
            if (!result.Sent || !result.ClipboardRestored || editor.Text != "before replacement after")
                throw new InvalidOperationException($"Actual paste failed. Sent={result.Sent}, restored={result.ClipboardRestored}, editor matched={editor.Text == "before replacement after"}.");
            if (!historyExcluded)
                throw new InvalidOperationException("The temporary paste text must be excluded from Windows clipboard history.");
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

        void CheckFixture(string stage)
        {
            var restored = System.Windows.Clipboard.GetDataObject();
            var html = (string?)restored?.GetData(System.Windows.DataFormats.Html) == "<b>Rich fixture</b>";
            var text = (string?)restored?.GetData(System.Windows.DataFormats.UnicodeText) == "Plain fixture";
            var bitmap = System.Windows.Clipboard.ContainsImage();
            var locale = restored?.GetData(System.Windows.DataFormats.Locale, false) is System.IO.MemoryStream stream &&
                         stream.ToArray().SequenceEqual(new byte[] { 9, 4, 0, 0 });
            var rfh = restored?.GetData("Chromium internal source RFH token", false) is System.IO.MemoryStream rfhStream &&
                      rfhStream.ToArray().SequenceEqual(rfhToken);
            var url = restored?.GetData("Chromium internal source URL", false) is System.IO.MemoryStream urlStream &&
                      urlStream.ToArray().SequenceEqual(sourceUrl);
            if (!html || !text || !bitmap || !locale || !rfh || !url)
                throw new InvalidOperationException($"Clipboard fixture mismatch after {stage}. HTML={html}, Unicode={text}, bitmap={bitmap}, locale={locale}, rfh={rfh}, url={url}.");
        }
    }

    private static void CheckProtectedFields()
    {
        var protectedCapture = new SelectionCaptureResult(SelectionCaptureStatus.Protected, null);
        if (protectedCapture.Text != null)
            throw new InvalidOperationException("Protected field capture must never expose text.");

        if (WindowsSelectionCapture.CanAttemptReplacement(protectedCapture, DateTimeOffset.UtcNow))
            throw new InvalidOperationException("Protected fields must never be validated for replacement.");

        if (WindowsSelectionCapture.CanAttemptInsertion(protectedCapture, DateTimeOffset.UtcNow))
            throw new InvalidOperationException("Protected fields must never be validated for caret insertion.");
    }

    private static void CheckEdgeCases()
    {
        // 1. Empty selection
        var emptyCapture = new SelectionCaptureResult(SelectionCaptureStatus.NoSelection, null);
        if (WindowsSelectionCapture.CanAttemptReplacement(emptyCapture, DateTimeOffset.UtcNow))
            throw new InvalidOperationException("Empty selection must not allow replacement.");

        // 2. Existing non-empty selection forces Copy-only mode
        var copyOnlyCapture = new SelectionCaptureResult(SelectionCaptureStatus.CopyOnly, "existing selected text");
        if (WindowsSelectionCapture.CanAttemptInsertion(copyOnlyCapture, DateTimeOffset.UtcNow))
            throw new InvalidOperationException("Existing selection must force Copy-only and forbid caret insertion.");
    }
}
