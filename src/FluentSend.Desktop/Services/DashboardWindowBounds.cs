using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace FluentSend.Desktop.Services;

/// <summary>Keeps the dashboard's normal window inside the active monitor's usable area.</summary>
internal sealed class DashboardWindowBounds
{
    private const int WmSettingChange = 0x001A;
    private const int WmDisplayChange = 0x007E;
    private const int WmEnterSizeMove = 0x0231;
    private const int WmExitSizeMove = 0x0232;
    private const int WmDpiChanged = 0x02E0;
    private const int SpiSetWorkArea = 0x002F;
    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    private readonly Window _window;
    private readonly double _preferredMinWidth;
    private readonly double _preferredMinHeight;
    private nint _handle;
    private bool _isMovingOrSizing;
    private DispatcherOperation? _pendingClamp;

    private DashboardWindowBounds(Window window)
    {
        _window = window;
        _preferredMinWidth = window.MinWidth;
        _preferredMinHeight = window.MinHeight;
        window.SourceInitialized += OnSourceInitialized;
        window.IsVisibleChanged += OnVisibilityChanged;
        window.StateChanged += OnStateChanged;
        window.Closed += OnClosed;
    }

    internal static void Attach(Window window) => _ = new DashboardWindowBounds(window);

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _handle = new WindowInteropHelper(_window).Handle;
        HwndSource.FromHwnd(_handle)?.AddHook(WindowMessage);
        ClampNormalBounds();
    }

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_window.IsVisible)
            ClampNormalBounds();
    }

    private void OnStateChanged(object? sender, EventArgs e) => ScheduleClamp();

    private void OnClosed(object? sender, EventArgs e)
    {
        _handle = 0;
        _pendingClamp?.Abort();
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        switch (message)
        {
            case WmEnterSizeMove:
                _isMovingOrSizing = true;
                break;
            case WmExitSizeMove:
                _isMovingOrSizing = false;
                ScheduleClamp();
                break;
            case WmDisplayChange:
            case WmDpiChanged:
            case WmSettingChange when wParam == SpiSetWorkArea:
                ScheduleClamp();
                break;
        }

        return 0;
    }

    private void ScheduleClamp()
    {
        if (_handle == 0 || _isMovingOrSizing || _pendingClamp is not null)
            return;

        // WPF first applies the native DPI suggestion or restore transition. Then fit the result.
        _pendingClamp = _window.Dispatcher.InvokeAsync(() =>
        {
            _pendingClamp = null;
            if (!_isMovingOrSizing)
                ClampNormalBounds();
        }, DispatcherPriority.Loaded);
    }

    private void ClampNormalBounds()
    {
        if (_handle == 0 || _window.WindowState != WindowState.Normal || IsIconic(_handle) || IsZoomed(_handle))
            return;

        var monitor = MonitorFromWindow(_handle, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info) || info.Work.Width <= 0 || info.Work.Height <= 0)
            return;

        var dpi = GetDpiForWindow(_handle);
        if (dpi == 0)
            return;

        // Keep the regular minimum unless the monitor is smaller in WPF device-independent units.
        // Geometry stays in virtual-screen pixels, including any negative monitor coordinates.
        _window.SetCurrentValue(FrameworkElement.MinWidthProperty, Math.Min(_preferredMinWidth, info.Work.Width * 96.0 / dpi));
        _window.SetCurrentValue(FrameworkElement.MinHeightProperty, Math.Min(_preferredMinHeight, info.Work.Height * 96.0 / dpi));

        if (!GetWindowRect(_handle, out var bounds))
            return;

        var width = Math.Min(bounds.Width, info.Work.Width);
        var height = Math.Min(bounds.Height, info.Work.Height);
        var x = Math.Clamp(bounds.Left, info.Work.Left, info.Work.Right - width);
        var y = Math.Clamp(bounds.Top, info.Work.Top, info.Work.Bottom - height);
        if (x != bounds.Left || y != bounds.Top || width != bounds.Width || height != bounds.Height)
            SetWindowPos(_handle, 0, x, y, width, height, SwpNoZOrder | SwpNoActivate);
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

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(nint hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);
}
