using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace FluentSend.Desktop.Services;

// Register and dispose on the owner window's dispatcher thread.
internal sealed class GlobalSelectionShortcut : IDisposable
{
    internal const int DictationHotkeyId = 0x4654;
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private const int ErrorHotkeyAlreadyRegistered = 1409;

    private readonly nint _owner;
    private readonly int _hotkeyId;
    private readonly SelectionShortcut _requestedShortcut;
    private readonly SelectionShortcut? _fallbackShortcut;
    private readonly Action<nint> _invoked;
    private readonly HwndSourceHook _hook;
    private HwndSource? _source;
    private bool _isPaused;

    public GlobalSelectionShortcut(nint owner, SelectionShortcut requestedShortcut, Action<nint> invoked,
        SelectionShortcut? fallbackShortcut = null, int hotkeyId = 0x4653, bool allowFallback = true)
    {
        _owner = owner;
        _hotkeyId = hotkeyId;
        _requestedShortcut = requestedShortcut;
        _fallbackShortcut = allowFallback
            ? fallbackShortcut ?? (requestedShortcut.DisplayName != "Ctrl+Shift+F2" ? SelectionShortcut.Parse("Ctrl+Shift+F2") : null)
            : null;
        _invoked = invoked;
        _hook = OnWindowMessage;

        if (owner == 0 || HwndSource.FromHwnd(owner) is not { IsDisposed: false } source || !source.CheckAccess())
            return;

        source.AddHook(_hook);
        _source = source;
        source.Disposed += OnSourceDisposed;

        RegisterCurrent();
    }

    public bool IsRegistered { get; private set; }
    public bool HasCollision { get; private set; }
    public SelectionShortcut? ActiveShortcut { get; private set; }
    public SelectionShortcut RequestedShortcut => _requestedShortcut;

    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            if (_isPaused == value) return;
            _isPaused = value;
            if (_isPaused)
            {
                Unregister();
            }
            else
            {
                RegisterCurrent();
            }
        }
    }

    private void RegisterCurrent()
    {
        if (_source is null || _owner == 0 || _isPaused) return;

        // Try requested shortcut
        if (RegisterHotKey(_owner, _hotkeyId, _requestedShortcut.Modifiers | ModNoRepeat, _requestedShortcut.VirtualKey))
        {
            IsRegistered = true;
            HasCollision = false;
            ActiveShortcut = _requestedShortcut;
            return;
        }

        var error = Marshal.GetLastWin32Error();
        HasCollision = error == ErrorHotkeyAlreadyRegistered;

        // If collision and fallback available, try fallback
        if (_fallbackShortcut is not null &&
            RegisterHotKey(_owner, _hotkeyId, _fallbackShortcut.Modifiers | ModNoRepeat, _fallbackShortcut.VirtualKey))
        {
            IsRegistered = true;
            ActiveShortcut = _fallbackShortcut;
            return;
        }

        IsRegistered = false;
        ActiveShortcut = null;
    }

    private void Unregister()
    {
        if (!IsRegistered || _owner == 0) return;
        UnregisterHotKey(_owner, _hotkeyId);
        IsRegistered = false;
    }

    public void Dispose()
    {
        if (_source is not { } source) return;
        _source = null;
        source.Disposed -= OnSourceDisposed;
        Unregister();
        source.RemoveHook(_hook);
    }

    private void OnSourceDisposed(object? sender, EventArgs e) => Dispose();

    private nint OnWindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmHotkey && wParam == _hotkeyId && IsRegistered && !_isPaused)
        {
            var foreground = GetForegroundWindow();
            handled = true;
            _invoked(foreground);
        }

        return 0;
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint hWnd, int id);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();
}
