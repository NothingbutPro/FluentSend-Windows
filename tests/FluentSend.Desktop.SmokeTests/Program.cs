using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FluentSend.Core.Authentication;
using FluentSend.Core.Configuration;
using FluentSend.Core.Presentation;
using FluentSend.Core.Rewrite;
using FluentSend.Core.Selection;
using FluentSend.Desktop;

namespace FluentSend.Desktop.SmokeTests;

// In-process native WPF integration checks. No external app automation or OS clipboard access.
internal static class Program
{
    private static int _checks;
    private static string _output = "";

    [STAThread]
    public static int Main(string[] args)
    {
        _output = Path.GetFullPath(args.FirstOrDefault() ?? "artifacts/screenshots");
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
        var bindingErrors = new BindingErrors();
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindingErrors);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        var clipboard = new RecordingClipboard();
        var options = new MockRewriteOptions { Delay = TimeSpan.FromMilliseconds(150) };
        var model = new RewriteViewModel(new MockRewriteService(options), clipboard);
        var window = new MainWindow(model, options, BackendSettings.Load("{\"DevelopmentBackendUrl\":\"http://localhost:5080\"}"),
            new UnavailableAuthenticationService(), new DisabledLiveRewriteApiClient(), new DisabledSelectionBridge());
        window.Show();
        await Drain();
        Console.WriteLine($"Layout: window {window.ActualWidth}x{window.ActualHeight}; content {((FrameworkElement)window.Content).ActualWidth}x{((FrameworkElement)window.Content).ActualHeight}");
        Check(!Named<Button>(window, "Rewrite text").IsEnabled, "Empty draft cannot be rewritten");
        Check(!Named<Button>(window, "Copy rewritten text").IsEnabled, "Empty result cannot be copied");
        Render(window, "01-workspace-empty.png");

        Click(Named<Button>(window, "Load sample text"));
        await Drain();
        Check(model.InputText.Contains("updated draft", StringComparison.Ordinal), "Sample enters editable input");
        Named<ComboBox>(window, "Rewrite tone").SelectedItem = RewriteTone.Professional;
        Check(model.SelectedTone == RewriteTone.Professional, "Tone binding updates model");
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
        Check(Descendants<Button>(window).Any(b => Equals(b.Content, "Pairing unavailable") && !b.IsEnabled), "Pairing action stays disabled");
        Render(window, "08-pair-account.png");
        Click(Named<Button>(window, "Rewrite workspace"));
        var input = Named<TextBox>(window, "Your draft");
        input.Text = "An edited draft";
        await Drain();
        Check(model.InputText == "An edited draft" && !model.CanCopy && model.OutputText.Length == 0, "Native text edit invalidates the old output");
        Click(Named<Button>(window, "Clear draft"));
        Check(model.InputText.Length == 0 && model.OutputText.Length == 0, "Clear resets editor and preview");
        Check(clipboard.Writes.Count == 1, "Other workflow actions never write clipboard");
        Check(bindingErrors.Errors.Count == 0, "No WPF binding errors: " + string.Join(" | ", bindingErrors.Errors));
        window.Close();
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
