using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using FluentSend.Core.Diagnostics;
using FluentSend.Desktop.Services;

namespace FluentSend.Desktop;

public partial class App : Application
{
    private const string SingleInstanceMutexName = "Local\\VoxoraWindows_SingleInstance_Mutex";
    private const string WakeEventName = "Local\\FluentSendWindows_ShowDashboard";

    private Mutex? _instanceMutex;
    private bool _ownsInstance;
    private EventWaitHandle? _wakeEvent;
    private RegisteredWaitHandle? _wakeRegistration;
    private AppServices? _services;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var startInBackground = e.Args.Any(arg =>
            arg.Equals("--background", StringComparison.OrdinalIgnoreCase) ||
            arg.Equals("--tray", StringComparison.OrdinalIgnoreCase));
        // Open the event first so a second launch can signal even before the dashboard HWND exists.
        _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName, out var newEvent);
        _instanceMutex = new Mutex(true, SingleInstanceMutexName, out _ownsInstance);
        if (!_ownsInstance)
        {
            if (!startInBackground)
            {
                if (newEvent) NotifyLegacyInstance();
                else _wakeEvent.Set();
            }
            Shutdown();
            return;
        }

        _services = new AppServices();
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        var window = new MainWindow(_services);
        MainWindow = window;
        SessionEnding += (_, _) => window.RequestQuit();
        _wakeRegistration = ThreadPool.RegisterWaitForSingleObject(_wakeEvent,
            (_, _) => _ = Dispatcher.InvokeAsync(window.RestoreFromTray), null, Timeout.Infinite, executeOnlyOnce: false);

        if (startInBackground) window.StartInTray();
        else window.Show();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Log only the exception type name; never exception messages that could contain reflected text.
        _services?.Diagnostics.Record(DiagnosticLevel.Error, "ui", $"unhandled.{e.Exception.GetType().Name}");
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var typeName = e.ExceptionObject?.GetType().Name ?? "unknown";
        _services?.Diagnostics.Record(DiagnosticLevel.Error, "domain", $"unhandled.{typeName}");
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _services?.Diagnostics.Record(DiagnosticLevel.Warning, "task", $"unobserved.{e.Exception.GetType().Name}");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        _wakeRegistration?.Unregister(null);
        _wakeEvent?.Dispose();
        _services?.Dispose();
        _services = null;
        if (_ownsInstance) _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string lpString);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc enumProc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    private static void NotifyLegacyInstance()
    {
        var message = RegisterWindowMessage("Voxora_ShowApp_SingleInstance");
        EnumWindows((hwnd, _) =>
        {
            var sb = new StringBuilder(256);
            GetWindowText(hwnd, sb, 256);
            if (sb.ToString() != "Voxora · Premium Voice and Text") return true;
            PostMessage(hwnd, message, IntPtr.Zero, IntPtr.Zero);
            return false;
        }, IntPtr.Zero);
    }
}
