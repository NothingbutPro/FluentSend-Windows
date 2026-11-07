using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using FluentSend.Core.Authentication;
using FluentSend.Core.Presentation;
using FluentSend.Core.Rewrite;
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
    private HttpClient? _http;
    private WindowsCredentialStore? _store;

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

        var (settings, shortcut, voice) = ConfigurationLoader.Load();
        var demo = new MockRewriteOptions();
        var clipboard = new WindowsClipboardService();
        var model = new RewriteViewModel(null, clipboard);
        WindowsSessionClient? session = null;
        string? sessionError = null;
        if (settings.DevelopmentUrl is Uri backend)
        {
            try
            {
                _store = new WindowsCredentialStore(backend);
                _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
                {
                    BaseAddress = backend,
                    Timeout = TimeSpan.FromSeconds(30),
                    MaxResponseContentBufferSize = 1024 * 1024
                };
                var client = new WindowsSessionClient(_http, _store, BuildInfo.Version,
                    buildVersion: BuildInfo.InformationalVersion);
                client.LoadSavedSession();
                session = client;
            }
            catch (WindowsApiException exception)
            {
                sessionError = exception.Message;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                sessionError = "The protected Windows session is unavailable. Close other FluentSend windows and try again.";
            }
        }

        var window = new MainWindow(model, demo, settings, session, clipboard, shortcut, sessionError, voice,
            BackgroundPreferences.Load());
        MainWindow = window;
        SessionEnding += (_, _) => window.RequestQuit();
        _wakeRegistration = ThreadPool.RegisterWaitForSingleObject(_wakeEvent,
            (_, _) => _ = Dispatcher.InvokeAsync(window.RestoreFromTray), null, Timeout.Infinite, executeOnlyOnce: false);

        if (startInBackground) window.StartInTray();
        else window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _wakeRegistration?.Unregister(null);
        _wakeEvent?.Dispose();
        _http?.Dispose();
        _store?.Dispose();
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
