using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FluentSend.Core.Presentation;
using FluentSend.Core.Voice;
using FluentSend.Core.Authentication;

namespace FluentSend.Desktop;

public partial class VoiceCapturePanel : UserControl
{
    private readonly DispatcherTimer _timer;
    private VoiceSession? _session;
    private Task? _pending;
    private bool _mouseHeld;
    private bool _spaceHeld;

    public VoiceCapturePanel()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => _session?.UpdateElapsed();
    }

    internal void Configure(IMicrophoneCapture microphone, IClipboardService clipboard, WindowsSessionClient? client)
    {
        _session = new(microphone, client, clipboard, client);
        LanguageChoice.ItemsSource = Enum.GetValues<VoiceLanguage>();
        DataContext = _session;
        if (IsVisible) _session.RefreshInput();
    }

    internal void SetLiveAvailable(bool available) => _session?.SetLiveAvailable(available);

    internal void CancelRecording()
    {
        _session?.CancelRecording();
        ResetHold();
    }

    internal Task CancelAndDrainAsync()
    {
        _session?.Cancel();
        ResetHold();
        return _pending ?? Task.CompletedTask;
    }

    private void Visibility_Changed(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible) _session?.RefreshInput();
        else _ = CancelAndDrainAsync();
    }

    private void Panel_Unloaded(object sender, RoutedEventArgs e) => _ = CancelAndDrainAsync();

    private async void BeginRecording()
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

    private void Start_Click(object sender, RoutedEventArgs e) => BeginRecording();
    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        _session?.Stop();
        ResetHold();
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

    private void Hold_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_session?.CanStart != true) return;
        HoldButton.Focus();
        if (!HoldButton.CaptureMouse()) return;
        _mouseHeld = true;
        BeginRecording();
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

    private void Hold_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space) return;
        e.Handled = true;
        if (e.IsRepeat || _session?.CanStart != true) return;
        _spaceHeld = true;
        BeginRecording();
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
