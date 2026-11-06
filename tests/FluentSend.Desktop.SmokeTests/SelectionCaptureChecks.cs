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

        var zeroHwndValidation = WindowsSelectionCapture.ValidateForReplacement(captured);
        if (zeroHwndValidation.CanReplace)
            throw new InvalidOperationException("Validation must reject target with 0 window handle.");

        var deadHwndCapture = new SelectionCaptureResult(SelectionCaptureStatus.Captured, "test", (nint)999999, 1234, "nonexistent.exe", "control", DateTimeOffset.UtcNow, null);
        var deadValidation = WindowsSelectionCapture.ValidateForReplacement(deadHwndCapture);
        if (deadValidation.CanReplace)
            throw new InvalidOperationException("Validation must reject non-existent or dead window handle.");

        CheckClipboardRestoration();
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

    private static void CheckClipboardRestoration()
    {
        var originalData = new System.Windows.DataObject();
        originalData.SetData(System.Windows.DataFormats.Html, "<b>Rich HTML snippet</b>");
        originalData.SetData(System.Windows.DataFormats.Text, "Plain text fallback");
        System.Windows.Clipboard.SetDataObject(originalData, true);

        // Attempt replacement with invalid target (should reject and leave clipboard unchanged)
        var invalidTarget = new SelectionCaptureResult(SelectionCaptureStatus.Captured, "test draft", 0, 0, "app", "ctrl", DateTimeOffset.UtcNow, null);
        var success = WindowsSelectionCapture.ReplaceSelectionAsync(invalidTarget, "replacement").GetAwaiter().GetResult();
        if (success) throw new InvalidOperationException("ReplaceSelectionAsync must not succeed with invalid target.");

        var restoredData = System.Windows.Clipboard.GetDataObject();
        if (restoredData is null || !restoredData.GetDataPresent(System.Windows.DataFormats.Html) ||
            (string?)restoredData.GetData(System.Windows.DataFormats.Html) != "<b>Rich HTML snippet</b>")
        {
            throw new InvalidOperationException("Clipboard HTML data was lost or corrupted during safe replacement validation.");
        }
        if (!restoredData.GetDataPresent(System.Windows.DataFormats.Text) ||
            (string?)restoredData.GetData(System.Windows.DataFormats.Text) != "Plain text fallback")
        {
            throw new InvalidOperationException("Clipboard plain text was lost or corrupted during safe replacement validation.");
        }
    }

    private static void CheckProtectedFields()
    {
        var protectedCapture = new SelectionCaptureResult(SelectionCaptureStatus.Protected, null);
        if (protectedCapture.Text != null)
            throw new InvalidOperationException("Protected field capture must never expose text.");

        var validation = WindowsSelectionCapture.ValidateForReplacement(protectedCapture);
        if (validation.CanReplace)
            throw new InvalidOperationException("Protected fields must never be validated for replacement.");
    }

    private static void CheckEdgeCases()
    {
        // 1. Empty selection
        var emptyCapture = new SelectionCaptureResult(SelectionCaptureStatus.NoSelection, null);
        if (WindowsSelectionCapture.ValidateForReplacement(emptyCapture).CanReplace)
            throw new InvalidOperationException("Empty selection must not allow replacement.");

        // 2. Changed selection / text mismatch with closed or dead target
        var changedCapture = new SelectionCaptureResult(SelectionCaptureStatus.Captured, "original text", (nint)1, 9999, "test.exe", "ctrl1", DateTimeOffset.UtcNow, null);
        var deadResult = WindowsSelectionCapture.ValidateForReplacement(changedCapture);
        if (deadResult.CanReplace)
            throw new InvalidOperationException("Closed or dead target must not allow replacement.");
    }
}
