using System.Windows;
using Voxora.Core.Authentication;
using Voxora.Core.Presentation;
using Voxora.Core.Rewrite;
using Voxora.Core.Selection;
using Voxora.Desktop.Services;

namespace Voxora.Desktop;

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
