using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using FluentSend.Core.Rewrite;
using FluentSend.Core.Selection;

namespace FluentSend.Desktop.Services;

internal enum SelectionCaptureStatus { Captured, NoSelection, Unsupported, Protected, TooLong, Unavailable }

internal sealed record SelectionCaptureResult(
    SelectionCaptureStatus Status,
    string? Text = null,
    nint TargetWindow = 0,
    int TargetProcessId = 0,
    string? TargetProcessName = null,
    string? TargetControlIdentity = null,
    DateTimeOffset CapturedAt = default,
    Rect? SelectionBounds = null)
{
    public override string ToString() => $"{nameof(SelectionCaptureResult)} {{ Status = {Status} }}";
}

internal sealed record ReplacementValidation(bool CanReplace, string Message, string? TargetName = null);

internal sealed class WindowsSelectionCapture
{
    private const uint RootAncestor = 2;
    private static readonly TimeSpan CaptureTimeout = TimeSpan.FromMilliseconds(900);
    private static readonly SelectionCaptureResult Unavailable = new(SelectionCaptureStatus.Unavailable);
    private readonly Func<nint, CancellationToken, SelectionCaptureResult> _capture;
    private int _captureInProgress;

    public WindowsSelectionCapture() : this(Capture)
    {
    }

    internal WindowsSelectionCapture(Func<nint, CancellationToken, SelectionCaptureResult> capture)
    {
        _capture = capture;
    }

    public async Task<SelectionCaptureResult> CaptureAsync(nint foregroundWindow, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (foregroundWindow == 0 || Interlocked.CompareExchange(ref _captureInProgress, 1, 0) != 0)
            return Unavailable;

        using var stop = new CancellationTokenSource();
        var workerToken = stop.Token;
        var completion = new TaskCompletionSource<SelectionCaptureResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var worker = new Thread(() =>
            {
                var result = Unavailable;
                try
                {
                    if (!workerToken.IsCancellationRequested)
                        result = _capture(foregroundWindow, workerToken);
                }
                catch (Exception)
                {
                    // Cross-process providers can throw on disconnect, denied access or invalid data.
                }
                finally
                {
                    Interlocked.Exchange(ref _captureInProgress, 0);
                    completion.SetResult(workerToken.IsCancellationRequested ? Unavailable : result);
                }
            }) { IsBackground = true, Name = "FluentSend selection capture" };
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
        }
        catch (Exception)
        {
            Interlocked.Exchange(ref _captureInProgress, 0);
            return Unavailable;
        }

        try
        {
            return await completion.Task.WaitAsync(CaptureTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return Unavailable;
        }
        finally
        {
            // A timed-out provider can still be in a native call. It owns the slot until it returns.
            stop.Cancel();
        }
    }

    private static SelectionCaptureResult Capture(nint foregroundWindow, CancellationToken stop)
    {
        if (!IsCurrentWindow(foregroundWindow, stop) || GetWindowThreadProcessId(foregroundWindow, out var processId) == 0 ||
            processId == 0 || processId == Environment.ProcessId)
            return Unavailable;

        var element = AutomationElement.FocusedElement;
        if (element is null || Property(element, AutomationElement.ProcessIdProperty) is not int focusedProcessId ||
            focusedProcessId != processId || Property(element, AutomationElement.HasKeyboardFocusProperty) is not true)
            return Unavailable;

        var password = Property(element, AutomationElement.IsPasswordProperty);
        if (password is true)
            return new(SelectionCaptureStatus.Protected);
        if (password is not false || Property(element, AutomationElement.IsEnabledProperty) is not true)
            return new(SelectionCaptureStatus.Unsupported);

        var controlType = Property(element, AutomationElement.ControlTypeProperty) as ControlType;
        if (controlType != ControlType.Edit && controlType != ControlType.Document)
            return new(SelectionCaptureStatus.Unsupported);

        var ancestryStatus = CheckAncestry(element, foregroundWindow, stop, out var host);
        if (ancestryStatus is { } failure)
            return new(failure);
        if (controlType == ControlType.Document && !IsKnownDocumentHost(host, focusedProcessId))
            return new(SelectionCaptureStatus.Unsupported);

        var runtimeId = element.GetRuntimeId();
        if (runtimeId.Length == 0 || !IsCurrentWindow(foregroundWindow, stop))
            return Unavailable;

        var valueReadOnly = Property(element, ValuePattern.IsReadOnlyProperty);
        if (valueReadOnly is true)
            return new(SelectionCaptureStatus.Protected);

        if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) || pattern is not TextPattern textPattern ||
            textPattern.SupportedTextSelection == SupportedTextSelection.None)
            return new(SelectionCaptureStatus.Unsupported);

        if (!IsCurrentFocus(foregroundWindow, runtimeId, stop))
            return Unavailable;

        var ranges = textPattern.GetSelection();
        if (ranges is null || ranges.Length == 0)
            return new(SelectionCaptureStatus.NoSelection);
        if (ranges.Length != 1)
            return new(SelectionCaptureStatus.Unsupported);

        var range = ranges[0];
        if (range.CompareEndpoints(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End) == 0)
            return new(SelectionCaptureStatus.NoSelection);

        var rangeReadOnly = range.GetAttributeValue(TextPattern.IsReadOnlyAttribute);
        if (IsTrueOrMixed(rangeReadOnly))
            return new(SelectionCaptureStatus.Protected);

        var target = new SelectionTarget(focusedProcessId, string.Join(",", runtimeId), FieldSafety.PlainText, rangeReadOnly is false);
        if (!SelectionSafetyPolicy.MayCapture(target, explicitlyInvoked: true))
            return new(SelectionCaptureStatus.Unsupported);

        if (!IsCurrentWindow(foregroundWindow, stop))
            return Unavailable;
        var hidden = range.GetAttributeValue(TextPattern.IsHiddenAttribute);
        if (IsTrueOrMixed(hidden))
            return new(SelectionCaptureStatus.Protected);
        if (hidden is not false)
            return new(SelectionCaptureStatus.Unsupported);

        if (!IsCurrentFocus(foregroundWindow, runtimeId, stop) || Property(element, AutomationElement.IsPasswordProperty) is not false ||
            !IsCurrentWindow(foregroundWindow, stop))
            return Unavailable;

        var text = range.GetText(RewriteLimits.MaxInputLength + 1);
        if (!IsCurrentFocus(foregroundWindow, runtimeId, stop))
            return Unavailable;
        if (text.Length > RewriteLimits.MaxInputLength)
            return new(SelectionCaptureStatus.TooLong);

        Rect? bounds = null;
        try
        {
            var rects = range.GetBoundingRectangles();
            if (rects is { Length: > 0 })
                bounds = rects[0];
        }
        catch { }

        string processName = "";
        try { processName = Process.GetProcessById(focusedProcessId).ProcessName; } catch { }

        return string.IsNullOrWhiteSpace(text)
            ? new(SelectionCaptureStatus.NoSelection, null, foregroundWindow, focusedProcessId, processName, string.Join(",", runtimeId), DateTimeOffset.UtcNow, bounds)
            : new(SelectionCaptureStatus.Captured, text, foregroundWindow, focusedProcessId, processName, string.Join(",", runtimeId), DateTimeOffset.UtcNow, bounds);
    }

    public static ReplacementValidation ValidateForReplacement(SelectionCaptureResult original)
    {
        if (original.Status != SelectionCaptureStatus.Captured || string.IsNullOrEmpty(original.Text))
            return new(false, "No active selection to replace. Use Copy instead.");

        if (original.TargetWindow == 0 || !IsWindow(original.TargetWindow))
            return new(false, "Original target window was closed. Use Copy instead.");

        if (GetWindowThreadProcessId(original.TargetWindow, out var processId) == 0 || processId != (uint)original.TargetProcessId)
            return new(false, "Target window changed processes. Use Copy instead.");

        // Activate target window
        SetForegroundWindow(original.TargetWindow);
        Thread.Sleep(50);

        var foreground = GetForegroundWindow();
        if (foreground != original.TargetWindow && GetAncestor(foreground, RootAncestor) != original.TargetWindow)
            return new(false, "Could not bring target window to foreground. Use Copy instead.");

        try
        {
            var element = AutomationElement.FocusedElement;
            if (element is null)
                return new(false, "Could not verify target editor focus. Use Copy instead.");

            if (Property(element, AutomationElement.IsPasswordProperty) is true)
                return new(false, "Target field is password-protected. Replacement aborted.");

            if (Property(element, ValuePattern.IsReadOnlyProperty) is true)
                return new(false, "Target field is read-only. Replacement aborted.");

            if (element.TryGetCurrentPattern(TextPattern.Pattern, out var patternObj) && patternObj is TextPattern textPattern)
            {
                var ranges = textPattern.GetSelection();
                if (ranges == null || ranges.Length == 0)
                    return new(false, "Selection was lost in the target editor. Use Copy instead.");

                var currentText = ranges[0].GetText(RewriteLimits.MaxInputLength + 1);
                if (!string.Equals(currentText, original.Text, StringComparison.Ordinal))
                    return new(false, "Selection changed in target editor. Replacement aborted; use Copy instead.");
            }
        }
        catch
        {
            return new(false, "Could not verify target selection. Use Copy instead.");
        }

        return new(true, $"Ready to replace in {original.TargetProcessName ?? "target app"}.", original.TargetProcessName);
    }

    public static async Task<bool> ReplaceSelectionAsync(SelectionCaptureResult original, string newText)
    {
        var validation = ValidateForReplacement(original);
        if (!validation.CanReplace) return false;

        System.Windows.IDataObject? backupClipboard = null;
        try
        {
            backupClipboard = System.Windows.Clipboard.GetDataObject();
        }
        catch { }

        try
        {
            System.Windows.Clipboard.SetText(newText);
            await Task.Delay(40);
            SendPasteInput();
            await Task.Delay(120);

            if (backupClipboard is not null)
            {
                try { System.Windows.Clipboard.SetDataObject(backupClipboard, true); } catch { }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void SendPasteInput()
    {
        var inputs = new Input[4];

        // Ctrl down
        inputs[0].Type = 1; // INPUT_KEYBOARD
        inputs[0].U.Ki.WVk = 0x11; // VK_CONTROL

        // V down
        inputs[1].Type = 1;
        inputs[1].U.Ki.WVk = 0x56; // VK_V

        // V up
        inputs[2].Type = 1;
        inputs[2].U.Ki.WVk = 0x56;
        inputs[2].U.Ki.DwFlags = 0x0002; // KEYEVENTF_KEYUP

        // Ctrl up
        inputs[3].Type = 1;
        inputs[3].U.Ki.WVk = 0x11;
        inputs[3].U.Ki.DwFlags = 0x0002; // KEYEVENTF_KEYUP

        SendInput(4, inputs, Marshal.SizeOf<Input>());
    }

    private static bool IsCurrentWindow(nint foregroundWindow, CancellationToken stop)
        => !stop.IsCancellationRequested && GetForegroundWindow() == foregroundWindow;

    private static bool IsCurrentFocus(nint foregroundWindow, int[] runtimeId, CancellationToken stop)
        => IsCurrentWindow(foregroundWindow, stop) && AutomationElement.FocusedElement is { } current &&
            current.GetRuntimeId().AsSpan().SequenceEqual(runtimeId) && IsCurrentWindow(foregroundWindow, stop);

    private static object Property(AutomationElement element, AutomationProperty property)
        => element.GetCurrentPropertyValue(property, ignoreDefaultValue: true);

    private static bool IsTrueOrMixed(object value)
        => value is true || ReferenceEquals(value, TextPattern.MixedAttributeValue);

    private static SelectionCaptureStatus? CheckAncestry(AutomationElement element, nint foregroundWindow,
        CancellationToken stop, out nint host)
    {
        host = 0;
        var desktop = GetDesktopWindow();
        AutomationElement? current = element;
        for (var depth = 0; depth < 32 && current is not null; depth++)
        {
            if (!IsCurrentWindow(foregroundWindow, stop))
                return SelectionCaptureStatus.Unavailable;

            if (Property(current, AutomationElement.NativeWindowHandleProperty) is int handle && handle != 0)
            {
                if (handle == desktop)
                    return host == 0 ? SelectionCaptureStatus.Unavailable : null;
                if (GetAncestor(handle, RootAncestor) != foregroundWindow)
                    return SelectionCaptureStatus.Unavailable;
                if (host == 0)
                    host = handle;
            }

            if (Property(current, AutomationElement.IsPasswordProperty) is true)
                return SelectionCaptureStatus.Protected;
            current = TreeWalker.RawViewWalker.GetParent(current);
        }

        return current is null && host != 0 ? null : SelectionCaptureStatus.Unavailable;
    }

    private static bool IsKnownDocumentHost(nint host, int processId)
    {
        if (GetWindowThreadProcessId(host, out var hostProcessId) == 0 || hostProcessId != processId)
            return false;

        var className = new StringBuilder(128);
        if (GetClassName(host, className, className.Capacity) == 0)
            return false;

        using var process = Process.GetProcessById(processId);
        var hostClass = className.ToString();
        return (process.ProcessName.Equals("Notepad", StringComparison.OrdinalIgnoreCase) &&
                (hostClass.Equals("RichEditD2DPT", StringComparison.OrdinalIgnoreCase) ||
                 hostClass.Equals("RichEdit50W", StringComparison.OrdinalIgnoreCase))) ||
               (process.ProcessName.Equals("WINWORD", StringComparison.OrdinalIgnoreCase) &&
                hostClass.Equals("_WwG", StringComparison.Ordinal)) ||
               ((process.ProcessName.Equals("chrome", StringComparison.OrdinalIgnoreCase) ||
                 process.ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase)) &&
                hostClass.Equals("Chrome_RenderWidgetHostHWND", StringComparison.OrdinalIgnoreCase));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public KeybdInput Ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeybdInput
    {
        public ushort WVk;
        public ushort WScan;
        public uint DwFlags;
        public uint Time;
        public nint DwExtraInfo;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetDesktopWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassName(nint window, StringBuilder className, int capacity);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, Input[] pInputs, int cbSize);
}
