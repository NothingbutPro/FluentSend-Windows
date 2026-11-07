using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using FluentSend.Core.Presentation;
using FluentSend.Core.Voice;
using FluentSend.Desktop.Services;

namespace FluentSend.Desktop;

public partial class VoiceDictationWindow : Window
{
    private readonly WindowsSelectionCapture _targetCapture;
    private readonly SelectionCaptureResult _target;
    private readonly VoiceSession _session;
    private readonly bool _canRecord;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? _insertCancellation;
    private Task<PasteResult>? _insertion;
    private bool _allowInsert;
    private bool _closing;
    private bool _readyToClose;

    internal VoiceDictationWindow(WindowsSelectionCapture targetCapture, SelectionCaptureResult target,
        IMicrophoneCapture microphone, ISpeechTranscriptionClient? client, IClipboardService clipboard,
        VoiceDesktopOptions options, bool liveAvailable)
    {
        _targetCapture = targetCapture;
        _target = target;
        _allowInsert = WindowsSelectionCapture.CanAttemptInsertion(target, DateTimeOffset.UtcNow);
        _canRecord = liveAvailable && target.Status is (SelectionCaptureStatus.Caret or SelectionCaptureStatus.CopyOnly);
        InitializeComponent();
        CapturePanel.Configure(microphone, clipboard, client, polish: null, stopToTranscribe: options.StopToTranscribe,
            accuracyQa: options.EnableAccuracyQa, compact: true);
        _session = CapturePanel.Session!;
        CapturePanel.SetLiveAvailable(liveAvailable);
        CapturePanel.Visibility = _canRecord ? Visibility.Visible : Visibility.Collapsed;
        InsertButton.Visibility = _allowInsert && _canRecord ? Visibility.Visible : Visibility.Collapsed;
        TargetMessage.Text = !liveAvailable ? "Pair this PC and turn off local mock mode before starting dictation."
            : !_canRecord ? "Focus a verified editable text field before starting dictation. Protected and unverified fields are blocked."
            : !_allowInsert ? "This editor will use Copy. Press the shortcut again or select Stop to finish."
            : "Press the shortcut again or select Stop to finish. Review the transcript before inserting.";
        _session.PropertyChanged += SessionChanged;
        Closed += (_, _) =>
        {
            _session.PropertyChanged -= SessionChanged;
            _closed.TrySetResult();
        };
    }

    internal Task BeginAsync() => _canRecord ? CapturePanel.BeginRecordingAsync() : Task.CompletedTask;

    internal void ShortcutInvoked()
    {
        if (_closing || _insertion is not null) return;
        if (!CapturePanel.StopFromShortcut()) Activate();
    }

    internal void SetLiveAvailable(bool available) => CapturePanel.SetLiveAvailable(available);

    internal Task CloseForShutdownAsync()
    {
        if (!_closing && !_closed.Task.IsCompleted) Close();
        return _closed.Task;
    }

    private void SessionChanged(object? sender, PropertyChangedEventArgs e)
        => InsertButton.IsEnabled = _allowInsert && !_closing && _insertion is null && _session.CanCopy;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Window_Deactivated(object? sender, EventArgs e) => CapturePanel.CancelRecording();

    private async void Insert_Click(object sender, RoutedEventArgs e)
    {
        if (!_allowInsert || _closing || _insertion is not null || !_session.CanCopy) return;
        using var stop = new CancellationTokenSource();
        _insertCancellation = stop;
        InsertButton.IsEnabled = false;
        CapturePanel.IsEnabled = false;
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
            TargetMessage.Text = result.Sent
                ? "Paste was sent. Check the clipboard before using it."
                : "Voxora couldn’t insert safely here. Use Copy preview and paste manually.";
        }
        finally
        {
            _insertion = null;
            _insertCancellation = null;
            if (!_closing) CapturePanel.IsEnabled = true;
            SessionChanged(null, new(null));
        }
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_readyToClose) return;
        if (_closing) { e.Cancel = true; return; }
        _closing = true;
        _insertCancellation?.Cancel();
        var pending = Task.WhenAll(CapturePanel.CancelAndDrainAsync(), _insertion ?? Task.CompletedTask);
        if (pending.IsCompleted) return;
        e.Cancel = true;
        IsEnabled = false;
        await pending;
        _readyToClose = true;
        Close();
    }
}
