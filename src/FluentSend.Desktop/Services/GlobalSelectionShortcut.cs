using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace FluentSend.Desktop.Services;

// Register and dispose on the owner window's dispatcher thread.
internal sealed class GlobalSelectionShortcut : IDisposable
{
    private const int HotkeyId = 0x4653;
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;

    private readonly nint _owner;
    private readonly Action<nint> _invoked;
    private readonly HwndSourceHook _hook;
    private HwndSource? _source;

    public GlobalSelectionShortcut(nint owner, SelectionShortcut shortcut, Action<nint> invoked)
    {
        _owner = owner;
        _invoked = invoked;
        _hook = OnWindowMessage;

        if (owner == 0 || HwndSource.FromHwnd(owner) is not { IsDisposed: false } source || !source.CheckAccess())
            return;

        source.AddHook(_hook);
        if (!RegisterHotKey(owner, HotkeyId, shortcut.Modifiers | ModNoRepeat, shortcut.VirtualKey))
        {
            source.RemoveHook(_hook);
            return;
        }

        _source = source;
        source.Disposed += OnSourceDisposed;
    }

    public bool IsRegistered => _source is not null;

    public void Dispose()
    {
        if (_source is not { } source) return;
        _source = null;
        source.Disposed -= OnSourceDisposed;
        UnregisterHotKey(_owner, HotkeyId);
        source.RemoveHook(_hook);
    }

    private void OnSourceDisposed(object? sender, EventArgs e) => Dispose();

    private nint OnWindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmHotkey && wParam == HotkeyId && IsRegistered)
        {
            var foreground = GetForegroundWindow();
            handled = true;
            _invoked(foreground);
        }

        return 0;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint hWnd, int id);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();
}
