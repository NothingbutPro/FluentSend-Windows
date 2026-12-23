using System.Net.Http;
using FluentSend.Core.Authentication;
using FluentSend.Core.Configuration;
using FluentSend.Core.Diagnostics;
using FluentSend.Core.Presentation;
using FluentSend.Core.Rewrite;
using FluentSend.Desktop.ViewModels;

namespace FluentSend.Desktop.Services;

/// <summary>
/// Lightweight, zero-dependency composition root and lifetime manager for the desktop app.
/// </summary>
internal sealed class AppServices : IDisposable
{
    private readonly List<IDisposable> _disposables = [];

    public BackendSettings BackendSettings { get; }
    public SelectionShortcut? SelectionShortcut { get; }
    public VoiceDesktopOptions VoiceOptions { get; }
    public UserSettingsStore SettingsStore { get; }
    public DiagnosticLogger Diagnostics { get; }
    public SpeechWorkerClient LocalSpeechEngine { get; }
    public MockRewriteOptions MockOptions { get; }
    public WindowsClipboardService Clipboard { get; }
    public RewriteViewModel RewriteViewModel { get; }
    public WindowsSessionClient? SessionClient { get; }
    public string? SessionError { get; }
    public BackgroundPreferences BackgroundPreferences { get; }
    public AccountViewModel AccountViewModel { get; }
    public SettingsViewModel SettingsViewModel { get; }
    public MainShellViewModel ShellViewModel { get; }

    public AppServices()
    {
        Diagnostics = Track(new DiagnosticLogger());
        LocalSpeechEngine = Track(new SpeechWorkerClient(diagnostics: Diagnostics));
        SettingsStore = new UserSettingsStore();
        (BackendSettings, SelectionShortcut, VoiceOptions) = ConfigurationLoader.Load();
        MockOptions = new MockRewriteOptions();
        Clipboard = new WindowsClipboardService();
        RewriteViewModel = new RewriteViewModel(null, Clipboard);

        if (BackendSettings.DevelopmentUrl is Uri backend)
        {
            try
            {
                var store = Track(new WindowsCredentialStore(backend));
                var http = Track(new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
                {
                    BaseAddress = backend,
                    Timeout = TimeSpan.FromSeconds(30),
                    MaxResponseContentBufferSize = 1024 * 1024
                });
                var client = Track(new WindowsSessionClient(http, store, BuildInfo.Version,
                    buildVersion: BuildInfo.InformationalVersion));
                client.RequestFailed += failure =>
                    Diagnostics.Record(DiagnosticLevel.Warning, "http", $"{failure.Method}.{failure.ErrorCode}",
                        failure.HttpStatus, failure.ElapsedMilliseconds);
                client.LoadSavedSession();
                SessionClient = client;
            }
            catch (WindowsApiException exception)
            {
                SessionError = exception.Message;
                Diagnostics.Record(DiagnosticLevel.Warning, "auth", exception.ErrorCode ?? "session_unavailable", exception.HttpStatus);
            }
            catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
            {
                SessionError = "The protected Windows session is unavailable. Close other FluentSend windows and try again.";
                Diagnostics.Record(DiagnosticLevel.Warning, "auth", "credential_store_locked");
            }
        }

        BackgroundPreferences = BackgroundPreferences.Load(SettingsStore);
        AccountViewModel = new AccountViewModel(SessionClient, SessionError);
        SettingsViewModel = new SettingsViewModel(BackendSettings, SelectionShortcut, VoiceOptions);
        ShellViewModel = new MainShellViewModel(SelectionShortcut, VoiceOptions);

        Diagnostics.Record(DiagnosticLevel.Info, "app", "startup_initialized");
    }

    private T Track<T>(T resource) where T : IDisposable
    {
        _disposables.Add(resource);
        return resource;
    }

    public void Dispose()
    {
        for (var i = _disposables.Count - 1; i >= 0; i--)
            _disposables[i].Dispose();
        _disposables.Clear();
    }
}
