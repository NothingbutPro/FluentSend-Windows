using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using FluentSend.Desktop.Services;

namespace FluentSend.Desktop.SmokeTests;

internal static class FloatingVoiceBarPlacementChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        // Secondary display at 150% scale, with the taskbar reserving the left edge.
        var workArea = new Rect(-1850, -120, 1850, 1040);
        var restingSize = new Size(180, 60);
        var activeSize = new Size(600, 150);
        var initial = FloatingVoiceBarLocation.Default;
        check(initial.Place(workArea, restingSize, 1.5) == new Point(-207, 833),
            "Default floating placement uses a DPI-scaled inset inside the monitor work area");

        var moved = initial.WithPosition("secondary", workArea, restingSize, new Point(-1015, 370));
        check(moved.Place(workArea, restingSize, 1.5) == new Point(-1015, 370) &&
              moved.Place(workArea, activeSize, 1.5) == new Point(-1225, 325),
            "Floating placement remembers a position and shares the same anchor with a resized bar");
        check(FloatingVoiceBarLocation.Parse(moved.Serialize()) == moved &&
              FloatingVoiceBarLocation.Parse("{broken") == initial &&
              FloatingVoiceBarLocation.Parse("""{"Dock":-1,"X":2}""") == initial,
            "Floating placement settings round-trip and recover from corrupt values");

        var bottom = moved with { Dock = FloatingVoiceBarDock.Bottom };
        var left = moved with { Dock = FloatingVoiceBarDock.Left };
        var right = moved with { Dock = FloatingVoiceBarDock.Right };
        check(bottom.Place(workArea, activeSize, 1.5) == new Point(-1225, 770) &&
              left.Place(workArea, activeSize, 1.5) == new Point(-1850, 325) &&
              right.Place(workArea, activeSize, 1.5) == new Point(-600, 325),
            "The dock edges use the work area and preserve the position along the edge");

        var clamped = initial.WithPosition("secondary", workArea, restingSize, new Point(-3000, 2000));
        check(clamped.Place(workArea, restingSize, 1.5) == new Point(-1850, 860),
            "Dragging beyond the usable area clamps the entire floating bar into view");
        var replacementWorkArea = new Rect(0, 60, 1280, 660);
        check(moved.Place(replacementWorkArea, activeSize, 1) == new Point(340, 315),
            "Saved relative placement fits a replacement display with a different work area");

        var placement = new FloatingVoiceBarPlacement(persist: false) { Dock = FloatingVoiceBarDock.Right };
        var resting = CreateWindow(120, 40);
        var active = CreateWindow(400, 100);
        placement.Attach(resting);
        placement.Attach(active);
        try
        {
            resting.Show();
            var restingHandle = new WindowInteropHelper(resting).Handle;
            var work = GetWorkArea(restingHandle);
            var restingBounds = GetBounds(restingHandle);
            check(work.Contains(restingBounds) && restingBounds.Right == work.Right,
                "The native resting window fits its dock before it is shown");

            resting.Hide();
            active.Show();
            var activeHandle = new WindowInteropHelper(active).Handle;
            var activeBounds = GetBounds(activeHandle);
            check(work.Contains(activeBounds) && activeBounds.Right == restingBounds.Right,
                "The native active window shares the resting window's monitor and dock");

            placement.Dock = FloatingVoiceBarDock.Bottom;
            check(GetBounds(activeHandle).Bottom == work.Bottom,
                "Changing the dock immediately moves the visible bar");
            resting.Show();
            check(work.Contains(GetBounds(restingHandle)) && GetBounds(restingHandle).Bottom == work.Bottom,
                "The resting window uses the shared dock when shown again");

            if (!SetWindowPos(activeHandle, 0, (int)work.Left - 20, (int)work.Top - 20, 0, 0, 0x0015))
                throw new InvalidOperationException("Cannot move the floating placement fixture.");
            SendMessage(activeHandle, 0x007E, 0, 0); // WM_DISPLAYCHANGE
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            check(work.Contains(GetBounds(activeHandle)) && GetBounds(activeHandle).Bottom == work.Bottom,
                "A display change recovers floating placement after a window leaves the work area");
        }
        finally
        {
            active.Close();
            resting.Close();
        }
    }

    private static Window CreateWindow(double width, double height) => new()
    {
        Width = width,
        Height = height,
        ResizeMode = ResizeMode.NoResize,
        WindowStyle = WindowStyle.None,
        ShowActivated = false,
        ShowInTaskbar = false
    };

    private static Rect GetBounds(nint handle) =>
        GetWindowRect(handle, out var bounds)
            ? bounds.Rect
            : throw new InvalidOperationException("Cannot read the floating window bounds.");

    private static Rect GetWorkArea(nint handle)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(MonitorFromWindow(handle, 2), ref info)
            ? info.Work.Rect
            : throw new InvalidOperationException("Cannot read the floating window monitor work area.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly Rect Rect => new(Left, Top, Right - Left, Bottom - Top);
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

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);
}
