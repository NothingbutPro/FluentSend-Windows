using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace FluentSend.Desktop.Services;

/// <summary>Shares work-area placement between the resting and active voice bar windows.</summary>
internal sealed class FloatingVoiceBarPlacement
{
    private const int WmSettingChange = 0x001A;
    private const int WmDisplayChange = 0x007E;
    private const int WmDpiChanged = 0x02E0;
    private const int SpiSetWorkArea = 0x002F;
    private const int SmSwapButton = 23;
    private const int VkLeftButton = 0x01;
    private const int VkRightButton = 0x02;
    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    private readonly bool _persist;
    private readonly Dictionary<Window, Attachment> _windows = new();
    private FloatingVoiceBarLocation _location;
    private string? _lastMonitor;
    private DragState? _drag;

    internal FloatingVoiceBarPlacement(bool persist = true)
    {
        _location = persist ? FloatingVoiceBarLocation.Load() : FloatingVoiceBarLocation.Default;
        _persist = persist;
    }

    internal FloatingVoiceBarDock Dock
    {
        get => _location.Dock;
        set
        {
            if (_location.Dock == value) return;
            _location = _location with { Dock = value };
            if (_persist) _location.Save();
            foreach (var attachment in _windows.Values)
                if (attachment.Window.IsVisible)
                    Reposition(attachment.Window);
        }
    }

    internal void Attach(Window window, nint preferredMonitorWindow = 0)
    {
        if (_windows.ContainsKey(window)) return;
        var attachment = new Attachment(window, preferredMonitorWindow);
        _windows.Add(window, attachment);

        void Initialize()
        {
            attachment.Handle = new WindowInteropHelper(window).Handle;
            attachment.Source = HwndSource.FromHwnd(attachment.Handle);
            attachment.Source?.AddHook(WindowMessage);
            Reposition(window);
        }

        nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
        {
            if (message is WmDisplayChange or WmDpiChanged || message == WmSettingChange && wParam == SpiSetWorkArea)
                ScheduleReposition(attachment);
            return 0;
        }

        window.SourceInitialized += (_, _) => Initialize();
        window.IsVisibleChanged += (_, _) =>
        {
            if (window.IsVisible) Reposition(window);
            else if (_drag?.Window == window) EndDrag(window);
        };
        window.SizeChanged += (_, _) => ScheduleReposition(attachment);
        window.Closed += (_, _) =>
        {
            if (_drag?.Window == window) EndDrag(window);
            attachment.Pending?.Abort();
            if (attachment.Source is { IsDisposed: false } source)
                source.RemoveHook(WindowMessage);
            _windows.Remove(window);
        };
        if (new WindowInteropHelper(window).Handle != 0) Initialize();
    }

    internal void AttachDragHandle(Window window, UIElement grip)
    {
        grip.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (_drag is not null) return;
            BeginDrag(window);
            e.Handled = _drag is not null;
        };
        grip.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_drag?.Window != window) return;
            Drag(window);
            EndDrag(window);
            e.Handled = true;
        };
    }

    internal void Reposition(Window window, nint preferredMonitorWindow = 0)
    {
        if (!_windows.TryGetValue(window, out var attachment) || attachment.Handle == 0)
            return;
        if (preferredMonitorWindow != 0)
            attachment.PreferredMonitorWindow = preferredMonitorWindow;
        if (_drag is { HasMoved: true } drag && drag.Window == window)
        {
            Drag(window);
            return;
        }

        var monitor = FindMonitor(_location.Monitor) ?? FindMonitor(_lastMonitor) ??
                      ReadMonitor(MonitorFromWindow(attachment.PreferredMonitorWindow != 0
                          ? attachment.PreferredMonitorWindow : attachment.Handle, MonitorDefaultToNearest)) ??
                      ReadMonitor(MonitorFromWindow(attachment.Handle, MonitorDefaultToNearest));
        if (monitor is not { } display || !TryFit(attachment, display.WorkArea, out var bounds, out var size, out var scale))
            return;

        _lastMonitor = display.Device;
        Move(attachment.Handle, bounds, size, _location.Place(display.WorkArea, size, scale));
    }

    private void BeginDrag(Window window)
    {
        if (!_windows.TryGetValue(window, out var attachment) ||
            !GetWindowRect(attachment.Handle, out var bounds) ||
            bounds.Width <= 0 || bounds.Height <= 0 ||
            !GetCursorPos(out var cursor))
            return;

        var anchor = new Point(
            Math.Clamp((double)(cursor.X - bounds.Left) / bounds.Width, 0, 1),
            Math.Clamp((double)(cursor.Y - bounds.Top) / bounds.Height, 0, 1));
        var scale = GetDpiForWindow(attachment.Handle) / 96.0;
        var threshold = new Size(SystemParameters.MinimumHorizontalDragDistance * scale,
            SystemParameters.MinimumVerticalDragDistance * scale);
        var button = GetSystemMetrics(SmSwapButton) != 0 ? VkRightButton : VkLeftButton;
        // A no-activate window cannot capture a fast drag beyond its own visible area.
        var timer = new DispatcherTimer(DispatcherPriority.Input, window.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        timer.Tick += (_, _) =>
        {
            if (GetAsyncKeyState(button) < 0) Drag(window);
            else EndDrag(window);
        };
        _drag = new DragState(window, cursor, anchor, threshold, timer);
        timer.Start();
    }

    private void Drag(Window window)
    {
        if (_drag is not { } drag || drag.Window != window ||
            !_windows.TryGetValue(window, out var attachment) ||
            !GetCursorPos(out var cursor))
            return;
        if (!drag.HasMoved &&
            Math.Abs(cursor.X - drag.Start.X) < drag.Threshold.Width &&
            Math.Abs(cursor.Y - drag.Start.Y) < drag.Threshold.Height)
            return;
        if (ReadMonitor(MonitorFromPoint(cursor, MonitorDefaultToNearest)) is not { } display ||
            !TryFit(attachment, display.WorkArea, out var bounds, out var size, out var scale))
            return;

        var point = new Point(cursor.X - drag.Anchor.X * size.Width, cursor.Y - drag.Anchor.Y * size.Height);
        var location = _location.WithPosition(display.Device, display.WorkArea, size, point);
        var placed = location.Place(display.WorkArea, size, scale);
        _location = location.WithPosition(display.Device, display.WorkArea, size, placed);
        _lastMonitor = display.Device;
        drag.HasMoved = true;
        Move(attachment.Handle, bounds, size, placed);
    }

    private void EndDrag(Window window)
    {
        if (_drag is not { } drag || drag.Window != window) return;
        _drag = null;
        drag.Timer.Stop();
        if (drag.HasMoved && _persist) _location.Save();
    }

    private void ScheduleReposition(Attachment attachment)
    {
        if (!attachment.Window.IsVisible || attachment.Pending is not null) return;
        // Wait for WPF to apply the suggested DPI bounds and complete layout.
        attachment.Pending = attachment.Window.Dispatcher.InvokeAsync(() =>
        {
            attachment.Pending = null;
            if (attachment.Window.IsVisible) Reposition(attachment.Window);
        }, DispatcherPriority.Loaded);
    }

    private static bool TryFit(Attachment attachment, Rect workArea, out NativeRect bounds, out Size size, out double scale)
    {
        size = default;
        scale = GetDpiForWindow(attachment.Handle) / 96.0;
        if (!GetWindowRect(attachment.Handle, out bounds) || scale == 0 || bounds.Width <= 0 || bounds.Height <= 0)
            return false;

        var window = attachment.Window;
        window.SetCurrentValue(FrameworkElement.MaxWidthProperty, Math.Min(attachment.MaxWidth, workArea.Width / scale));
        window.SetCurrentValue(FrameworkElement.MaxHeightProperty, Math.Min(attachment.MaxHeight, workArea.Height / scale));
        size = new Size(Math.Min(bounds.Width, workArea.Width), Math.Min(bounds.Height, workArea.Height));
        return true;
    }

    private static void Move(nint handle, NativeRect bounds, Size size, Point point)
    {
        var sameSize = size.Width == bounds.Width && size.Height == bounds.Height;
        if (sameSize && point.X == bounds.Left && point.Y == bounds.Top) return;
        SetWindowPos(handle, 0, (int)point.X, (int)point.Y, (int)size.Width, (int)size.Height,
            SwpNoZOrder | SwpNoActivate | (sameSize ? SwpNoSize : 0));
    }

    private static Monitor? FindMonitor(string? device)
    {
        if (device is null) return null;
        Monitor? result = null;
        EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            var monitor = ReadMonitor(handle);
            if (!string.Equals(monitor?.Device, device, StringComparison.OrdinalIgnoreCase)) return true;
            result = monitor;
            return false;
        }, 0);
        return result;
    }

    private static Monitor? ReadMonitor(nint handle)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>(), Device = "" };
        if (handle == 0 || !GetMonitorInfo(handle, ref info) || info.Work.Width <= 0 || info.Work.Height <= 0)
            return null;
        return new Monitor(info.Device, new Rect(info.Work.Left, info.Work.Top, info.Work.Width, info.Work.Height));
    }

    private sealed class Attachment(Window window, nint preferredMonitorWindow)
    {
        internal Window Window { get; } = window;
        internal double MaxWidth { get; } = window.MaxWidth;
        internal double MaxHeight { get; } = window.MaxHeight;
        internal nint PreferredMonitorWindow { get; set; } = preferredMonitorWindow;
        internal nint Handle { get; set; }
        internal HwndSource? Source { get; set; }
        internal DispatcherOperation? Pending { get; set; }
    }

    private sealed class DragState(Window window, NativePoint start, Point anchor, Size threshold, DispatcherTimer timer)
    {
        internal Window Window { get; } = window;
        internal NativePoint Start { get; } = start;
        internal Point Anchor { get; } = anchor;
        internal Size Threshold { get; } = threshold;
        internal DispatcherTimer Timer { get; } = timer;
        internal bool HasMoved { get; set; }
    }

    private readonly record struct Monitor(string Device, Rect WorkArea);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Device;
    }

    private delegate bool MonitorEnumProc(nint monitor, nint dc, nint clip, nint data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorEnumProc callback, nint data);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);
}
