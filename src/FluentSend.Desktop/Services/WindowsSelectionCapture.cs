using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using FluentSend.Core.Rewrite;
using FluentSend.Core.Selection;

namespace FluentSend.Desktop.Services;

internal enum SelectionCaptureStatus { Captured, NoSelection, Unsupported, Protected, TooLong, Unavailable, Caret, CopyOnly }

internal sealed record SelectionCaptureResult(
    SelectionCaptureStatus Status,
    string? Text = null,
    nint TargetWindow = 0,
    int TargetProcessId = 0,
    string? TargetProcessName = null,
    string? TargetControlIdentity = null,
    DateTimeOffset CapturedAt = default,
    Rect? SelectionBounds = null,
    TextPatternRange? SelectionRange = null)
{
    public override string ToString() => $"{nameof(SelectionCaptureResult)} {{ Status = {Status} }}";
}

internal sealed class WindowsSelectionCapture
{
    private const uint RootAncestor = 2;
    private static readonly TimeSpan CaptureTimeout = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan TargetLifetime = TimeSpan.FromMinutes(2);
    private static readonly SelectionCaptureResult Unavailable = new(SelectionCaptureStatus.Unavailable);
    private readonly Func<nint, CancellationToken, SelectionCaptureResult> _capture;
    private int _captureInProgress;

    public WindowsSelectionCapture() : this((window, stop) => Capture(window, stop))
    {
    }

    internal WindowsSelectionCapture(Func<nint, CancellationToken, SelectionCaptureResult> capture)
    {
        _capture = capture;
    }

    public Task<SelectionCaptureResult> CaptureAsync(nint foregroundWindow, CancellationToken cancellationToken = default)
        => RunCaptureAsync(foregroundWindow, _capture, cancellationToken);

    internal Task<SelectionCaptureResult> CaptureCaretAsync(nint foregroundWindow, CancellationToken cancellationToken = default)
        => RunCaptureAsync(foregroundWindow, (window, stop) => Capture(window, stop, atCaret: true), cancellationToken);

    private async Task<SelectionCaptureResult> RunCaptureAsync(nint foregroundWindow,
        Func<nint, CancellationToken, SelectionCaptureResult> capture, CancellationToken cancellationToken)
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
                        result = capture(foregroundWindow, workerToken);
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

    private static SelectionCaptureResult Capture(nint foregroundWindow, CancellationToken stop,
        SelectionCaptureResult? original = null, bool atCaret = false)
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
        var controlIdentity = string.Join(",", runtimeId);
        if (original is not null && (original.TargetWindow != foregroundWindow ||
            original.TargetProcessId != focusedProcessId || original.TargetControlIdentity != controlIdentity))
            return Unavailable;

        var valueReadOnly = Property(element, ValuePattern.IsReadOnlyProperty);
        if (valueReadOnly is true)
            return new(SelectionCaptureStatus.Protected);

        if (atCaret)
            return CaptureCaret(element, foregroundWindow, focusedProcessId, runtimeId, controlIdentity,
                controlType == ControlType.Edit && valueReadOnly is false, original, stop);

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
        if (IsCollapsed(range))
            return new(SelectionCaptureStatus.NoSelection);

        var rangeReadOnly = range.GetAttributeValue(TextPattern.IsReadOnlyAttribute);
        if (IsTrueOrMixed(rangeReadOnly))
            return new(SelectionCaptureStatus.Protected);

        var target = new SelectionTarget(focusedProcessId, controlIdentity, FieldSafety.PlainText, rangeReadOnly is false);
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
        if (original is not null && (original.SelectionRange is not { } anchor || !range.Compare(anchor)))
            return Unavailable;

        var text = range.GetText(RewriteLimits.MaxInputLength + 1);
        if (!IsCurrentFocus(foregroundWindow, runtimeId, stop))
            return Unavailable;
        if (text.Length > RewriteLimits.MaxInputLength)
            return new(SelectionCaptureStatus.TooLong);
        if (original is not null)
            return new(SelectionCaptureStatus.Captured, text, foregroundWindow, focusedProcessId,
                original.TargetProcessName, controlIdentity, SelectionRange: range);

        Rect? bounds = null;
        try
        {
            var rects = range.GetBoundingRectangles();
            if (rects is { Length: > 0 })
                bounds = rects[0];
        }
        catch { }

        var processName = GetProcessName(focusedProcessId);
        TextPatternRange? selectionRange = null;
        try { selectionRange = range.Clone(); } catch { }
        if (!IsCurrentFocus(foregroundWindow, runtimeId, stop)) return Unavailable;
        return string.IsNullOrWhiteSpace(text)
            ? new(SelectionCaptureStatus.NoSelection)
            : new(SelectionCaptureStatus.Captured, text, foregroundWindow, focusedProcessId, processName,
                controlIdentity, DateTimeOffset.UtcNow, bounds, selectionRange);
    }

    private static SelectionCaptureResult CaptureCaret(AutomationElement element, nint window, int processId,
        int[] runtimeId, string controlIdentity, bool isWritableEdit, SelectionCaptureResult? original,
        CancellationToken stop)
    {
        if (!IsCurrentFocus(window, runtimeId, stop))
            return Unavailable;

        if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) || pattern is not TextPattern textPattern ||
            textPattern.SupportedTextSelection == SupportedTextSelection.None)
            return isWritableEdit ? CopyOnly() : new(SelectionCaptureStatus.Unsupported);

        var ranges = textPattern.GetSelection();
        if (ranges is not { Length: > 0 })
            return isWritableEdit ? CopyOnly() : new(SelectionCaptureStatus.Unsupported);

        foreach (var range in ranges)
        {
            if (stop.IsCancellationRequested)
                return Unavailable;

            var readOnly = range.GetAttributeValue(TextPattern.IsReadOnlyAttribute);
            var hidden = range.GetAttributeValue(TextPattern.IsHiddenAttribute);
            if (IsTrueOrMixed(readOnly) || IsTrueOrMixed(hidden))
                return new(SelectionCaptureStatus.Protected);
            if ((readOnly is not false && !isWritableEdit) || hidden is not false)
                return new(SelectionCaptureStatus.Unsupported);
        }

        if (ranges.Length != 1 || !IsCollapsed(ranges[0]))
            return CopyOnly();

        var selectionRange = original?.SelectionRange;
        if (original is null)
        {
            try { selectionRange = ranges[0].Clone(); }
            catch { return CopyOnly(); }
        }
        if (selectionRange is null)
            return Unavailable;

        var processName = original?.TargetProcessName ?? GetProcessName(processId);
        if (!HasCurrentTarget())
            return Unavailable;

        // Read a fresh selection after the safety and focus checks. The original anchor only matches one collapsed range.
        var current = textPattern.GetSelection();
        if (current is not { Length: 1 } || !IsCollapsed(current[0]) || !current[0].Compare(selectionRange))
            return Unavailable;
        if (!IsCurrentFocus(window, runtimeId, stop))
            return Unavailable;

        return new(SelectionCaptureStatus.Caret, TargetWindow: window, TargetProcessId: processId,
            TargetProcessName: processName, TargetControlIdentity: controlIdentity, CapturedAt: DateTimeOffset.UtcNow,
            SelectionRange: selectionRange);

        bool HasCurrentTarget()
        {
            var readOnly = Property(element, ValuePattern.IsReadOnlyProperty);
            return (isWritableEdit ? readOnly is false : readOnly is not true) &&
                Property(element, AutomationElement.IsPasswordProperty) is false &&
                Property(element, AutomationElement.IsEnabledProperty) is true && IsCurrentFocus(window, runtimeId, stop);
        }

        SelectionCaptureResult CopyOnly() => original is null && HasCurrentTarget()
            ? new(SelectionCaptureStatus.CopyOnly, TargetProcessName: GetProcessName(processId))
            : Unavailable;
    }

    private static bool IsCollapsed(TextPatternRange range)
        => range.CompareEndpoints(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End) == 0;

    private static string GetProcessName(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.ProcessName;
        }
        catch { return ""; }
    }

    internal static bool HasSameSelection(SelectionCaptureResult original, SelectionCaptureResult current)
        => original.Status == SelectionCaptureStatus.Captured && current.Status == SelectionCaptureStatus.Captured &&
            original.TargetWindow != 0 && original.TargetWindow == current.TargetWindow &&
            original.TargetProcessId > 0 && original.TargetProcessId == current.TargetProcessId &&
            !string.IsNullOrEmpty(original.TargetControlIdentity) &&
            original.TargetControlIdentity == current.TargetControlIdentity &&
            !string.IsNullOrEmpty(original.Text) && string.Equals(original.Text, current.Text, StringComparison.Ordinal);

    internal static bool CanAttemptReplacement(SelectionCaptureResult selection, DateTimeOffset now)
        => HasSameSelection(selection, selection) && selection.SelectionRange is not null &&
           now >= selection.CapturedAt && now - selection.CapturedAt <= TargetLifetime;

    internal static bool CanAttemptInsertion(SelectionCaptureResult caret, DateTimeOffset now)
        => caret.Status == SelectionCaptureStatus.Caret && caret.Text is null && caret.TargetWindow != 0 &&
            caret.TargetProcessId > 0 && !string.IsNullOrEmpty(caret.TargetControlIdentity) &&
            caret.SelectionRange is not null && now >= caret.CapturedAt && now - caret.CapturedAt <= TargetLifetime;

    public Task<PasteResult> ReplaceSelectionAsync(SelectionCaptureResult original, string newText,
        nint assistantWindow, CancellationToken stop)
        => PasteIntoTargetAsync(original, newText, assistantWindow, stop, atCaret: false);

    internal Task<PasteResult> InsertAtCaretAsync(SelectionCaptureResult original, string newText,
        nint assistantWindow, CancellationToken stop)
        => PasteIntoTargetAsync(original, newText, assistantWindow, stop, atCaret: true);

    private async Task<PasteResult> PasteIntoTargetAsync(SelectionCaptureResult original, string newText,
        nint assistantWindow, CancellationToken stop, bool atCaret)
    {
        if (stop.IsCancellationRequested || string.IsNullOrWhiteSpace(newText) || !CanAttemptPaste() ||
            assistantWindow == 0 || GetForegroundWindow() != assistantWindow ||
            GetWindowThreadProcessId(original.TargetWindow, out var processId) == 0 ||
            processId != (uint)original.TargetProcessId || !SetForegroundWindow(original.TargetWindow))
            return new(false, true);

        try
        {
            // Let the editor restore its focused control before querying its provider.
            await Task.Delay(40, stop);
            var verified = await RunCaptureAsync(original.TargetWindow, Recheck, stop);
            if (!IsVerified(verified)) return new(false, true);

            return await ClipboardPaste.RunAsync(newText, async sequence =>
            {
                var dispatchGate = new object();
                var mayDispatch = true;
                var sent = false;
                try
                {
                    await RunCaptureAsync(original.TargetWindow, (window, token) =>
                    {
                        var current = Recheck(window, token);
                        if (!IsVerified(current)) return current;
                        lock (dispatchGate)
                        {
                            if (mayDispatch && CanAttemptPaste() && !stop.IsCancellationRequested &&
                                ClipboardPaste.SequenceNumber() == sequence && !PasteKeysAreDown() &&
                                IsCurrentWindow(window, token))
                                sent = SendPasteInput();
                        }
                        return current;
                    }, stop);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                finally
                {
                    // A provider that returns after a timeout cannot enqueue a paste.
                    lock (dispatchGate) mayDispatch = false;
                }
                return sent;
            }, stop);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return new(false, true);
        }

        bool CanAttemptPaste() => atCaret ? CanAttemptInsertion(original, DateTimeOffset.UtcNow)
            : CanAttemptReplacement(original, DateTimeOffset.UtcNow);
        bool IsVerified(SelectionCaptureResult current) => atCaret ? current.Status == SelectionCaptureStatus.Caret
            : HasSameSelection(original, current);
        SelectionCaptureResult Recheck(nint window, CancellationToken token) => Capture(window, token, original, atCaret);
    }

    private static bool PasteKeysAreDown()
        => IsDown(0x10) || IsDown(0x11) || IsDown(0x12) || IsDown(0x5B) || IsDown(0x5C) || IsDown(0x56);

    private static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    private static bool SendPasteInput()
    {
        var inputs = new[]
        {
            KeyInput(0x11, 0), KeyInput(0x56, 0),
            KeyInput(0x56, 2), KeyInput(0x11, 2)
        };
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent is > 0 and < 4)
        {
            // Release any keys the system accepted before it rejected the rest of the batch.
            _ = SendInput(2, inputs[2..], Marshal.SizeOf<Input>());
        }
        return sent == inputs.Length;

        static Input KeyInput(ushort key, uint flags) => new()
        {
            Type = 1,
            U = new InputUnion { Ki = new KeybdInput { WVk = key, DwFlags = flags } }
        };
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
        [FieldOffset(0)]
        public MouseInput Mi; // The native union also includes the larger MOUSEINPUT on x64.
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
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
    private static extern short GetAsyncKeyState(int virtualKey);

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
