using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using FluentSend.Core.Presentation;
using FluentSend.Core.Voice;
using FluentSend.Desktop.Services;

namespace FluentSend.Desktop;

public partial class VoiceDictationWindow : Window
{
    private readonly WindowsSelectionCapture _targetCapture;
    private readonly SelectionCaptureResult _target;
    private readonly VoiceSession _session;
    private readonly nint _originalForeground;
    private readonly bool _verifiedTarget;
    private readonly bool _accuracyEnabled;
    private readonly DispatcherTimer _meter = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly Rectangle[] _bars = new Rectangle[VoiceSession.WaveformBarCount];
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? _insertCancellation;
    private Task<PasteResult>? _insertion;
    private Task? _pending;
    private string _observedRaw = "";
    private string _observedElapsed = "";
    private string? _insertNotice;
    private bool _liveAvailable;
    private bool _disconnected;
    private bool _focusChanged;
    private bool _allowInsert;
    private bool _closing;
    private bool _readyToClose;
    private bool _isClosed;
    private HwndSource? _hwndSource;

    internal VoiceDictationWindow(WindowsSelectionCapture targetCapture, SelectionCaptureResult target,
        IMicrophoneCapture microphone, ISpeechTranscriptionClient? client, IClipboardService clipboard,
        VoiceDesktopOptions options, bool liveAvailable, FloatingVoiceBarPlacement? placement = null,
        nint originalForeground = 0)
    {
        _targetCapture = targetCapture;
        _target = target;
        _originalForeground = originalForeground;
        _allowInsert = WindowsSelectionCapture.CanAttemptInsertion(target, DateTimeOffset.UtcNow);
        _verifiedTarget = target.Status is SelectionCaptureStatus.Caret or SelectionCaptureStatus.CopyOnly;
        _accuracyEnabled = options.EnableAccuracyQa;
        _liveAvailable = liveAvailable;
        _session = new(microphone, client, clipboard, transcribeOnStop: options.StopToTranscribe);
        InitializeComponent();
        DataContext = _session;
        LanguageChoice.ItemsSource = Enum.GetValues<VoiceLanguage>();
        var brush = (Brush)FindResource("AccentCyanBrush");
        for (var index = 0; index < _bars.Length; index++)
        {
            var bar = new Rectangle { Fill = brush, Height = 2, RadiusX = 1.5, RadiusY = 1.5,
                Margin = new Thickness(1, 0, 1, 0), VerticalAlignment = VerticalAlignment.Center };
            _bars[index] = bar;
            Waveform.Children.Add(bar);
        }
        if (placement is not null)
        {
            placement.Attach(this, originalForeground);
            placement.AttachDragHandle(this, DragGrip);
        }
        else
        {
            DragGrip.Visibility = Visibility.Collapsed;
        }

        _meter.Tick += UpdateMeter;
        _session.PropertyChanged += SessionChanged;
        _session.SetLiveAvailable(liveAvailable);
        RefreshBar();
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            _hwndSource = HwndSource.FromHwnd(handle);
            _hwndSource?.AddHook(PreserveEditorFocus);
        };
        Closed += (_, _) =>
        {
            _isClosed = true;
            _meter.Stop();
            _meter.Tick -= UpdateMeter;
            _session.PropertyChanged -= SessionChanged;
            if (_hwndSource is { IsDisposed: false } source)
                source.RemoveHook(PreserveEditorFocus);
            _hwndSource = null;
            AccuracyQa.Clear();
            _closed.TrySetResult();
        };
    }

    internal static bool ShouldPreventActivation(VoiceState state) => state != VoiceState.Preview;

    private nint PreserveEditorFocus(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0021 || !ShouldPreventActivation(_session.State)) return 0; // WM_MOUSEACTIVATE
        handled = true;
        return 3; // MA_NOACTIVATE: keep focus on the user's editor during capture/recording/processing.
    }

    internal VoiceSession Session => _session;
    internal bool CanReplaceWithNewTake => !_closing && _pending is null && _insertion is null &&
        _session.State is (VoiceState.Idle or VoiceState.Cancelled or VoiceState.Error);

    internal Task BeginAsync()
    {
        if (!_verifiedTarget || !_liveAvailable || !IsVisible) return Task.CompletedTask;
        if (_originalForeground != 0 && GetForegroundWindow() != _originalForeground)
        {
            _focusChanged = true;
            RefreshBar();
            return Task.CompletedTask;
        }

        return RunAsync(_session.RecordAsync);
    }

    internal void ShortcutInvoked()
    {
        if (_closing || _insertion is not null) return;
        if (_session.CanStop) _session.Stop();
        else if (_session.State != VoiceState.Processing) Activate();
    }

    internal void SetLiveAvailable(bool available)
    {
        _liveAvailable = available;
        if (!available) _session.CancelRecording();
        _session.SetLiveAvailable(available);
        RefreshBar();
    }

    internal void ShowDisconnected()
    {
        _disconnected = true;
        SetLiveAvailable(false);
    }

    internal Task CloseForShutdownAsync()
    {
        if (!_closing && !_closed.Task.IsCompleted) Close();
        return _closed.Task;
    }

    private async Task RunAsync(Func<Task> operation)
    {
        if (_pending is not null || _closing) return;
        var pending = operation();
        _pending = pending;
        try { await pending; }
        finally { _pending = null; }
    }

    private void SessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isClosed) return;
        if (string.IsNullOrEmpty(e.PropertyName)) RefreshBar();
    }

    private void RefreshBar()
    {
        if (_isClosed) return;
        var state = _session.State;
        var opening = state is VoiceState.Starting or VoiceState.Recording;
        var preview = state == VoiceState.Preview;
        var submitting = state == VoiceState.Processing;
        StateTitle.Text = state switch
        {
            VoiceState.Starting => "Opening microphone",
            VoiceState.Recording => "Recording",
            VoiceState.Stopping => "Finishing recording",
            VoiceState.Captured => "Ready to transcribe",
            VoiceState.Processing => "Transcribing",
            VoiceState.Preview => "Review transcript",
            VoiceState.Error => "Dictation needs attention",
            VoiceState.Cancelled => "Dictation cancelled",
            _ when _verifiedTarget && _liveAvailable && !_focusChanged => "FluentSend dictation",
            _ => "Dictation unavailable"
        };

        TargetMessage.Text = _insertNotice ?? (state == VoiceState.Error ? _session.Message : _disconnected
            ? "Windows session disconnected. Open Account to pair again."
            : !_liveAvailable && !preview
                ? "Pair this PC and turn off local mock mode to dictate."
                : !_verifiedTarget
                    ? _target.Status == SelectionCaptureStatus.Protected
                        ? "Dictation is blocked in this protected field."
                        : "Focus an editable text field, then use the dictation shortcut again."
                    : _focusChanged ? "Focus changed. Return to your editor and use the shortcut again."
                    : preview && !_allowInsert && _session.Message.StartsWith("Transcript ready", StringComparison.Ordinal)
                        ? "Copy and paste into your editor."
                        : state is VoiceState.Idle or VoiceState.Recording or VoiceState.Processing
                            ? "" : _session.Message);
        TargetMessage.Visibility = Visible(TargetMessage.Text.Length > 0);

        BrandMark.Visibility = Visible(!_session.IsRecording);
        MeterRow.Visibility = Visible(_session.IsRecording);
        StopButton.Visibility = Visible(opening && _session.CanStop);
        ProcessingBar.Visibility = Visible(submitting);
        ProcessingBar.IsIndeterminate = submitting;
        CaptureActions.Visibility = Visible(opening || state == VoiceState.Captured);
        TranscribeButton.Visibility = Visible(state == VoiceState.Captured);
        RetryButton.Visibility = Visible(_verifiedTarget && _liveAvailable && _session.CanRetryRecording);
        ReviewPanel.Visibility = Visible(preview);
        InsertButton.Visibility = Visible(_allowInsert);
        InsertButton.IsEnabled = _allowInsert && !_closing && _insertion is null && _session.CanCopy;
        DismissButton.ToolTip = opening || submitting || state == VoiceState.Captured
            ? "Cancel dictation (Esc)" : "Dismiss dictation (Esc)";
        if (opening && !_closing) _meter.Start();
        else _meter.Stop();

        if (_accuracyEnabled && _observedRaw != _session.RawTranscript)
        {
            _observedRaw = _session.RawTranscript;
            if (_observedRaw.Length == 0) AccuracyQa.Clear();
            else AccuracyQa.SetTranscript(_observedRaw);
            AccuracyRegion.Visibility = Visible(_observedRaw.Length > 0 && preview);
        }
    }

    private static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    private void UpdateMeter(object? sender, EventArgs e)
    {
        if (_isClosed || _closing) return;
        if (_originalForeground != 0 && _session.CanStop)
        {
            var foreground = GetForegroundWindow();
            if (foreground != _originalForeground && foreground != new WindowInteropHelper(this).Handle)
            {
                _session.CancelRecording();
                return;
            }
        }
        if (!_session.IsRecording) return;
        var elapsed = _session.Elapsed;
        if (elapsed != _observedElapsed)
        {
            _observedElapsed = elapsed;
            _session.UpdateElapsed();
        }
        Span<float> peaks = stackalloc float[VoiceSession.WaveformBarCount];
        _session.CopyWaveformLevels(peaks);
        for (var index = 0; index < peaks.Length; index++)
            _bars[index].Height = 2 + Math.Sqrt(Math.Clamp(peaks[index], 0f, 1f)) * 19;
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _session.Stop();
    private void Dismiss_Click(object sender, RoutedEventArgs e) => Close();
    private void Copy_Click(object sender, RoutedEventArgs e) => _session.CopyTranscript();
    private async void Transcribe_Click(object sender, RoutedEventArgs e) => await RunAsync(_session.TranscribeAsync);
    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (_verifiedTarget && _liveAvailable) await RunAsync(_session.RetryRecordingAsync);
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || LanguageChoice.IsDropDownOpen) return;
        e.Handled = true;
        Close();
    }

    private async void Insert_Click(object sender, RoutedEventArgs e)
    {
        if (!_allowInsert || _closing || _insertion is not null || !_session.CanCopy) return;
        using var stop = new CancellationTokenSource();
        _insertCancellation = stop;
        ReviewPanel.IsEnabled = false;
        try
        {
            _insertion = _targetCapture.InsertAtCaretAsync(_target, _session.Transcript,
                new WindowInteropHelper(this).Handle, stop.Token);
            var result = await _insertion;
            if (stop.IsCancellationRequested) return;
            if (result.Sent && result.ClipboardRestored)
            {
                Close();
                return;
            }
            _allowInsert = false;
            _insertNotice = result.Sent
                ? "Paste was sent. Check the clipboard before using it."
                : "FluentSend couldn’t insert safely here. Use Copy and paste manually.";
        }
        finally
        {
            _insertion = null;
            _insertCancellation = null;
            if (!_closing && !_isClosed)
            {
                ReviewPanel.IsEnabled = true;
                RefreshBar();
            }
        }
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_readyToClose) return;
        if (_closing) { e.Cancel = true; return; }
        _closing = true;
        _meter.Stop();
        _session.Cancel();
        _insertCancellation?.Cancel();
        var pending = Task.WhenAll(_pending ?? Task.CompletedTask, _insertion ?? Task.CompletedTask);
        if (pending.IsCompleted) return;
        e.Cancel = true;
        IsEnabled = false;
        await pending;
        _readyToClose = true;
        Close();
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();
}
