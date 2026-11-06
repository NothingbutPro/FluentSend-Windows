using System.ComponentModel;
using System.Windows;
using FluentSend.Core.Presentation;
using FluentSend.Desktop.Services;

namespace FluentSend.Desktop;

public partial class QuickRewriteWindow : Window
{
    private const string ClipboardHint = "Copy and Paste to replace update the Windows clipboard.";
    private readonly Action _openFullApp;
    private readonly HashSet<Task> _rewrites = [];
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _waitingToClose;
    private bool _canClose;

    internal QuickRewriteWindow(RewriteViewModel model, SelectionCaptureResult selection, Action openFullApp)
    {
        Model = model;
        _openFullApp = openFullApp;
        InitializeComponent();
        DataContext = model;
        ClipboardMessage.Text = ClipboardHint;
        Model.PropertyChanged += Model_PropertyChanged;
        SelectionMessage.Text = selection.Status switch
        {
            SelectionCaptureStatus.Captured => "Selection loaded. Review it before choosing Rewrite.",
            SelectionCaptureStatus.NoSelection => "No text was selected. Select a passage and reopen, or paste a draft here.",
            SelectionCaptureStatus.Protected => "This field is protected or read-only. Enter a draft from an editable field.",
            SelectionCaptureStatus.TooLong => "The selection is too long. Select a shorter passage or paste a draft here.",
            SelectionCaptureStatus.Unavailable => "Could not read the selection. You can copy text in the editor and paste it here.",
            _ => "Selection capture is unavailable here. Copy text in the editor and paste it into Draft."
        };
        if (selection.Status == SelectionCaptureStatus.Captured)
            model.InputText = selection.Text ?? "";
        Closed += (_, _) =>
        {
            Model.PropertyChanged -= Model_PropertyChanged;
            _closed.TrySetResult();
        };
    }

    internal RewriteViewModel Model { get; }

    internal Task CloseForShutdownAsync()
    {
        if (!_closed.Task.IsCompleted) Close();
        return _closed.Task;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e) => Draft.Focus();
    private void FullApp_Click(object sender, RoutedEventArgs e) => _openFullApp();
    private void Cancel_Click(object sender, RoutedEventArgs e) => Model.Cancel();

    private async void Rewrite_Click(object sender, RoutedEventArgs e)
    {
        var rewrite = Model.RewriteAsync();
        _rewrites.Add(rewrite);
        try { await rewrite; }
        finally { _rewrites.Remove(rewrite); }
    }

    private void Model_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Model.CanCopy) ClipboardMessage.Text = ClipboardHint;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (Model.Copy())
            ClipboardMessage.Text = "The preview is on the Windows clipboard.";
    }

    private void Replace_Click(object sender, RoutedEventArgs e)
    {
        if (!Model.CanCopy) return;
        var answer = MessageBox.Show(this,
            "Copy the reviewed rewrite to the Windows clipboard? Return to the original editor, verify the selection, then paste to replace it.",
            "Paste to replace", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes && Model.Copy())
            ClipboardMessage.Text = "Return to the editor, verify the selected text, then press Ctrl+V to replace it.";
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_canClose) return;
        Model.Cancel();
        if (_rewrites.Count == 0) return;
        e.Cancel = true;
        if (_waitingToClose) return;
        _waitingToClose = true;
        IsEnabled = false;
        await Task.WhenAll(_rewrites);
        _canClose = true;
        Close();
    }
}
