using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;

namespace FluentSend.Desktop.Services;

public sealed class SystemTrayManager : IDisposable
{
    private const int WmUser = 0x0400;
    public const int WmTrayCallback = WmUser + 101;

    private const int NimAdd = 0x00000000;
    private const int NimDelete = 0x00000002;

    private const int NifMessage = 0x00000001;
    private const int NifIcon = 0x00000002;
    private const int NifTip = 0x00000004;

    private const int WmLbuttonUp = 0x0202;
    private const int WmLbuttonDblClk = 0x0203;
    private const int WmRbuttonUp = 0x0205;
    private const int WmContextMenu = 0x007B;

    private readonly IntPtr _hwnd;
    private readonly Action _onOpen;
    private readonly Action _onQuickRewrite;
    private readonly Action _onSettings;
    private readonly Action _onExit;
    private readonly Action? _onTogglePauseShortcuts;

    private IntPtr _hIcon = IntPtr.Zero;
    private ContextMenu? _contextMenu;
    private MenuItem? _pauseShortcutsItem;
    private bool _isCreated;
    private bool _disposed;

    public SystemTrayManager(IntPtr hwnd, Action onOpen, Action onQuickRewrite, Action onSettings, Action onExit, Action? onTogglePauseShortcuts = null)
    {
        _hwnd = hwnd;
        _onOpen = onOpen;
        _onQuickRewrite = onQuickRewrite;
        _onSettings = onSettings;
        _onExit = onExit;
        _onTogglePauseShortcuts = onTogglePauseShortcuts;

        InitializeIcon();
        CreateContextMenu();
    }

    public void UpdatePauseShortcutsText(bool isPaused)
    {
        if (_pauseShortcutsItem is not null)
            _pauseShortcutsItem.Header = isPaused ? "Resume Shortcuts" : "Pause Shortcuts";
    }

    internal bool IsAvailable => _isCreated;

    internal void RestoreIcon() => InitializeIcon();

    private void InitializeIcon()
    {
        try
        {
            if (_hIcon == IntPtr.Zero) _hIcon = CreateIconHandle();
            if (_hIcon == IntPtr.Zero) return;

            var nid = new NotifyIconData
            {
                cbSize = Marshal.SizeOf<NotifyIconData>(),
                hWnd = _hwnd,
                uID = 1001,
                uFlags = NifMessage | NifIcon | NifTip,
                uCallbackMessage = WmTrayCallback,
                hIcon = _hIcon,
                szTip = "FluentSend"
            };

            _isCreated = Shell_NotifyIconW(NimAdd, ref nid);
        }
        catch
        {
            // Fallback gracefully if tray creation fails in test environments
        }
    }

    private static IntPtr CreateIconHandle()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/FluentSend;component/Assets/FluentSend-App-Icon.ico");
            using var icon = Application.GetResourceStream(uri)?.Stream;
            if (icon is null) return IntPtr.Zero;

            // Use the original 32px frame from the supplied multi-resolution ICO.
            using var reader = new BinaryReader(icon);
            if (reader.ReadUInt16() != 0 || reader.ReadUInt16() != 1) return IntPtr.Zero;
            var count = reader.ReadUInt16();
            for (var frame = 0; frame < count; frame++)
            {
                var width = reader.ReadByte();
                var height = reader.ReadByte();
                reader.ReadBytes(6);
                var size = reader.ReadInt32();
                var offset = reader.ReadUInt32();
                if (width != 32 || height != 32 || size <= 0) continue;
                icon.Position = offset;
                var pixels = reader.ReadBytes(size);
                return CreateIconFromResourceEx(pixels, (uint)pixels.Length, true, 0x00030000, 32, 32, 0);
            }
            return IntPtr.Zero;
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    private void CreateContextMenu()
    {
        _contextMenu = new ContextMenu();
        if (Application.Current?.Resources["TrayContextMenuStyle"] is Style contextStyle)
            _contextMenu.Style = contextStyle;

        var headerItem = new MenuItem
        {
            Header = "FluentSend",
            IsEnabled = false,
            FontWeight = FontWeights.Bold
        };
        _contextMenu.Items.Add(headerItem);
        _contextMenu.Items.Add(new Separator());

        var openItem = new MenuItem
        {
            Header = "Open FluentSend",
            FontWeight = FontWeights.SemiBold
        };
        openItem.Click += (_, _) => _onOpen();
        _contextMenu.Items.Add(openItem);

        var quickItem = new MenuItem
        {
            Header = "Quick Rewrite"
        };
        quickItem.Click += (_, _) => _onQuickRewrite();
        _contextMenu.Items.Add(quickItem);

        var settingsItem = new MenuItem
        {
            Header = "Settings"
        };
        settingsItem.Click += (_, _) => _onSettings();
        _contextMenu.Items.Add(settingsItem);

        if (_onTogglePauseShortcuts is not null)
        {
            _contextMenu.Items.Add(new Separator());
            _pauseShortcutsItem = new MenuItem
            {
                Header = "Pause Shortcuts"
            };
            _pauseShortcutsItem.Click += (_, _) => _onTogglePauseShortcuts();
            _contextMenu.Items.Add(_pauseShortcutsItem);
        }

        _contextMenu.Items.Add(new Separator());

        var exitItem = new MenuItem
        {
            Header = "Quit FluentSend"
        };
        exitItem.Click += (_, _) => _onExit();
        _contextMenu.Items.Add(exitItem);
        _contextMenu.Opened += (_, _) =>
        {
            if (PresentationSource.FromVisual(_contextMenu) is HwndSource popup)
                SetForegroundWindow(popup.Handle);
        };
    }

    public void HandleTrayMessage(IntPtr lParam)
    {
        var msg = (int)(lParam.ToInt64() & 0xFFFF);
        if (msg is WmLbuttonUp or WmLbuttonDblClk)
        {
            _onOpen();
        }
        else if (msg is WmRbuttonUp or WmContextMenu)
        {
            ShowContextMenu();
        }
    }

    private void ShowContextMenu()
    {
        if (_contextMenu is null) return;
        _contextMenu.Placement = PlacementMode.MousePoint;
        _contextMenu.IsOpen = true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_contextMenu is not null) _contextMenu.IsOpen = false;

        if (_isCreated)
        {
            var nid = new NotifyIconData
            {
                cbSize = Marshal.SizeOf<NotifyIconData>(),
                hWnd = _hwnd,
                uID = 1001
            };
            Shell_NotifyIconW(NimDelete, ref nid);
            _isCreated = false;
        }

        if (_hIcon != IntPtr.Zero)
        {
            DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public int uVersionOrTimeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(int dwMessage, ref NotifyIconData lpData);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconFromResourceEx(byte[] pbIconBits, uint cbIconBits,
        [MarshalAs(UnmanagedType.Bool)] bool fIcon, uint dwVersion, int cxDesired, int cyDesired, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
