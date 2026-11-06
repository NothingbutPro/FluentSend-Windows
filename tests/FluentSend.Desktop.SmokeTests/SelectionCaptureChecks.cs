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
}
