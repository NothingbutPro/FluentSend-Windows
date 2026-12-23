using System.ComponentModel;
using FluentSend.Core.Authentication;
using FluentSend.Core.Rewrite;

namespace FluentSend.Core.Presentation;

public interface IClipboardService
{
    // A write-only boundary; called exclusively from the user's Copy action.
    void SetText(string text);
}

public enum RewriteState { Idle, Loading, Success, Error, Cancelled }

public sealed class RewriteViewModel : INotifyPropertyChanged
{
    private IRewriteService? _service;
    private readonly IClipboardService _clipboard;
    private string _inputText = "";
    private RewriteTone _selectedTone;
    private CancellationTokenSource? _pending;
    private long _revision;

    public RewriteViewModel(IRewriteService? service, IClipboardService clipboard)
    {
        _service = service;
        _clipboard = clipboard;
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public IReadOnlyList<RewriteTone> Tones { get; } = Enum.GetValues<RewriteTone>();
    public IReadOnlyList<string> Languages { get; } =
    [
        "Original",
        "Spanish",
        "French",
        "German",
        "Japanese",
        "Chinese",
        "Hindi",
        "Portuguese",
        "Italian"
    ];
    private string _selectedLanguage = "Original";
    public string SelectedLanguage
    {
        get => _selectedLanguage;
        set
        {
            if (_selectedLanguage == value) return;
            _selectedLanguage = string.IsNullOrWhiteSpace(value) ? "Original" : value;
            Invalidate();
        }
    }
    public string InputText
    {
        get => _inputText;
        set
        {
            if (_inputText == value) return;
            _inputText = value ?? "";
            Invalidate();
        }
    }
    public RewriteTone SelectedTone
    {
        get => _selectedTone;
        set
        {
            if (_selectedTone == value) return;
            _selectedTone = value;
            Invalidate();
        }
    }
    public string OutputText { get; private set; } = "";
    public RewriteState State { get; private set; }
    public string Message { get; private set; } = "Ready when you are. Your draft stays on this device.";
    public bool IsBusy => State == RewriteState.Loading;
    public bool IsMockMode { get; private set; } = true;
    public string ModeLabel => IsMockMode ? "MOCK MODE" : "LIVE MODE";
    public string ModeDescription => IsMockMode ? "Local demo. No text is sent to a server."
        : "Live rewrites send your draft to FluentSend and use your account’s shared credits.";
    private int InputLimit => IsMockMode ? RewriteLimits.MaxInputLength : RewriteLimits.LiveMaxInputLength;
    public bool CanRewrite => _service is not null && !IsBusy && !string.IsNullOrWhiteSpace(InputText)
                              && InputText.Length <= InputLimit && Enum.IsDefined(SelectedTone);
    public bool CanCopy => !IsBusy && OutputText.Length > 0;
    public string CharacterCount => $"{InputText.Length:N0} / {InputLimit:N0} characters";
    public string OutputCharacterCount => $"{OutputText.Length:N0} characters";
    public string ToneDescription => SelectedTone switch
    {
        RewriteTone.Professional => "Polished and considered, for work that matters.",
        RewriteTone.Friendly => "Warm and approachable, with a personal touch.",
        RewriteTone.Concise => "Fewer words. Keep the point.",
        _ => "Clear and natural, with your voice intact."
    };

    public void SetMode(IRewriteService? service, bool isMock)
    {
        if (_service == service && IsMockMode == isMock) return;
        var preserveError = IsMockMode == isMock && IsBusy;
        _service = service;
        IsMockMode = isMock;
        if (preserveError)
            Notify();
        else
            Invalidate();
    }

    public async Task RewriteAsync()
    {
        if (IsBusy) return;
        if (!CanRewrite || _service is null)
        {
            State = RewriteState.Error;
            Message = _service is null ? "Pair this PC with your account to use live rewriting."
                : $"Enter between 1 and {InputLimit:N0} characters and choose a tone.";
            Notify(nameof(State), nameof(Message));
            return;
        }
        var revision = ++_revision;
        using var cancellation = new CancellationTokenSource();
        _pending = cancellation;
        var request = new RewriteRequest(InputText, SelectedTone, SelectedLanguage);
        OutputText = "";
        State = RewriteState.Loading;
        Message = IsMockMode ? "Rewriting locally with the mock service…" : "Rewriting with FluentSend…";
        Notify(nameof(OutputText), nameof(OutputCharacterCount), nameof(State), nameof(IsBusy), nameof(CanRewrite), nameof(CanCopy), nameof(Message));
        try
        {
            var result = await _service.RewriteAsync(request, cancellation.Token);
            if (revision != _revision || cancellation.IsCancellationRequested) return;
            if (string.IsNullOrWhiteSpace(result.Text)) throw new InvalidOperationException("Empty result.");
            OutputText = result.Text;
            State = RewriteState.Success;
            Message = result.IsMock ? "Mock rewrite ready. Review it before copying." : "Rewrite ready. Review it before copying.";
        }
        catch (OperationCanceledException)
        {
            if (revision != _revision) return;
            State = RewriteState.Cancelled;
            Message = "Rewrite cancelled. Your draft is safe.";
        }
        catch (WindowsApiException exception)
        {
            if (revision != _revision) return;
            State = RewriteState.Error;
            Message = exception.Message;
        }
        catch (Exception)
        {
            if (revision != _revision) return;
            State = RewriteState.Error;
            Message = IsMockMode
                ? "Rewrite failed. Your draft is safe. If simulating an error, turn it off in Development and try again."
                : "Rewrite failed. Your draft is still here. Try again.";
        }
        finally
        {
            if (ReferenceEquals(_pending, cancellation)) _pending = null;
            if (revision == _revision) Notify();
        }
    }

    public void Cancel()
    {
        if (!IsBusy) return;
        StopPending();
        State = RewriteState.Cancelled;
        Message = "Rewrite cancelled. Your draft is safe.";
        Notify();
    }
    public void Clear()
    {
        _inputText = "";
        Invalidate();
    }
    public bool Copy()
    {
        if (!CanCopy) return false;
        var copied = false;
        try
        {
            _clipboard.SetText(OutputText);
            Message = "Copied to clipboard.";
            copied = true;
        }
        catch (Exception)
        {
            Message = "The clipboard is busy. Your result is safe; try Copy again.";
        }
        Notify(nameof(Message));
        return copied;
    }
    private void Invalidate()
    {
        StopPending();
        OutputText = "";
        State = RewriteState.Idle;
        Message = _service is null ? "Pair this PC with your account to use live rewriting."
            : InputText.Length > InputLimit ? $"Your draft is over {InputLimit:N0} characters. Shorten it to rewrite."
            : "Ready when you are.";
        Notify(nameof(InputText), nameof(SelectedTone), nameof(SelectedLanguage), nameof(ToneDescription),
            nameof(CharacterCount), nameof(OutputText), nameof(OutputCharacterCount),
            nameof(State), nameof(IsBusy), nameof(IsMockMode), nameof(ModeLabel), nameof(ModeDescription),
            nameof(CanRewrite), nameof(CanCopy), nameof(Message));
    }
    private void StopPending()
    {
        ++_revision;
        _pending?.Cancel();
        _pending = null;
    }
    private void Notify(params string[] propertyNames)
    {
        var handler = PropertyChanged;
        if (handler is null) return;
        if (propertyNames.Length == 0)
        {
            handler(this, new PropertyChangedEventArgs(null));
            return;
        }
        foreach (var name in propertyNames)
            handler(this, new PropertyChangedEventArgs(name));
    }
}
