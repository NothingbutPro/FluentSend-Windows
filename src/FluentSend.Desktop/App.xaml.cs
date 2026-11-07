using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using FluentSend.Core.Authentication;
using FluentSend.Core.Presentation;
using FluentSend.Core.Rewrite;
using FluentSend.Desktop.Services;

namespace FluentSend.Desktop;

public partial class App : Application
{
    private const string SingleInstanceMutexName = "Local\\VoxoraWindows_SingleInstance_Mutex";
    private static readonly int WmShowApp = RegisterWindowMessage("Voxora_ShowApp_SingleInstance");

    private Mutex? _instanceMutex;
    private HttpClient? _http;
    private WindowsCredentialStore? _store;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instanceMutex = new Mutex(true, SingleInstanceMutexName, out var isNewInstance);
        if (!isNewInstance)
        {
            NotifyExistingInstance(WmShowApp);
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
                var client = new WindowsSessionClient(_http, _store,
                    typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.1.0");
                client.LoadSavedSession();
                session = client;
            }
            catch (WindowsApiException exception)
            {
                sessionError = exception.Message;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                sessionError = "The protected Windows session is unavailable. Close other Voxora windows and try again.";
            }
        }

        var window = new MainWindow(model, demo, settings, session, clipboard, shortcut, sessionError, voice);
        MainWindow = window;

        var startInBackground = e.Args.Any(arg =>
            arg.Equals("--background", StringComparison.OrdinalIgnoreCase) ||
            arg.Equals("--tray", StringComparison.OrdinalIgnoreCase));

        if (startInBackground)
        {
            _ = new WindowInteropHelper(window).EnsureHandle();
            window.WindowState = WindowState.Minimized;
            window.ShowInTaskbar = false;
            window.Hide();
        }
        else
        {
            window.Show();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _instanceMutex?.ReleaseMutex();
        }
        catch (ApplicationException) { }
        _instanceMutex?.Dispose();
        _http?.Dispose();
        _store?.Dispose();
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

    private static void NotifyExistingInstance(int message)
    {
        var found = false;
        EnumWindows((hwnd, _) =>
        {
            var sb = new StringBuilder(256);
            GetWindowText(hwnd, sb, 256);
            if (sb.ToString().StartsWith("Voxora", StringComparison.Ordinal))
            {
                PostMessage(hwnd, message, IntPtr.Zero, IntPtr.Zero);
                found = true;
            }
            return true;
        }, IntPtr.Zero);

        if (!found)
        {
            PostMessage((IntPtr)0xFFFF, message, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
