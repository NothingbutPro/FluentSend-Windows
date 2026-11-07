using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using FluentSend.Desktop.Services;

namespace FluentSend.Desktop;

internal partial class RestingBar : Window
{
    private readonly Action _open;
    private readonly Action<nint> _dictate;

    internal RestingBar(Action open, Action<nint> dictate, FloatingVoiceBarPlacement placement)
    {
        _open = open;
        _dictate = dictate;
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            const int extendedStyle = -20;
            const int noActivate = 0x08000000;
            _ = SetWindowLong(handle, extendedStyle, GetWindowLong(handle, extendedStyle) | noActivate);
            HwndSource.FromHwnd(handle)?.AddHook(KeepEditorFocused);
        };
        placement.Attach(this);
        placement.AttachDragHandle(this, DragGrip);
    }

    private static nint KeepEditorFocused(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0021) return 0; // WM_MOUSEACTIVATE
        handled = true;
        return 3; // MA_NOACTIVATE: deliver the click without stealing the editor's focus.
    }

    private void Open_Click(object sender, RoutedEventArgs e) => _open();
    private void Dictate_Click(object sender, RoutedEventArgs e) => _dictate(GetForegroundWindow());

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint hwnd, int index, int value);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();
}
