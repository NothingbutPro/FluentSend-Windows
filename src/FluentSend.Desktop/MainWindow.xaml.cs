using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using FluentSend.Core.Authentication;
using FluentSend.Core.Configuration;
using FluentSend.Core.Presentation;
using FluentSend.Core.Rewrite;
using FluentSend.Core.Selection;

namespace FluentSend.Desktop;

public partial class MainWindow : Window
{
    private readonly RewriteViewModel _model;
    private readonly MockRewriteOptions _mock;

    public MainWindow(RewriteViewModel model, MockRewriteOptions mock, BackendSettings settings,
        IAuthenticationService authentication, ILiveRewriteApiClient liveApi, ISelectionBridge selection)
    {
        _model = model;
        _mock = mock;
        InitializeComponent();
        DataContext = model;
        PairingReason.Text = authentication.GetPairingAvailability().Reason;
        BackendUrlBox.Text = settings.DevelopmentUrl?.AbsoluteUri ?? "Not configured";
        ConfigurationMessage.Text = settings.Error ?? "Loaded for future development integration. Mock rewriting works independently of this URL.";
        if (settings.Error is not null) ConfigurationMessage.Foreground = (Brush)FindResource("Error");
        LiveApiStatus.Text = liveApi.IsEnabled ? "Unexpected live configuration." : "Live API disabled until the secure pairing contract is available.";
        SelectionStatus.Text = selection.IsEnabled ? "Unexpected selection configuration." : "Not enabled. No global hotkey, selection capture or replacement is registered.";
        SelectPage(RewritePage, RewriteNav);
    }

    private async void Rewrite_Click(object sender, RoutedEventArgs e) => await _model.RewriteAsync();
    private void Cancel_Click(object sender, RoutedEventArgs e) => _model.Cancel();
    private void Copy_Click(object sender, RoutedEventArgs e) => _model.Copy();
    private void Clear_Click(object sender, RoutedEventArgs e) { _model.Clear(); InputBox.Focus(); }
    private void Sample_Click(object sender, RoutedEventArgs e)
    {
        _model.InputText = "hey, can you send the updated draft before our meeting? thanks for taking a look.";
        InputBox.Focus();
    }
    private void RewriteNav_Click(object sender, RoutedEventArgs e) => SelectPage(RewritePage, RewriteNav);
    private void PairNav_Click(object sender, RoutedEventArgs e) => SelectPage(PairPage, PairNav);
    private void DevelopmentNav_Click(object sender, RoutedEventArgs e) => SelectPage(DevelopmentPage, DevelopmentNav);
    private void ErrorSimulation_Changed(object sender, RoutedEventArgs e) => _mock.SimulateFailure = ErrorSimulation.IsChecked == true;

    private void SelectPage(ScrollViewer page, Button button)
    {
        foreach (var view in new[] { RewritePage, PairPage, DevelopmentPage })
            view.Visibility = ReferenceEquals(view, page) ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in new[] { RewriteNav, PairNav, DevelopmentNav })
        {
            item.Background = ReferenceEquals(item, button) ? (Brush)FindResource("Interactive") : Brushes.Transparent;
            item.Foreground = (Brush)FindResource(ReferenceEquals(item, button) ? "Text" : "Secondary");
        }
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
        RailColumn.Width = new GridLength(compact ? 180 : 196);
        RewriteContent.Margin = compact ? new Thickness(24, 26, 24, 28) : new Thickness(34, 30, 34, 28);
    }
    private void Window_Closing(object? sender, CancelEventArgs e) => _model.Cancel();

    private void Content_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (InputEditorRow is null) return;
        var height = e.NewSize.Height < 760 ? 160 : 220;
        InputEditorRow.Height = new GridLength(height);
        OutputEditorRow.Height = new GridLength(height);
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        // Native title-bar cosmetics only. No hooks, selection access or input injection.
        try
        {
            var enabled = 1;
            _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref enabled, sizeof(int));
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
