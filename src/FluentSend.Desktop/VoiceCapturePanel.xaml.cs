using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FluentSend.Core.Presentation;
using FluentSend.Core.Rewrite;
using FluentSend.Core.Voice;

namespace FluentSend.Desktop;

public partial class VoiceCapturePanel : UserControl
{
    private readonly DispatcherTimer _timer;
    private VoiceSession? _session;
    private Task? _pending;
    private bool _mouseHeld;
    private bool _spaceHeld;
    private bool _accuracyEnabled;
    private string _observedRaw = "";

    public VoiceCapturePanel()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => _session?.UpdateElapsed();
    }

    internal void Configure(IMicrophoneCapture microphone, IClipboardService clipboard, ISpeechTranscriptionClient? client,
        IRewriteService? polish, bool stopToTranscribe = false, bool accuracyQa = false, bool compact = false)
    {
        _session = new(microphone, client, clipboard, polish, transcribeOnStop: stopToTranscribe);
        _accuracyEnabled = accuracyQa;
        if (_accuracyEnabled) _session.PropertyChanged += (_, _) => UpdateAccuracy();
        if (compact)
        {
            HoldButton.Visibility = Visibility.Collapsed;
            StartButton.Visibility = Visibility.Collapsed;
            PolishButton.Visibility = Visibility.Collapsed;
        }
        LanguageChoice.ItemsSource = Enum.GetValues<VoiceLanguage>();
        DataContext = _session;
        if (IsVisible) _session.RefreshInput();
    }

    internal VoiceSession? Session => _session;
    internal bool IsBusy => _pending is not null;
    internal void SetLiveAvailable(bool available) => _session?.SetLiveAvailable(available);

    private void UpdateAccuracy()
    {
        if (!_accuracyEnabled || _session is null || _observedRaw == _session.RawTranscript) return;
        _observedRaw = _session.RawTranscript;
        if (_observedRaw.Length == 0)
        {
            AccuracyQa.Clear();
            AccuracyQa.Visibility = Visibility.Collapsed;
        }
        else
        {
            AccuracyQa.SetTranscript(_observedRaw);
            AccuracyQa.Visibility = Visibility.Visible;
        }
    }

    internal void CancelRecording()
    {
        _session?.CancelRecording();
        ResetHold();
    }

    internal Task CancelAndDrainAsync()
    {
        if (_session is not { } session) return Task.CompletedTask;
        session.Cancel();
        ResetHold();
        AccuracyQa.Clear();
        AccuracyQa.Visibility = Visibility.Collapsed;
        return _pending ?? Task.CompletedTask;
    }

    private void Visibility_Changed(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible) _session?.RefreshInput();
        else _ = CancelAndDrainAsync();
    }

    private void Panel_Unloaded(object sender, RoutedEventArgs e) => _ = CancelAndDrainAsync();

    internal async Task BeginRecordingAsync()
    {
        if (_pending is not null || _session is not { CanStart: true } session ||
            !IsVisible || Window.GetWindow(this)?.IsActive != true)
            return;
        _timer.Start();
        try { await TrackAsync(session.RecordAsync); }
        finally { _timer.Stop(); }
    }

    private async Task TrackAsync(Func<Task> start)
    {
        if (_pending is not null) return;
        var pending = start();
        _pending = pending;
        try { await pending; }
        finally { _pending = null; }
    }

    private async void Start_Click(object sender, RoutedEventArgs e) => await BeginRecordingAsync();
    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        _session?.Stop();
        ResetHold();
    }

    internal bool StopFromShortcut()
    {
        if (_session?.CanStop != true) return false;
        _session.Stop();
        return true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _ = CancelAndDrainAsync();
    private void Copy_Click(object sender, RoutedEventArgs e) => _session?.CopyTranscript();
    private async void Transcribe_Click(object sender, RoutedEventArgs e)
    {
        if (_session is { } session) await TrackAsync(session.TranscribeAsync);
    }

    private async void Polish_Click(object sender, RoutedEventArgs e)
    {
        if (_session is { } session) await TrackAsync(session.PolishAsync);
    }

    private async void Hold_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_session?.CanStart != true) return;
        HoldButton.Focus();
        if (!HoldButton.CaptureMouse()) return;
        _mouseHeld = true;
        await BeginRecordingAsync();
    }

    private void Hold_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_mouseHeld) return;
        e.Handled = true;
        Stop_Click(sender, e);
    }

    private void Hold_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_mouseHeld) _ = CancelAndDrainAsync();
    }

    private async void Hold_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space) return;
        e.Handled = true;
        if (e.IsRepeat || _session?.CanStart != true) return;
        _spaceHeld = true;
        await BeginRecordingAsync();
    }

    private void Hold_KeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || !_spaceHeld) return;
        e.Handled = true;
        Stop_Click(sender, e);
    }

    private void Hold_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_spaceHeld) _ = CancelAndDrainAsync();
    }

    private void ResetHold()
    {
        _mouseHeld = false;
        _spaceHeld = false;
        if (HoldButton?.IsMouseCaptured == true) HoldButton.ReleaseMouseCapture();
    }
}
