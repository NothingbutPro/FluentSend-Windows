using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FluentSend.Core.Authentication;
using FluentSend.Core.Configuration;
using FluentSend.Core.Presentation;
using FluentSend.Core.Rewrite;
using FluentSend.Core.Voice;
using FluentSend.Desktop;
using FluentSend.Desktop.Services;

namespace FluentSend.Desktop.SmokeTests;

// In-process native WPF integration checks. Only the clipboard preservation fixture uses the OS clipboard.
internal static class Program
{
    private static int _checks;
    private static string _output = "";
    private static bool _skipOsClipboard;

    [STAThread]
    public static int Main(string[] args)
    {
        _skipOsClipboard = args.Contains("--skip-os-clipboard", StringComparer.OrdinalIgnoreCase);
        var pathArg = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
        _output = Path.GetFullPath(pathArg ?? "artifacts/screenshots");
        Directory.CreateDirectory(_output);
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/FluentSend;component/Themes/Theme.xaml")
        });
        var exitCode = 1;
        application.Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                await RunAsync();
                Console.WriteLine($"PASS: {_checks} WPF integration checks; renders in {_output}");
                exitCode = 0;
            }
            catch (Exception exception) { Console.Error.WriteLine(exception); }
            finally { application.Shutdown(); }
        });
        application.Run();
        return exitCode;
    }

    private static async Task RunAsync()
    {
        CheckProtectedCredentials();
        CheckUserSettingsAndStartupApproval();
        CheckPhase1ViewModelsAndFocus();
        await DashboardWindowBoundsChecks.RunAsync(Check);
        await FloatingVoiceBarPlacementChecks.RunAsync(Check);
        if (!_skipOsClipboard)
        {
            await SelectionCaptureChecks.RunAsync();
            Check(true, "Selection capture rejects missing or timed-out targets and redacts results");
        }
        else
        {
            Console.WriteLine("SKIP: OS clipboard preservation fixture (--skip-os-clipboard)");
        }
        Check(SelectionShortcut.Parse(null)?.DisplayName == "Ctrl+Shift+F2", "The default shortcut avoids AltGr typing chords");
        Check(SelectionShortcut.Parse(" Shift + Ctrl + f8 ")?.DisplayName == "Ctrl+Shift+F8", "A custom shortcut is parsed and normalized");
        Check(SelectionShortcut.Parse("Ctrl+C") is null && SelectionShortcut.Parse("Ctrl+Alt+F12") is null,
            "Common editing commands and the reserved debugger key cannot be registered as shortcuts");
        var defaults = ConfigurationLoader.ParseOptions("{}");
        var installedDefaults = ConfigurationLoader.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), null);
        Check(installedDefaults.Backend.DevelopmentUrl?.Host == "fluentsend-backend.onrender.com" &&
              installedDefaults.Voice.Shortcut?.DisplayName == "Ctrl+Shift+F9",
            "A missing installed configuration uses the embedded backend and dictation defaults");
        var configured = ConfigurationLoader.ParseOptions("""
            {"VoiceShortcut":"Shift+Ctrl+F8","VoiceStopToTranscribe":true,"EnableVoiceAccuracyQa":true}
            """);
        Check(defaults.Voice.Shortcut?.DisplayName == "Ctrl+Shift+F9" && !defaults.Voice.StopToTranscribe &&
              !defaults.Voice.EnableAccuracyQa && configured.Voice.Shortcut?.DisplayName == "Ctrl+Shift+F8" &&
              configured.Voice.StopToTranscribe && configured.Voice.EnableAccuracyQa &&
              ConfigurationLoader.ParseOptions("""{"VoiceShortcut":""}""").Voice.Shortcut is null,
            "Dictation configuration keeps cloud submission and accuracy QA opt-in");
        await CheckQuickRewriteAsync();
        await CheckFloatingDictationAsync();
        await CheckAccountStatusAsync();
        if (!_skipOsClipboard)
            await CheckHiddenDashboardHotkeyAsync();
        else
            Console.WriteLine("SKIP: Hidden tray hotkey fixture (--skip-os-clipboard)");
        var bindingErrors = new BindingErrors();
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindingErrors);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        var clipboard = new RecordingClipboard();
        var options = new MockRewriteOptions { Delay = TimeSpan.FromMilliseconds(150) };
        var model = new RewriteViewModel(null, clipboard);
        using var pairingBackend = new PairingBackend();
        using var http = new HttpClient(pairingBackend) { BaseAddress = new Uri("https://backend.test") };
        var session = new WindowsSessionClient(http, new EmptyCredentialStore(), "0.1.0");
        var window = new MainWindow(model, options, BackendSettings.Load("{\"DevelopmentBackendUrl\":\"http://localhost:5080\"}"),
            session, clipboard);
        window.Show();
        await Drain();
        Console.WriteLine($"Layout: window {window.ActualWidth}x{window.ActualHeight}; content {((FrameworkElement)window.Content).ActualWidth}x{((FrameworkElement)window.Content).ActualHeight}");
        Check(!Named<Button>(window, "Rewrite text").IsEnabled, "Empty draft cannot be rewritten");
        Check(!Named<Button>(window, "Copy rewritten text").IsEnabled, "Empty result cannot be copied");
        Render(window, "01-workspace-empty.png");
        Click(Named<Button>(window, "Load sample text"));
        await Drain();
        Check(!Named<Button>(window, "Rewrite text").IsEnabled, "Live rewrite stays disabled with an unpaired draft");
        Click(Named<Button>(window, "Development settings"));
        ((CheckBox)window.FindName("MockMode")).IsChecked = true;
        Click(Named<Button>(window, "Rewrite workspace"));
        Check(model.InputText.Contains("updated draft", StringComparison.Ordinal), "Sample enters editable input");
        Named<ComboBox>(window, "Rewrite tone").SelectedItem = RewriteTone.Professional;
        Check(model.SelectedTone == RewriteTone.Professional, "Tone binding updates model");
        var rewriteLanguage = Named<ComboBox>(window, "Rewrite language");
        rewriteLanguage.SelectedItem = "Spanish";
        Check(model.SelectedLanguage == "Spanish", "Main rewrite language selector updates model");
        rewriteLanguage.SelectedItem = "Original";
        Check(model.SelectedLanguage == "Original", "Main rewrite language resets to Original");
        Click(Named<Button>(window, "Rewrite text"));
        Check(model.IsBusy, "Rewrite enters loading state");
        Render(window, "02-workspace-loading.png");
        await Until(() => !model.IsBusy);
        await Drain();
        Check(model.State == RewriteState.Success && model.OutputText.StartsWith("Hello, could you", StringComparison.Ordinal), "Routed rewrite action produces selected tone output");
        Check(Named<Button>(window, "Copy rewritten text").IsEnabled, "Successful preview enables Copy");
        Check(clipboard.Writes.Count == 0, "Rewrite does not touch clipboard boundary");
        Click(Named<Button>(window, "Copy rewritten text"));
        Check(clipboard.Writes.SequenceEqual(new[] { model.OutputText }), "Explicit Copy writes exactly the reviewed result");
        Render(window, "03-workspace-success.png");

        Click(Named<Button>(window, "Development settings"));
        await Drain();
        Check(((ScrollViewer)window.FindName("DevelopmentPage")).Visibility == Visibility.Visible, "Development navigation works");
        ((CheckBox)window.FindName("ErrorSimulation")).IsChecked = true;
        Check(options.SimulateFailure, "Demo error switch reaches mock settings");
        Render(window, "04-development.png");
        Click(Named<Button>(window, "Rewrite workspace"));
        Click(Named<Button>(window, "Rewrite text"));
        await Until(() => !model.IsBusy);
        Check(model.State == RewriteState.Error && model.InputText.Length > 0, "Simulated error preserves input");
        await Drain();
        Render(window, "05-workspace-error.png");
        ((CheckBox)window.FindName("ErrorSimulation")).IsChecked = false;
        Click(Named<Button>(window, "Rewrite text"));
        await Until(() => !model.IsBusy);
        Check(model.State == RewriteState.Success, "Mock error recovers without restarting");

        Click(Named<Button>(window, "Rewrite text"));
        Click(Named<Button>(window, "Cancel rewrite"));
        Check(model.State == RewriteState.Cancelled && !model.IsBusy && model.OutputText.Length == 0, "Cancel clears pending output");
        Click(Named<Button>(window, "Rewrite text"));
        await Until(() => !model.IsBusy);
        Check(model.State == RewriteState.Success, "A new request succeeds after cancellation");

        window.Width = 800;
        window.Height = 780;
        await Drain();
        var inputCard = (Border)window.FindName("InputCard");
        var outputCard = (Border)window.FindName("OutputCard");
        Check(Grid.GetRow(outputCard) == 2 && Grid.GetColumn(outputCard) == 0, "Compact layout stacks editor cards");
        Check(inputCard.ActualWidth > 400 && Math.Abs(inputCard.ActualWidth - outputCard.ActualWidth) < 1, "Compact cards fit the available width");
        Render(window, "06-workspace-compact.png");
        ((ScrollViewer)window.FindName("RewritePage")).ScrollToBottom();
        await Drain();
        Render(window, "07-workspace-compact-result.png");

        window.Width = 1240;
        window.Height = 860;
        await Drain();
        Check(Grid.GetColumn(outputCard) == 2 && Grid.GetRow(outputCard) == 0, "Wide layout restores side-by-side cards");
        Click(Named<Button>(window, "Pair account"));
        await Drain();
        Check(((ScrollViewer)window.FindName("PairPage")).Visibility == Visibility.Visible, "Pairing navigation works");
        var pairStart = (Button)window.FindName("PairStart");
        var pairCancel = (Button)window.FindName("PairCancel");
        var pairingQr = (Image)window.FindName("PairingQr");
        var pairingCode = (TextBlock)window.FindName("PairingCode");
        Click(pairStart);
        await Until(() => pairingQr.Source is not null);
        Check(pairingCode.Text == "012345", "Pairing displays the QR and preserves the leading zero in the confirmation code");
        Click(pairCancel);
        await Until(() => pairStart.IsEnabled);
        Check(pairingQr.Source is null && pairingCode.Text.Length == 0, "Cancelling removes QR and confirmation code");
        Click(pairStart);
        await Until(() => pairingQr.Source is not null);
        await Until(() => pairStart.IsEnabled);
        Check(pairingQr.Source is null && pairingCode.Text.Length == 0, "Expiry removes QR and confirmation code");
        Check(pairingBackend.Creates == 2, "Cancellation and expiry leave no polling or exchange requests");
        Render(window, "08-pair-account.png");
        var pairingReason = (TextBlock)window.FindName("PairingReason");
        var pairingDiagnostic = (TextBlock)window.FindName("PairingDiagnostic");
        Click(pairStart);
        await Until(() => pairingReason.Text.StartsWith("Connection lost", StringComparison.Ordinal));
        Check(pairingQr.Source is not null, "Transient loss leaves the current QR visible");
        Check(pairingDiagnostic.Text.Contains("GET /api/v1/pairing/sessions/{id} · HTTP 503 · http_error", StringComparison.Ordinal),
            "Poll failure displays only redacted endpoint, status and error code");
        Render(window, "09-pairing-reconnecting-fixture.png");
        await Until(() => pairStart.IsEnabled);
        Check(pairingQr.Source is null && pairingReason.Text.StartsWith("Connection lost", StringComparison.Ordinal),
            "An outage through the deadline clears the QR and preserves the connection-loss explanation");
        Click(Named<Button>(window, "Rewrite workspace"));
        var input = Named<TextBox>(window, "Your draft");
        input.Text = "An edited draft";
        await Drain();
        Check(model.InputText == "An edited draft" && !model.CanCopy && model.OutputText.Length == 0, "Native text edit invalidates the old output");
        Click(Named<Button>(window, "Clear draft"));
        Check(model.InputText.Length == 0 && model.OutputText.Length == 0, "Clear resets editor and preview");
        Check(clipboard.Writes.Count == 1, "Other workflow actions never write clipboard");
        Click(Named<Button>(window, "Open quick rewrite"));
        var quick = Application.Current.Windows.OfType<QuickRewriteWindow>().Single();
        Check(quick.Model.IsMockMode && quick.Model.InputText.Length == 0, "The full app opens a blank quick draft in the current mode");
        quick.Model.InputText = "quick draft fixture";
        Click(Named<Button>(window, "Open quick rewrite"));
        Check(Application.Current.Windows.OfType<QuickRewriteWindow>().Single() == quick &&
            quick.Model.InputText == "quick draft fixture", "Reopening the compact window preserves its draft");
        await quick.CloseForShutdownAsync();

        // Verify Home dashboard navigation and visual layout
        Click(Named<Button>(window, "Home dashboard"));
        await Drain();
        Check(((ScrollViewer)window.FindName("HomePage")).Visibility == Visibility.Visible, "Home dashboard navigation works");
        var homeTexts = Descendants<TextBlock>((ScrollViewer)window.FindName("HomePage")).Select(t => t.Text).ToList();
        Check(homeTexts.Contains("Neutral") && homeTexts.Contains("Friendly") &&
              !homeTexts.Contains("Polite") && !homeTexts.Contains("Direct"),
            "Home tone showcase matches the real RewriteTone values");
        Check(((Button)window.FindName("HomeQuickRewriteButton")).Content?.ToString() == "Quick Rewrite",
            "Home shortcut label adapts when no global shortcut is registered");
        Render(window, "13-home-dashboard.png");

        // Verify Voice navigation and visual layout
        Click(Named<Button>(window, "Voice navigation"));
        await Drain();
        Check(((ScrollViewer)window.FindName("VoicePage")).Visibility == Visibility.Visible, "Voice navigation works");
        Check(Named<Button>(window, "Start recording").IsEnabled &&
              !Named<Button>(window, "Stop recording").IsEnabled &&
              !Named<Button>(window, "Cancel recording").IsEnabled,
            "Voice opens with capture idle and requires an explicit Start");
        Check(Named<TextBox>(window, "Transcript preview").IsReadOnly &&
              Named<TextBox>(window, "Transcript preview").Text.Length == 0,
            "Voice opens with an empty, read-only transcript preview");
        Check(Named<ComboBox>(window, "Transcription language").SelectedItem?.ToString() == "English" &&
              !Named<Button>(window, "Transcribe recording").IsEnabled &&
              !Named<Button>(window, "Polish transcript").IsEnabled,
            "Voice defaults to English and requires explicit transcription and polish");
        Render(window, "14-voice-showcase.png");

        // Verify Background & Startup settings controls
        Click(Named<Button>(window, "Development settings"));
        await Drain();
        var startupCheck = (CheckBox)window.FindName("StartupCheck")!;
        var minimizeToTrayCheck = (CheckBox)window.FindName("MinimizeToTrayCheck")!;
        var pauseCheck = (CheckBox)window.FindName("PauseShortcutsCheck")!;
        var selectionStatus = (TextBlock)window.FindName("SelectionStatus")!;
        ArgumentNullException.ThrowIfNull(startupCheck);
        ArgumentNullException.ThrowIfNull(minimizeToTrayCheck);
        ArgumentNullException.ThrowIfNull(pauseCheck);
        ArgumentNullException.ThrowIfNull(selectionStatus);
        Check(!startupCheck.IsChecked!.Value, "Windows startup is disabled by default");
        Check(minimizeToTrayCheck.IsChecked!.Value, "Minimize to tray is enabled by default");
        Check(!pauseCheck.IsChecked!.Value, "Global shortcuts are active by default");

        pauseCheck.IsChecked = true;
        await Drain();
        Check(selectionStatus.Text.StartsWith("Global shortcut paused", StringComparison.Ordinal) ||
              selectionStatus.Text.StartsWith("Global shortcut unavailable", StringComparison.Ordinal),
              "Pausing shortcuts updates the status display");
        pauseCheck.IsChecked = false;
        await Drain();

        if (_skipOsClipboard)
        {
            Console.WriteLine("SKIP: Tray minimize/close & resting bar checks (requires interactive Explorer shell)");
            Check(bindingErrors.Errors.Count == 0, "No WPF binding errors: " + string.Join(" | ", bindingErrors.Errors));
            window.RequestQuit();
            await Drain();
            return;
        }

        // Verify minimizing hides to tray and RestoreFromTray restores normal window
        window.WindowState = WindowState.Minimized;
        await Drain();
        Check(!window.IsVisible, "Minimizing to tray hides the main window from taskbar and view");
        window.RestoreFromTray();
        await Drain();
        Check(window.IsVisible && window.WindowState == WindowState.Normal, "Restoring from tray recovers normal window state");
        foreach (var assistant in Application.Current.Windows.OfType<QuickRewriteWindow>().ToArray()) assistant.Close();
        window.WindowState = WindowState.Maximized;
        window.Close();
        await Drain();
        Check(!window.IsVisible && Application.Current.Windows.OfType<MainWindow>().Contains(window),
            "Closing a background-enabled dashboard hides it without destroying the window");
        var bar = Application.Current.Windows.OfType<RestingBar>().Single();
        Check(bar.IsVisible && !bar.IsActive && !bar.ShowInTaskbar, "Resting bar is visible without activating or appearing in the taskbar");
        window.RestoreFromTray();
        Check(window.IsVisible && window.WindowState == WindowState.Maximized,
            "Restoring the hidden dashboard preserves its maximized state");

        Check(bindingErrors.Errors.Count == 0, "No WPF binding errors: " + string.Join(" | ", bindingErrors.Errors));
        window.RequestQuit();
        await Drain();
        Check(!Application.Current.Windows.OfType<MainWindow>().Contains(window) &&
              !Application.Current.Windows.OfType<RestingBar>().Contains(bar), "Explicit Quit destroys the dashboard and resting bar");
    }

    private static async Task CheckAccountStatusAsync()
    {
        var store = new AccountFixtureStore();
        using var backend = new AccountFixtureBackend();
        using var http = new HttpClient(backend) { BaseAddress = new Uri("https://backend.test") };
        var session = new WindowsSessionClient(http, store, "0.1.0");
        session.LoadSavedSession();
        var clipboard = new RecordingClipboard();
        var window = new MainWindow(new(null, clipboard), new(), new(http.BaseAddress, null), session, clipboard);
        window.Show();
        try
        {
            var status = (TextBlock)window.FindName("PairingHeading")!;
            Check(status.Text == "Account status unknown" && backend.Requests == 0,
                "A DPAPI credential starts with an unverified Account status");
            Click(Named<Button>(window, "Pair account"));
            await Until(() => status.Text == "Can’t verify connection");
            Check(backend.Requests == 1 && store.Load() is not null, "Opening Account checks validity and preserves the credential offline");
            backend.Revoked = true;
            Click((Button)window.FindName("AccountCheck")!);
            await Until(() => status.Text == "Disconnected");
            var pairAgain = (Button)window.FindName("PairStart")!;
            Check(backend.Requests == 2 && store.Load() is null && pairAgain.IsEnabled && (string)pairAgain.Content == "Pair again",
                "A confirmed revocation clears the credential and offers Pair again");
        }
        finally { window.RequestQuit(); }
    }

    private static async Task CheckHiddenDashboardHotkeyAsync()
    {
        var clipboard = new RecordingClipboard();
        var options = new VoiceDesktopOptions(SelectionShortcut.Parse("Ctrl+Shift+F11"), false, false);
        var window = new MainWindow(new(null, clipboard), new(), new(null, null), null, clipboard, voiceOptions: options);
        window.StartInTray();
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            var status = (TextBlock)window.FindName("VoiceShortcutStatus")!;
            Check(!window.IsVisible && status.Text == "Voice shortcut active · Ctrl+Shift+F11",
                $"A dashboard launched to the tray registers its dictation shortcut while hidden (visible={window.IsVisible}, status='{status.Text}')");

            const uint hotkeyMessage = 0x0312;
            SendMessage(handle, hotkeyMessage, GlobalSelectionShortcut.DictationHotkeyId, 0);
            await Until(() => Application.Current.Windows.OfType<VoiceDictationWindow>().Any());
            var dictation = Application.Current.Windows.OfType<VoiceDictationWindow>().Single();
            Check(!window.IsVisible && dictation.IsVisible, "A dictation hotkey message opens only the floating window");

            window.RequestQuit();
            await Until(() => !Application.Current.Windows.OfType<VoiceDictationWindow>().Any());
            Check(!Application.Current.Windows.OfType<MainWindow>().Contains(window),
                "Quit from a hidden dashboard closes its floating dictation window");
        }
        finally { window.RequestQuit(); }
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint handle, uint message, nint wParam, nint lParam);

    private sealed class AccountFixtureStore : IRefreshCredentialStore
    {
        private RefreshCredential? _credential = new("device-fixture", "fixture-refresh");
        public RefreshCredential? Load() => _credential;
        public void Save(RefreshCredential credential) => _credential = credential;
        public void Clear() => _credential = null;
    }

    private sealed class AccountFixtureBackend : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public bool Revoked { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Requests++;
            if (request.RequestUri?.AbsolutePath != "/api/v1/auth/refresh-session") throw new InvalidOperationException("Unexpected account validation endpoint.");
            if (!Revoked) throw new HttpRequestException("Fixture offline");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = JsonContent.Create(new { detail = new { error = "invalid_refresh_session" } })
            });
        }
    }

    private static async Task CheckFloatingDictationAsync()
    {
        var clipboard = new RecordingClipboard();
        var microphone = new DictationFixtureMicrophone();
        var client = new DictationFixtureClient();
        var options = new VoiceDesktopOptions(SelectionShortcut.Parse("Ctrl+Shift+F9"), false, true);
        var blocked = new VoiceDictationWindow(new(), new(SelectionCaptureStatus.Protected),
            microphone, client, clipboard, options, liveAvailable: true);
        blocked.Show();
        await blocked.BeginAsync();
        Check(microphone.Starts == 0, "A protected target cannot start floating capture");
        Check(blocked.WindowStyle == WindowStyle.None && !blocked.ShowActivated &&
              blocked.ActualWidth <= 390 && blocked.ActualHeight < 180,
            "A blocked target shows a compact, chrome-free bar without taking focus");
        await blocked.CloseForShutdownAsync();

        var window = new VoiceDictationWindow(new(), new(SelectionCaptureStatus.CopyOnly),
            microphone, client, clipboard, options, liveAvailable: true);
        window.Show();
        Check(microphone.Starts == 0 && !window.IsActive, "Showing the bar alone neither starts recording nor takes focus");
        await Drain();
        var capture = window.BeginAsync();
        await Drain();
        var waveform = (System.Windows.Controls.Primitives.UniformGrid)window.FindName("Waveform")!;
        await Until(() => waveform.Children.OfType<System.Windows.Shapes.Rectangle>().Any(bar => bar.Height > 2));
        Check(window.Session.IsRecording && waveform.IsVisible && window.ActualHeight < 180,
            "Explicit start shows the live signal meter in a compact recording bar");
        Render(window, "16-voice-recording-fixture.png");
        var language = Named<ComboBox>(window, "Transcription language");
        Check(language.IsEnabled && language.Items.Count == 4, "All four languages are available during floating capture");
        language.SelectedItem = VoiceLanguage.Hindi;
        window.ShortcutInvoked();
        await capture;
        await Drain();
        Check(client.Requests == 0 && Named<Button>(window, "Transcribe recording").IsEnabled,
            "Stopping floating dictation leaves submission explicit");
        Click(Named<Button>(window, "Transcribe recording"));
        await Until(() => window.Session.CanCopy);
        await Drain();
        Check(Named<TextBox>(window, "Transcript preview").Text == "Fixture speech." &&
              !Named<Button>(window, "Insert transcript").IsEnabled,
            "Floating dictation shows the backend result and blocks Insert for a Copy-only target");
        Render(window, "17-voice-review-fixture.png");
        window.Session.CopyTranscript();
        Check(clipboard.Writes.SequenceEqual(new[] { "Fixture speech." }) && client.Requests == 1 &&
              client.Language == VoiceLanguage.Hindi, "Copy-only dictation submits once in the chosen language and copies the result");
        await window.CloseForShutdownAsync();

        var recordingWindow = new VoiceDictationWindow(new(), new(SelectionCaptureStatus.CopyOnly),
            microphone, client, clipboard, options, liveAvailable: true);
        recordingWindow.Show();
        var inProgress = recordingWindow.BeginAsync();
        Check(recordingWindow.Session.IsRecording, "The shutdown fixture starts an in-progress floating capture");
        await recordingWindow.CloseForShutdownAsync();
        await inProgress.WaitAsync(TimeSpan.FromSeconds(2));
        Check(!recordingWindow.IsVisible && recordingWindow.Session.State == VoiceState.Cancelled && client.Requests == 1,
            "Closing floating dictation cancels active capture and sends no new request");

        var failed = new VoiceDictationWindow(new(), new(SelectionCaptureStatus.CopyOnly),
            microphone, client, clipboard, options, liveAvailable: true);
        client.Fail = true;
        failed.Show();
        var failedTake = failed.BeginAsync();
        failed.ShortcutInvoked();
        await failedTake;
        await Drain();
        Click(Named<Button>(failed, "Transcribe recording"));
        await Until(() => failed.Session.State == VoiceState.Error);
        await Drain();
        Check(!Named<Button>(failed, "Retry recording").IsVisible && !Named<Button>(failed, "Copy preview").IsVisible,
            "A failed upload exposes Dismiss without replaying or copying an absent transcript");
        Render(failed, "18-voice-error-fixture.png");
        Click(Named<Button>(failed, "Close dictation"));
        Check(!failed.IsVisible && client.Requests == 2, "Dismissing an upload error closes the bar with no retry");

        var processing = new VoiceDictationWindow(new(), new(SelectionCaptureStatus.CopyOnly),
            microphone, client, clipboard, options, liveAvailable: true);
        client.Fail = false;
        client.Pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
        processing.Show();
        var processingTake = processing.BeginAsync();
        processing.ShortcutInvoked();
        await processingTake;
        await Drain();
        Click(Named<Button>(processing, "Transcribe recording"));
        Check(processing.Session.State == VoiceState.Processing &&
              ((ProgressBar)processing.FindName("ProcessingBar")!).IsVisible,
            "A pending transcription shows the processing strip");
        Render(processing, "19-voice-processing-fixture.png");
        await processing.CloseForShutdownAsync();
        Check(!processing.IsVisible && processing.Session.State == VoiceState.Cancelled && client.Requests == 3,
            "Dismissing during transcription cancels the request and closes the bar");
    }

    private sealed class DictationFixtureMicrophone : IMicrophoneCapture
    {
        public int Starts { get; private set; }
        public string DefaultInputName() => "Fixture microphone";

        public Task<VoiceClip> RecordAsync(Action<string> started, CancellationToken stop)
            => RecordAsync(started, _ => { }, stop);

        public async Task<VoiceClip> RecordAsync(Action<string> started, Action<ReadOnlySpan<byte>> observePcm,
            CancellationToken stop)
        {
            Starts++;
            started(DefaultInputName());
            var sample = new byte[VoiceClip.MinimumBytes];
            Array.Fill(sample, (byte)64);
            observePcm(sample);
            try { await Task.Delay(Timeout.InfiniteTimeSpan, stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            return new(sample, sample.Length);
        }
    }

    private sealed class DictationFixtureClient : ISpeechTranscriptionClient
    {
        public int Requests { get; private set; }
        public VoiceLanguage Language { get; private set; }
        public bool Fail { get; set; }
        public TaskCompletionSource? Pause { get; set; }

        public async Task<VoiceTranscription> TranscribeAsync(VoiceClip clip, VoiceLanguage language, CancellationToken stop)
        {
            Requests++;
            Language = language;
            if (Fail) throw new WindowsApiException("Fixture provider timed out.", 504, "stt_timeout");
            if (Pause is { } pause) await pause.Task.WaitAsync(stop);
            return new VoiceTranscription("Fixture speech.", "deepinfra", 10, false);
        }
    }

    private static async Task CheckQuickRewriteAsync()
    {
        var clipboard = new RecordingClipboard();
        var model = new RewriteViewModel(null, clipboard);
        var captured = new SelectionCaptureResult(SelectionCaptureStatus.Captured, "synthetic selected passage");
        var quick = new QuickRewriteWindow(model, captured, () => { });
        Check(quick.Icon is not DrawingImage, "Quick Rewrite uses the FluentSend icon asset instead of the legacy drawing");
        quick.Show();
        await Drain();
        var clipboardMessage = (TextBlock)quick.FindName("ClipboardMessage");
        var clipboardHint = clipboardMessage.Text;
        Check(model.InputText == "synthetic selected passage" && model.OutputText.Length == 0,
            "Quick rewrite preloads the selection without submitting it");
        Check(!Named<Button>(quick, "Rewrite selection").IsEnabled, "Unpaired quick rewrite blocks live requests");
        Render(quick, "15-floating-assistant.png");

        var mockOpts = new MockRewriteOptions { Delay = TimeSpan.FromMilliseconds(250) };
        model.SetMode(new MockRewriteService(mockOpts), true);
        Check(model.State == RewriteState.Idle && clipboard.Writes.Count == 0, "Switching quick mode leaves the selection and clipboard intact");
        
        var rewriteTask = model.RewriteAsync();
        await Drain();
        if (model.IsBusy) Render(quick, "16-floating-assistant-rewriting.png");
        await rewriteTask;
        Check(model.State == RewriteState.Success, "Rewrite finishes successfully");
        Render(quick, "17-floating-assistant-result.png");
        Check(clipboard.Writes.Count == 0, "Quick rewrite does not write the clipboard");
        Click(Named<Button>(quick, "Copy reviewed text"));
        Check(clipboard.Writes.SequenceEqual(new[] { model.OutputText }), "Quick Copy writes exactly the reviewed output");
        Render(quick, "12-quick-rewrite-fixture.png");
        Click(Named<Button>(quick, "Paste to replace"));
        Check(clipboard.Writes.Count == 1 && clipboardMessage.Text.Contains("Use Copy", StringComparison.Ordinal),
            "An unverifiable target offers Copy without changing the clipboard");

        // Error state verification
        model.SetMode(new MockRewriteService(new MockRewriteOptions { Delay = TimeSpan.Zero, SimulateFailure = true }), true);
        await model.RewriteAsync();
        Check(model.State == RewriteState.Error, "Floating assistant enters error state on failure");
        Render(quick, "18-floating-assistant-error.png");
        model.SetMode(new MockRewriteService(new MockRewriteOptions { Delay = TimeSpan.Zero, SimulateFailure = false }), true);

        model.SelectedLanguage = "Spanish";
        Click(Named<Button>(quick, "Rewrite selection"));
        await Until(() => model.State == RewriteState.Success);
        Check(model.OutputText.Contains("[Spanish]"), "Language selection triggers translated rewrite in mock mode");

        Named<TextBox>(quick, "Quick draft").Text = "updated fixture";
        await Drain();
        Check(!Named<Button>(quick, "Paste to replace").IsEnabled, "Editing a quick draft invalidates the previous replacement");
        Check(clipboardMessage.Text == clipboardHint,
            "Editing a quick draft clears the old clipboard handoff message");
        await quick.CloseForShutdownAsync();

        var empty = new QuickRewriteWindow(new RewriteViewModel(null, clipboard),
            new SelectionCaptureResult(SelectionCaptureStatus.Protected), () => { });
        empty.Show();
        await Drain();
        Check(Named<TextBox>(empty, "Quick draft").Text.Length == 0, "Protected input opens an empty quick editor");
        await empty.CloseForShutdownAsync();
    }

    private static void CheckPhase1ViewModelsAndFocus()
    {
        foreach (var state in Enum.GetValues<VoiceState>())
        {
            var expectedPrevent = state != VoiceState.Preview;
            Check(VoiceDictationWindow.ShouldPreventActivation(state) == expectedPrevent,
                $"Dictation overlay activation policy for {state} is {(expectedPrevent ? "no-activate" : "activatable")}");
        }

        var shellWithShortcut = new FluentSend.Desktop.ViewModels.MainShellViewModel(
            SelectionShortcut.Parse("Ctrl+Shift+Space"), new VoiceDesktopOptions(SelectionShortcut.Parse("Ctrl+Shift+F9"), false, false));
        Check(shellWithShortcut.QuickRewriteButtonText() == "Quick Rewrite (Ctrl+Shift+Space)",
            "Shell shortcut label reflects configured SelectionShortcut");
        Check(shellWithShortcut.BackgroundCardDescription("Ctrl+Shift+F2").Contains("Ctrl+Shift+F2", StringComparison.Ordinal),
            "Shell background card reflects active fallback shortcut");

        var settingsVm = new FluentSend.Desktop.ViewModels.SettingsViewModel(
            new BackendSettings(new Uri("https://backend.test"), null),
            SelectionShortcut.Parse("Ctrl+Shift+Space"),
            new VoiceDesktopOptions(SelectionShortcut.Parse("Ctrl+Shift+F9"), false, false));
        Check(settingsVm.FormatVoiceShortcutStatus(null).Contains("Could not register", StringComparison.Ordinal),
            "Settings reports unregistered voice shortcut clearly");

        Check(FluentSend.Desktop.ViewModels.AccountViewModel.HeadingFor(WindowsSessionStatus.RePairRequired, true, true) == "Disconnected",
            "AccountViewModel prioritizes Disconnected state over checking label");
        Check(FluentSend.Desktop.ViewModels.AccountViewModel.CreditsLabel(42) == "Shared credits remaining at last request: 42",
            "AccountViewModel formats shared credits consistently");
    }

    private static void CheckUserSettingsAndStartupApproval()
    {
        var directory = Directory.CreateTempSubdirectory("FluentSend-settings-");
        try
        {
            var store = new UserSettingsStore(directory.FullName, migrateRegistry: false);
            Check(store.Load() == UserSettings.Default, "Missing settings.json falls back to defaults");

            var savedPrefs = new BackgroundPreferences(CloseToTray: false, MinimizeToTray: true, ShowRestingBar: false);
            savedPrefs.Save(store);
            var placement = new FloatingVoiceBarLocation(FloatingVoiceBarDock.Bottom, @"\\.\DISPLAY1", 0.25, 0.75);
            placement.Save(store);

            var reloadedPrefs = BackgroundPreferences.Load(store);
            var reloadedPlacement = FloatingVoiceBarLocation.Load(store);
            Check(reloadedPrefs == savedPrefs && reloadedPlacement == placement,
                "UserSettingsStore persists background and floating bar settings atomically");

            File.WriteAllText(store.FilePath, "{not valid json");
            Check(store.Load() == UserSettings.Default, "Corrupt settings.json safely falls back to defaults");
        }
        finally
        {
            foreach (var file in directory.EnumerateFiles()) file.Delete();
            directory.Delete();
        }

        Check(WindowsStartupService.IsApprovedFlag(null), "Missing StartupApproved bytes default to enabled");
        Check(WindowsStartupService.IsApprovedFlag([0x02, 0x00, 0x00, 0x00]), "StartupApproved 0x02 reports enabled");
        Check(WindowsStartupService.IsApprovedFlag([0x06, 0x00, 0x00, 0x00]), "StartupApproved 0x06 reports enabled");
        Check(!WindowsStartupService.IsApprovedFlag([0x03, 0x00, 0x00, 0x00]), "StartupApproved 0x03 reports disabled");
        Check(!WindowsStartupService.IsApprovedFlag([0x01, 0x00, 0x00, 0x00]), "StartupApproved 0x01 reports disabled");
    }

    private static void CheckProtectedCredentials()
    {
        var directory = Directory.CreateTempSubdirectory("FluentSend-session-");
        var backend = new Uri("https://backend.test");
        var credential = new RefreshCredential("win-00000000000000000000000000000001", "refresh-fixture-original");
        try
        {
            using (var store = new WindowsCredentialStore(backend, directory.FullName))
            {
                store.Save(credential);
                var encrypted = File.ReadAllBytes(Directory.GetFiles(directory.FullName, "*.bin").Single());
                Check(encrypted.AsSpan().IndexOf(Encoding.UTF8.GetBytes(credential.RefreshToken)) < 0,
                    "The refresh credential is encrypted on disk");
            }
            using (var otherBackend = new WindowsCredentialStore(new Uri("https://other.test"), directory.FullName))
                Check(otherBackend.Load() is null, "Credentials are isolated by backend");
            using (var reopened = new WindowsCredentialStore(backend, directory.FullName))
            {
                Check(reopened.Load() == credential, "DPAPI refresh credential survives reopening the store");
                var rotated = credential with { RefreshToken = "refresh-fixture-rotated" };
                reopened.Save(rotated);
                Check(reopened.Load() == rotated, "Credential rotation replaces the saved refresh credential");
                reopened.Clear();
                Check(reopened.Load() is null, "Clearing the credential removes it from disk");
            }
        }
        finally
        {
            foreach (var file in directory.EnumerateFiles()) file.Delete();
            directory.Delete();
        }
    }

    private sealed class PairingBackend : HttpMessageHandler
    {
        public int Creates { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Creates == 3 && request.Method == HttpMethod.Get)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    Content = JsonContent.Create(new { detail = new { error = "ps_fixture", message = "private fixture draft" } })
                });
            Check(request.Method == HttpMethod.Post && request.RequestUri?.AbsolutePath == "/api/v1/pairing/sessions",
                "Pairing starts with the create route");
            var id = Guid.NewGuid();
            Creates++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = JsonContent.Create(new
                {
                    pairing_id = id.ToString(),
                    pairing_secret = "ps_fixture",
                    qr_payload = $"voxora://pair?v=1&pid={id}&code=pa_fixture",
                    confirmation_code = "012345",
                    expires_at = DateTimeOffset.UtcNow.AddSeconds(Creates == 3 ? 4 : 2).ToString("O"),
                    poll_interval_seconds = Creates == 3 ? 1 : 5
                })
            });
        }
    }

    private sealed class EmptyCredentialStore : IRefreshCredentialStore
    {
        public RefreshCredential? Load() => null;
        public void Save(RefreshCredential credential) => throw new InvalidOperationException("Unexpected session exchange.");
        public void Clear() => throw new InvalidOperationException("Unexpected credential removal.");
    }

    private static T Named<T>(DependencyObject root, string name) where T : DependencyObject
        => Descendants<T>(root).Single(item => AutomationProperties.GetName(item) == name);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T found) yield return found;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var item in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return item;
    }
    private static void Click(Button button)
    {
        Check(button.IsEnabled, $"Action enabled: {AutomationProperties.GetName(button)} {button.Content as string}");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + message);
        _checks++;
        Console.WriteLine("PASS: " + message);
    }
    private static async Task Until(Func<bool> condition)
    {
        var timeout = Stopwatch.StartNew();
        while (!condition())
        {
            if (timeout.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("UI operation did not complete");
            await Task.Delay(15);
        }
    }
    private static async Task Drain() => await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Render(Window window, string name)
    {
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(_output, name));
        encoder.Save(stream);
    }
    private sealed class RecordingClipboard : IClipboardService
    {
        public List<string> Writes { get; } = [];
        public void SetText(string text) => Writes.Add(text);
    }
    private sealed class BindingErrors : TraceListener
    {
        public List<string> Errors { get; } = [];
        public override void Write(string? message) { if (message is not null) Errors.Add(message); }
        public override void WriteLine(string? message) { if (message is not null) Errors.Add(message); }
    }
}
