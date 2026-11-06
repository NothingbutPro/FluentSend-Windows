using System.IO;
using System.Net.Http;
using System.Windows;
using FluentSend.Core.Authentication;
using FluentSend.Core.Presentation;
using FluentSend.Core.Rewrite;
using FluentSend.Core.Selection;
using FluentSend.Desktop.Services;

namespace FluentSend.Desktop;

public partial class App : Application
{
    private HttpClient? _http;
    private WindowsCredentialStore? _store;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var settings = ConfigurationLoader.Load();
        var demo = new MockRewriteOptions();
        var model = new RewriteViewModel(null, new WindowsClipboardService());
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
                sessionError = "The protected Windows session is unavailable. Close other FluentSend windows and try again.";
            }
        }
        ISelectionBridge selection = new DisabledSelectionBridge();
        MainWindow = new MainWindow(model, demo, settings, session, selection, sessionError);
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _http?.Dispose();
        _store?.Dispose();
        base.OnExit(e);
    }
}
