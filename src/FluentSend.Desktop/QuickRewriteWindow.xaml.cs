using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using FluentSend.Core.Presentation;
using FluentSend.Desktop.Services;

namespace FluentSend.Desktop;

public partial class QuickRewriteWindow : Window
{
    private const string ClipboardHint = "Copy updates the Windows clipboard. Paste to replace verifies the original selection first.";
    private readonly Action _openFullApp;
    private readonly SelectionCaptureResult _selection;
    private readonly WindowsSelectionCapture _replacement = new();
    private readonly HashSet<Task> _rewrites = [];
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _waitingToClose;
    private bool _canClose;
    private CancellationTokenSource? _replacementCancellation;
    private Task<PasteResult>? _pendingReplacement;

    internal QuickRewriteWindow(RewriteViewModel model, SelectionCaptureResult selection, Action openFullApp)
    {
        Model = model;
        _selection = selection;
        _openFullApp = openFullApp;
        InitializeComponent();
        DataContext = model;
        ClipboardMessage.Text = ClipboardHint;
        Model.PropertyChanged += Model_PropertyChanged;

        SelectionMessage.Text = selection.Status switch
        {
            SelectionCaptureStatus.Captured => !string.IsNullOrEmpty(selection.TargetProcessName)
                ? $"Loaded selection from {selection.TargetProcessName}. Review before choosing Rewrite."
                : "Selection loaded. Review it before choosing Rewrite.",
            SelectionCaptureStatus.NoSelection => "No text was selected. Select a passage and reopen, or paste a draft here.",
            SelectionCaptureStatus.Protected => "This field is protected or read-only. Enter a draft from an editable field.",
            SelectionCaptureStatus.TooLong => "The selection is too long. Select a shorter passage or paste a draft here.",
            SelectionCaptureStatus.Unavailable => "Could not read the selection. You can copy text in the editor and paste it here.",
            _ => "Selection capture is unavailable here. Copy text in the editor and paste it into Draft."
        };

        if (selection.Status == SelectionCaptureStatus.Captured)
            model.InputText = selection.Text ?? "";

        Closed += (_, _) =>
        {
            Model.PropertyChanged -= Model_PropertyChanged;
            _closed.TrySetResult();
        };
    }

    internal RewriteViewModel Model { get; }

    internal Task CloseForShutdownAsync()
    {
        if (!_closed.Task.IsCompleted) Close();
        return _closed.Task;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        PositionNearTarget(_selection.SelectionBounds, _selection.TargetWindow);
        Draft.Focus();
    }

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
    private void FullApp_Click(object sender, RoutedEventArgs e) => _openFullApp();
    private void Cancel_Click(object sender, RoutedEventArgs e) => Model.Cancel();
    private void ClearDraft_Click(object sender, RoutedEventArgs e) { Model.Clear(); Draft.Focus(); }

    private async void Rewrite_Click(object sender, RoutedEventArgs e)
    {
        var rewrite = Model.RewriteAsync();
        _rewrites.Add(rewrite);
        try { await rewrite; }
        finally { _rewrites.Remove(rewrite); }
    }

    private void Model_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Model.CanCopy)
        {
            _replacementCancellation?.Cancel();
            ClipboardMessage.Text = ClipboardHint;
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingReplacement is null && Model.Copy())
            ClipboardMessage.Text = "The preview is on the Windows clipboard.";
    }

    private async void Replace_Click(object sender, RoutedEventArgs e)
    {
        if (!Model.CanCopy || _pendingReplacement is not null) return;
        using var stop = new CancellationTokenSource();
        _replacementCancellation = stop;
        var replace = (System.Windows.Controls.Button)sender;
        replace.SetCurrentValue(IsEnabledProperty, false);
        try
        {
            _pendingReplacement = _replacement.ReplaceSelectionAsync(_selection, Model.OutputText,
                new WindowInteropHelper(this).Handle, stop.Token);
            var result = await _pendingReplacement;
            if (stop.IsCancellationRequested) return;
            if (result.Sent)
            {
                ClipboardMessage.Text = result.ClipboardRestored
                    ? "Paste sent to the verified editor. Previous clipboard restored."
                    : "Paste sent to the verified editor. Check the current clipboard before using it.";
            }
            else
            {
                ClipboardMessage.Text = "Could not safely replace the original selection. Use Copy and paste manually.";
            }
        }
        finally
        {
            _pendingReplacement = null;
            _replacementCancellation = null;
            replace.GetBindingExpression(IsEnabledProperty)?.UpdateTarget();
        }
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_canClose) return;
        Model.Cancel();
        _replacementCancellation?.Cancel();
        if (_rewrites.Count == 0 && _pendingReplacement is null) return;
        e.Cancel = true;
        if (_waitingToClose) return;
        _waitingToClose = true;
        IsEnabled = false;
        await Task.WhenAll(_rewrites.Append(_pendingReplacement ?? Task.CompletedTask));
        _canClose = true;
        Close();
    }

    private void PositionNearTarget(Rect? selectionBounds, nint targetHwnd)
    {
        try
        {
            GetCursorPos(out var mousePt);
            var hMonitor = selectionBounds.HasValue
                ? MonitorFromPoint(new PointApi { X = (int)selectionBounds.Value.Left, Y = (int)selectionBounds.Value.Top }, 2)
                : targetHwnd != 0
                    ? MonitorFromWindow(targetHwnd, 2)
                    : MonitorFromPoint(mousePt, 2);

            var mi = new MonitorInfo { CbSize = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(hMonitor, ref mi)) return;

            var dpi = VisualTreeHelper.GetDpi(this);
            var scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            var scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            var workLeft = mi.RcWork.Left / scaleX;
            var workTop = mi.RcWork.Top / scaleY;
            var workRight = mi.RcWork.Right / scaleX;
            var workBottom = mi.RcWork.Bottom / scaleY;

            double targetX, targetY;
            if (selectionBounds.HasValue && selectionBounds.Value.Width > 0 && selectionBounds.Value.Height > 0)
            {
                targetX = selectionBounds.Value.Left / scaleX;
                targetY = (selectionBounds.Value.Bottom + 12) / scaleY;
            }
            else
            {
                targetX = (mousePt.X + 16) / scaleX;
                targetY = (mousePt.Y + 16) / scaleY;
            }

            if (targetX + Width > workRight)
                targetX = workRight - Width - 12;
            if (targetX < workLeft)
                targetX = workLeft + 12;

            if (targetY + Height > workBottom)
                targetY = (targetY - Height - 24 > workTop) ? targetY - Height - 24 : workBottom - Height - 12;
            if (targetY < workTop)
                targetY = workTop + 12;

            Left = targetX;
            Top = targetY;
        }
        catch
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointApi { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectApi { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int CbSize;
        public RectApi RcMonitor;
        public RectApi RcWork;
        public int DwFlags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out PointApi lpPoint);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(PointApi pt, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint hMonitor, ref MonitorInfo lpmi);
}
