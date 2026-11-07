using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using FluentSend.Core.Configuration;
using FluentSend.Core.Presentation;
using FluentSend.Core.Rewrite;
using FluentSend.Desktop.Services;

namespace FluentSend.Desktop.SmokeTests;

internal static class DashboardWindowBoundsChecks
{
    private const int SmXVirtualScreen = 76;
    private const uint WmSettingChange = 0x001A;
    private const uint WmDisplayChange = 0x007E;
    private const uint WmDpiChanged = 0x02E0;
    private const int SpiSetWorkArea = 0x002F;
    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpMoveOnly = 0x0015; // NoSize | NoZOrder | NoActivate

    internal static async Task RunAsync(Action<bool, string> check)
    {
        CheckMinimumFits(check);
        var clipboard = new WindowsClipboardService();
        var window = new MainWindow(new RewriteViewModel(null, clipboard), new MockRewriteOptions(),
            BackendSettings.Load("{}"), null, clipboard)
        {
            Width = SystemParameters.VirtualScreenWidth * 2,
            Height = SystemParameters.VirtualScreenHeight * 2
        };

        try
        {
            window.Show();
            var handle = new WindowInteropHelper(window).Handle;
            check(GetWorkArea(handle).Contains(GetBounds(handle)),
                "Oversized dashboard startup fits the monitor work area before Show returns");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            MoveOutsideDesktop(handle);
            check(!GetWorkArea(handle).Contains(GetBounds(handle)), "Fixture places the dashboard outside the current work area");
            SendMessage(handle, WmDisplayChange, 0, 0);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            check(GetWorkArea(handle).Contains(GetBounds(handle)),
                "Display change recovers a dashboard outside the connected monitor layout");

            MovePastWorkAreaEdge(handle);
            SendMessage(handle, WmSettingChange, SpiSetWorkArea, 0);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            check(GetWorkArea(handle).Contains(GetBounds(handle)), "Work-area change recovers the dashboard caption and edges");

            MovePastWorkAreaEdge(handle);
            SendDpiSuggestion(handle);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            check(GetWorkArea(handle).Contains(GetBounds(handle)), "DPI notification refits the window after WPF applies its suggestion");

            window.Hide();
            MovePastWorkAreaEdge(handle);
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var normalBounds = GetBounds(handle);
            check(GetWorkArea(handle).Contains(normalBounds), "Showing a hidden normal dashboard recovers its window bounds");

            window.WindowState = WindowState.Maximized;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var maximizedBounds = GetBounds(handle);
            SendMessage(handle, WmDisplayChange, 0, 0);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            check(window.WindowState == WindowState.Maximized && GetBounds(handle).Equals(maximizedBounds),
                "Display handling leaves the system's maximized bounds intact");

            window.WindowState = WindowState.Normal;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            check(GetBounds(handle).Equals(normalBounds), "A fitting normal rectangle survives maximize and restore");
        }
        finally
        {
            window.RequestQuit();
        }
    }

    private static void CheckMinimumFits(Action<bool, string> check)
    {
        var window = new Window
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            MinWidth = SystemParameters.VirtualScreenWidth * 2,
            MinHeight = SystemParameters.VirtualScreenHeight * 2
        };
        DashboardWindowBounds.Attach(window);
        try
        {
            window.Show();
            var handle = new WindowInteropHelper(window).Handle;
            var workArea = GetWorkArea(handle);
            var scale = GetDpiForWindow(handle) / 96.0;
            check(workArea.Contains(GetBounds(handle)) &&
                  Math.Abs(window.MinWidth - workArea.Width / scale) < 0.01 &&
                  Math.Abs(window.MinHeight - workArea.Height / scale) < 0.01,
                "A preferred minimum larger than the monitor is capped in DPI-adjusted units");
        }
        finally
        {
            window.Close();
        }
    }

    private static void SendDpiSuggestion(nint handle)
    {
        if (!GetWindowRect(handle, out var bounds))
            throw new InvalidOperationException("Cannot read dashboard bounds for the DPI suggestion.");
        var suggested = Marshal.AllocHGlobal(Marshal.SizeOf<NativeRect>());
        try
        {
            Marshal.StructureToPtr(bounds, suggested, false);
            var dpi = GetDpiForWindow(handle);
            SendMessage(handle, WmDpiChanged, (nint)(dpi | dpi << 16), suggested);
        }
        finally
        {
            Marshal.FreeHGlobal(suggested);
        }
    }

    private static void MoveOutsideDesktop(nint handle)
    {
        var bounds = GetBounds(handle);
        MoveWindow(handle, GetSystemMetrics(SmXVirtualScreen) - (int)bounds.Width - 100, (int)bounds.Top);
    }

    private static void MovePastWorkAreaEdge(nint handle)
    {
        var workArea = GetWorkArea(handle);
        MoveWindow(handle, (int)workArea.Left - 30, (int)workArea.Top - 30);
        if (GetWorkArea(handle).Contains(GetBounds(handle)))
            throw new InvalidOperationException("Cannot place the dashboard across its work-area edge.");
    }

    private static void MoveWindow(nint handle, int x, int y)
    {
        if (!SetWindowPos(handle, 0, x, y, 0, 0, SwpMoveOnly))
            throw new InvalidOperationException("Cannot move the dashboard fixture.");
    }

    private static Rect GetBounds(nint handle)
        => GetWindowRect(handle, out var rect) ? rect.Bounds : throw new InvalidOperationException("Cannot read dashboard bounds.");

    private static Rect GetWorkArea(nint handle)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(MonitorFromWindow(handle, MonitorDefaultToNearest), ref info)
            ? info.Work.Bounds
            : throw new InvalidOperationException("Cannot read dashboard monitor work area.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly Rect Bounds => new(Left, Top, Right - Left, Bottom - Top);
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
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);
}
