using System.Windows;
using FluentSend.Core.Authentication;
using FluentSend.Core.Presentation;
using FluentSend.Core.Rewrite;
using FluentSend.Core.Selection;
using FluentSend.Desktop.Services;

namespace FluentSend.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var demo = new MockRewriteOptions();
        var model = new RewriteViewModel(new MockRewriteService(demo), new WindowsClipboardService());
        // These implementations have no transport, authentication, hooks or editor access.
        ILiveRewriteApiClient liveApi = new DisabledLiveRewriteApiClient();
        IAuthenticationService authentication = new UnavailableAuthenticationService();
        ISelectionBridge selection = new DisabledSelectionBridge();
        MainWindow = new MainWindow(model, demo, ConfigurationLoader.Load(), authentication, liveApi, selection);
        MainWindow.Show();
    }
}
