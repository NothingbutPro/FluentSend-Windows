using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FluentSend.Core.Authentication;
using FluentSend.Core.Configuration;
using FluentSend.Core.Presentation;
using FluentSend.Core.Rewrite;
using FluentSend.Desktop.Services;
using QRCoder;

namespace FluentSend.Desktop;

public partial class MainWindow : Window
{
    private static readonly int WmShowApp = RegisterWindowMessage("Voxora_ShowApp_SingleInstance");

    private readonly RewriteViewModel _model;
    private readonly MockRewriteOptions _mock;
    private readonly IRewriteService _mockService;
    private readonly WindowsSessionClient? _session;
    private readonly IClipboardService _clipboard;
    private readonly SelectionShortcut? _selectionShortcut;
    private readonly VoiceDesktopOptions? _voiceOptions;
    private readonly WindowsMicrophoneCapture _microphone = new();
    private readonly WindowsSelectionCapture _selectionCapture = new();
    private readonly WindowsSelectionCapture _voiceTargetCapture = new();
    private GlobalSelectionShortcut? _hotkey;
    private GlobalSelectionShortcut? _voiceHotkey;
    private QuickRewriteWindow? _quickRewrite;
    private VoiceDictationWindow? _floatingVoice;
    private SystemTrayManager? _tray;
    private CancellationTokenSource? _selectionCancellation;
    private CancellationTokenSource? _voiceStartCancellation;
    private bool _selectionClosing;
    private CancellationTokenSource? _pairing;
    private Task? _pairingTask;
    private readonly HashSet<Task> _rewriteTasks = [];
    private bool _exchanging;
    private bool _finishingClose;
    private bool _waitingToClose;
    private bool _sessionSaved;
    private bool _minimizeToTray = true;

    internal MainWindow(RewriteViewModel model, MockRewriteOptions mock, BackendSettings settings,
        WindowsSessionClient? session, IClipboardService clipboard, SelectionShortcut? selectionShortcut = null,
        string? sessionError = null, VoiceDesktopOptions? voiceOptions = null)
    {
        _model = model;
        _mock = mock;
        _mockService = new MockRewriteService(mock);
        _session = session;
        _clipboard = clipboard;
        _selectionShortcut = selectionShortcut;
        _voiceOptions = voiceOptions;
        InitializeComponent();
        DataContext = model;
        VoiceCapture.Configure(_microphone, clipboard, session, session, voiceOptions?.StopToTranscribe == true,
            voiceOptions?.EnableAccuracyQa == true);
        Deactivated += (_, _) => VoiceCapture.CancelRecording();
        PairingReason.Text = sessionError ?? (session switch
        {
            null => "Configure the backend URL in Settings before pairing.",
            { HasSession: true } => "This PC is paired. Live rewrites use your account’s shared credits.",
            _ => "Scan from the signed-in Voxora app on your primary Android device."
        });
        BackendUrlBox.Text = settings.DevelopmentUrl?.AbsoluteUri ?? "Not configured";
        ConfigurationMessage.Text = settings.Error ?? "Pairing and live rewriting use this backend.";
        if (settings.Error is not null) ConfigurationMessage.Foreground = (Brush)FindResource("Error");
        SelectionStatus.Text = "Global shortcut unavailable. Use Quick rewrite to open a draft and paste manually.";

        StartupCheck.IsChecked = WindowsStartupService.IsStartupEnabled();
        MinimizeToTrayCheck.IsChecked = _minimizeToTray;

        Closed += (_, _) =>
        {
            _hotkey?.Dispose();
            _voiceHotkey?.Dispose();
            _tray?.Dispose();
        };

        if (_session is not null)
        {
            _session.StateChanged += UpdateSessionControls;
            _session.RequestFailed += ShowPairingDiagnostic;
        }
        UpdateSessionControls();
        SelectPage(RewritePage, RewriteNav);
    }

    public RewriteViewModel ViewModel => _model;

    private async void Rewrite_Click(object sender, RoutedEventArgs e)
    {
        var task = _model.RewriteAsync();
        _rewriteTasks.Add(task);
        try { await task; }
        finally { _rewriteTasks.Remove(task); }
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) => _model.Cancel();
    private void Copy_Click(object sender, RoutedEventArgs e) => _model.Copy();
    private void Clear_Click(object sender, RoutedEventArgs e) { _model.Clear(); InputBox.Focus(); }
    private void Sample_Click(object sender, RoutedEventArgs e)
    {
        _model.InputText = "hey, can you send the updated draft before our meeting? thanks for taking a look.";
        SelectPage(RewritePage, RewriteNav);
        InputBox.Focus();
    }

    private void HomeNav_Click(object sender, RoutedEventArgs e) => SelectPage(HomePage, HomeNav);
    private void RewriteNav_Click(object sender, RoutedEventArgs e) => SelectPage(RewritePage, RewriteNav);
    private void VoiceNav_Click(object sender, RoutedEventArgs e) => SelectPage(VoicePage, VoiceNav);
    private void PairNav_Click(object sender, RoutedEventArgs e) => SelectPage(PairPage, PairNav);
    private void DevelopmentNav_Click(object sender, RoutedEventArgs e) => SelectPage(DevelopmentPage, DevelopmentNav);

    private void QuickRewrite_Click(object sender, RoutedEventArgs e)
        => OpenQuickRewrite(new(SelectionCaptureStatus.Unsupported));
    private void ErrorSimulation_Changed(object sender, RoutedEventArgs e) => _mock.SimulateFailure = ErrorSimulation.IsChecked == true;
    private void MockMode_Changed(object sender, RoutedEventArgs e) => UpdateSessionControls();

    private void MinimizeToTray_Changed(object sender, RoutedEventArgs e)
    {
        _minimizeToTray = MinimizeToTrayCheck.IsChecked == true;
    }

    private void Startup_Changed(object sender, RoutedEventArgs e)
    {
        WindowsStartupService.SetStartup(StartupCheck.IsChecked == true);
    }

    private void PauseShortcuts_Changed(object sender, RoutedEventArgs e)
    {
        SetShortcutsPaused(PauseShortcutsCheck.IsChecked == true);
    }

    private void SetShortcutsPaused(bool isPaused)
    {
        if (PauseShortcutsCheck.IsChecked != isPaused)
            PauseShortcutsCheck.IsChecked = isPaused;

        if (_hotkey is not null)
            _hotkey.IsPaused = isPaused;
        if (_voiceHotkey is not null)
            _voiceHotkey.IsPaused = isPaused;

        _tray?.UpdatePauseShortcutsText(isPaused);
        UpdateSelectionStatusText();
        UpdateVoiceShortcutStatusText();
    }

    private void UpdateSelectionStatusText()
    {
        if (_hotkey is null || _selectionShortcut is null)
        {
            SelectionStatus.Text = "Global shortcut unavailable. Use Quick rewrite to open a draft and paste manually.";
            return;
        }

        if (_hotkey.IsPaused)
        {
            SelectionStatus.Text = $"Global shortcut paused · {_hotkey.ActiveShortcut?.DisplayName ?? _selectionShortcut.DisplayName}";
            return;
        }

        if (_hotkey.HasCollision)
        {
            SelectionStatus.Text = $"Shortcut conflict on {_hotkey.RequestedShortcut.DisplayName}. Fell back to {_hotkey.ActiveShortcut?.DisplayName}.";
            return;
        }

        if (_hotkey.IsRegistered)
        {
            SelectionStatus.Text = $"Shortcut active · {_hotkey.ActiveShortcut?.DisplayName}";
            return;
        }

        SelectionStatus.Text = $"Could not register {_selectionShortcut.DisplayName}. Use Quick rewrite or configure another shortcut.";
    }

    private void UpdateSessionControls()
    {
        var mockMode = MockMode.IsChecked == true;
        var hasSession = _session?.HasSession == true;
        if (_sessionSaved && !hasSession)
            PairingReason.Text = "The Windows session expired or was revoked. Start pairing again.";
        _sessionSaved = hasSession;
        var rewriteService = mockMode ? _mockService : hasSession ? _session : null;
        _model.SetMode(rewriteService, mockMode);
        _quickRewrite?.Model.SetMode(rewriteService, mockMode);
        VoiceCapture.SetLiveAvailable(hasSession && !mockMode);
        _floatingVoice?.SetLiveAvailable(hasSession && !mockMode);
        PairStart.IsEnabled = _session is not null && !hasSession && _pairing is null;
        PairCancel.IsEnabled = !_exchanging && _pairing is { IsCancellationRequested: false };
        LiveApiStatus.Text = hasSession ? "Windows session saved." : "Pair this PC to use live rewriting.";
        PairingHeading.Text = hasSession ? "Windows session saved" : "Pair this PC";
        SharedCredits.Text = _session?.SharedCreditsRemaining is int credits
            ? $"Shared credits remaining at last request: {credits:N0}" : "";
    }

    private async void PairStart_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || _pairing is not null || _session.HasSession) return;
        using var cancellation = new CancellationTokenSource();
        _pairing = cancellation;
        UpdateSessionControls();
        PairingDiagnostic.Text = "";
        _pairingTask = RunPairingAsync(_session, cancellation.Token);
        await _pairingTask;
        _pairingTask = null;
        _pairing = null;
        _exchanging = false;
        UpdateSessionControls();
    }

    private async Task RunPairingAsync(WindowsSessionClient session, CancellationToken cancellationToken)
    {
        try
        {
            await session.PairAsync(Environment.MachineName, ShowPairing, cancellationToken, ReportPairingProgress);
            PairingReason.Text = "Paired successfully. Live rewrites use your account’s shared credits.";
        }
        catch (OperationCanceledException)
        {
            PairingReason.Text = "Pairing cancelled. Start a new session when you’re ready.";
        }
        catch (WindowsApiException exception)
        {
            PairingReason.Text = exception.Message;
        }
        catch (Exception)
        {
            PairingReason.Text = "Could not complete pairing. Start a new session and try again.";
        }
    }

    private void ReportPairingProgress(PairingProgress progress)
    {
        PairingReason.Text = progress switch
        {
            PairingProgress.Connecting => "Connecting to backend…",
            PairingProgress.WaitingForApproval => "Waiting for Android approval. Scan the QR and compare the confirmation codes.",
            PairingProgress.ConnectionLost => "Connection lost. Reconnecting while this QR is valid…",
            PairingProgress.Approved => "Approved on Android. Saving this PC’s session…",
            _ => ""
        };
        if (progress == PairingProgress.Approved)
        {
            _exchanging = true;
            UpdateSessionControls();
        }
    }

    private void ShowPairingDiagnostic(BackendFailure failure)
    {
        if (!failure.EndpointPath.StartsWith("/api/v1/pairing/sessions", StringComparison.Ordinal)) return;
        var status = failure.HttpStatus is int code ? $"HTTP {code}" : "No HTTP response";
        PairingDiagnostic.Text = $"Last backend error · {failure.Method} {failure.EndpointPath} · {status} · {failure.ErrorCode} · {failure.ElapsedMilliseconds} ms";
    }

    private void PairCancel_Click(object sender, RoutedEventArgs e)
    {
        if (_exchanging) return;
        _pairing?.Cancel();
        ShowPairing(null);
        UpdateSessionControls();
    }

    private void ShowPairing(PairingDisplay? display)
    {
        if (display is null)
        {
            PairingQr.Source = null;
            PairingCode.Text = "";
            PairingExpiry.Text = "";
            QrPanel.Visibility = Visibility.Collapsed;
            return;
        }
        using var data = QRCodeGenerator.GenerateQrCode(display.QrPayload, QRCodeGenerator.ECCLevel.M);
        using var qr = new PngByteQRCode(data);
        using var stream = new MemoryStream(qr.GetGraphic(6));
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        PairingQr.Source = image;
        PairingCode.Text = display.ConfirmationCode;
        PairingExpiry.Text = $"Expires at {display.ExpiresAt.ToLocalTime():T}";
        QrPanel.Visibility = Visibility.Visible;
    }

    private void SelectPage(ScrollViewer page, Button button)
    {
        foreach (var view in new[] { HomePage, RewritePage, VoicePage, PairPage, DevelopmentPage })
            view.Visibility = ReferenceEquals(view, page) ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in new[] { HomeNav, RewriteNav, VoiceNav, PairNav, DevelopmentNav })
        {
            item.Background = ReferenceEquals(item, button) ? (Brush)FindResource("Interactive") : Brushes.Transparent;
            item.Foreground = (Brush)FindResource(ReferenceEquals(item, button) ? "Text" : "Secondary");
        }
    }

    public void RestoreFromTray()
    {
        Show();
        ShowInTaskbar = true;
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Focus();
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
            _ = VoiceCapture.CancelAndDrainAsync();
        if (WindowState == WindowState.Minimized && _minimizeToTray)
        {
            Hide();
            ShowInTaskbar = false;
        }
    }

    private async void SelectionShortcutInvoked(nint foregroundWindow)
    {
        if (_selectionClosing || FocusQuickRewrite() || _selectionCancellation is not null) return;
        using var cancellation = new CancellationTokenSource();
        _selectionCancellation = cancellation;
        try
        {
            var selection = await _selectionCapture.CaptureAsync(foregroundWindow, cancellation.Token);
            if (!cancellation.IsCancellationRequested) OpenQuickRewrite(selection);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally { _selectionCancellation = null; }
    }

    private bool FocusQuickRewrite()
    {
        if (_quickRewrite is null) return false;
        if (_quickRewrite.WindowState == WindowState.Minimized)
            _quickRewrite.WindowState = WindowState.Normal;
        _quickRewrite.Activate();
        return true;
    }

    private void OpenQuickRewrite(SelectionCaptureResult selection)
    {
        if (_selectionClosing || FocusQuickRewrite()) return;
        var window = new QuickRewriteWindow(new RewriteViewModel(null, _clipboard), selection, ShowFullWorkspace);
        _quickRewrite = window;
        window.Closed += (_, _) => _quickRewrite = null;
        UpdateSessionControls();
        window.Show();
        window.Activate();
    }

    private void UpdateVoiceShortcutStatusText()
    {
        var shortcut = _voiceOptions?.Shortcut;
        VoiceShortcutStatus.Text = shortcut is null ? "Voice shortcut disabled or invalid."
            : shortcut == _selectionShortcut ? $"Voice shortcut conflicts with Quick Rewrite · {shortcut.DisplayName}"
            : _voiceHotkey?.IsPaused == true ? $"Voice shortcut paused · {shortcut.DisplayName}"
            : _voiceHotkey?.IsRegistered == true ? $"Voice shortcut active · {shortcut.DisplayName}"
            : $"Could not register the voice shortcut · {shortcut.DisplayName}. Choose a different shortcut.";
    }

    private async void VoiceShortcutInvoked(nint foregroundWindow)
    {
        if (_selectionClosing || _voiceOptions is not { } options) return;
        if (_floatingVoice is { } active) { active.ShortcutInvoked(); return; }
        if (_voiceStartCancellation is not null || VoiceCapture.IsBusy) return;

        using var cancellation = new CancellationTokenSource();
        _voiceStartCancellation = cancellation;
        try
        {
            var live = _session?.HasSession == true && MockMode.IsChecked != true;
            var target = live
                ? await _voiceTargetCapture.CaptureCaretAsync(foregroundWindow, cancellation.Token)
                : new(SelectionCaptureStatus.Unavailable);
            if (cancellation.IsCancellationRequested || _selectionClosing) return;
            live = _session?.HasSession == true && MockMode.IsChecked != true;
            var window = new VoiceDictationWindow(_voiceTargetCapture, target, _microphone, _session, _clipboard, options, live);
            _floatingVoice = window;
            window.Closed += (_, _) => _floatingVoice = null;
            window.Show();
            window.Activate();
            await window.BeginAsync();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally { _voiceStartCancellation = null; }
    }

    private void ShowFullWorkspace()
    {
        RestoreFromTray();
        if (MockMode.IsChecked != true && _session?.HasSession != true)
            SelectPage(PairPage, PairNav);
        else
            SelectPage(RewritePage, RewriteNav);
        Activate();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (EditorsGrid is null) return;
        var compact = ActualWidth < 1060;
        Grid.SetRow(OutputCard, compact ? 2 : 0);
        Grid.SetColumn(OutputCard, compact ? 0 : 2);
        EditorRightColumn.Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        EditorGapColumn.Width = new GridLength(compact ? 0 : 18);
        EditorGapRow.Height = new GridLength(compact ? 18 : 0);
        RailColumn.Width = new GridLength(compact ? 180 : 210);
        RewriteContent.Margin = compact ? new Thickness(24, 26, 24, 28) : new Thickness(34, 30, 34, 28);
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_finishingClose) return;
        if (_waitingToClose)
        {
            e.Cancel = true;
            return;
        }
        _selectionClosing = true;
        _selectionCancellation?.Cancel();
        _voiceStartCancellation?.Cancel();
        var closeQuick = _quickRewrite?.CloseForShutdownAsync() ?? Task.CompletedTask;
        var closeDictation = _floatingVoice?.CloseForShutdownAsync() ?? Task.CompletedTask;
        var stopVoice = VoiceCapture.CancelAndDrainAsync();
        var pending = Task.WhenAll(_rewriteTasks.Append(_pairingTask ?? Task.CompletedTask)
            .Append(closeQuick).Append(closeDictation).Append(stopVoice));
        _model.Cancel();
        _pairing?.Cancel();
        if (pending.IsCompleted) return;
        e.Cancel = true;
        _waitingToClose = true;
        IsEnabled = false;
        ShowPairing(null);
        await pending;
        _finishingClose = true;
        Close();
    }

    private void Content_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (InputEditorRow is null) return;
        var height = e.NewSize.Height < 760 ? 160 : 220;
        InputEditorRow.Height = new GridLength(height);
        OutputEditorRow.Height = new GridLength(height);
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(handle);
        source?.AddHook(WndProc);

        _tray = new SystemTrayManager(
            handle,
            onOpen: RestoreFromTray,
            onQuickRewrite: () => OpenQuickRewrite(new(SelectionCaptureStatus.Unsupported)),
            onSettings: () =>
            {
                RestoreFromTray();
                SelectPage(DevelopmentPage, DevelopmentNav);
            },
            onExit: Close,
            onTogglePauseShortcuts: () => SetShortcutsPaused(_hotkey is not null ? !_hotkey.IsPaused : !(PauseShortcutsCheck.IsChecked == true)));

        if (_selectionShortcut is not null)
        {
            _hotkey = new GlobalSelectionShortcut(handle, _selectionShortcut, SelectionShortcutInvoked);
            UpdateSelectionStatusText();
        }
        if (_voiceOptions?.Shortcut is { } voiceShortcut && voiceShortcut != _selectionShortcut)
            _voiceHotkey = new GlobalSelectionShortcut(handle, voiceShortcut, VoiceShortcutInvoked,
                hotkeyId: GlobalSelectionShortcut.DictationHotkeyId, allowFallback: false);
        UpdateVoiceShortcutStatusText();
        try
        {
            var enabled = 1;
            _ = DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
            _ = ChangeWindowMessageFilterEx(handle, (uint)WmShowApp, 1, IntPtr.Zero);
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == SystemTrayManager.WmTrayCallback)
        {
            _tray?.HandleTrayMessage(lParam);
            handled = true;
            return IntPtr.Zero;
        }
        if (msg == WmShowApp)
        {
            RestoreFromTray();
            handled = true;
            return IntPtr.Zero;
        }
        return IntPtr.Zero;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint msg, uint action, IntPtr pChangeFilterStruct);
}
