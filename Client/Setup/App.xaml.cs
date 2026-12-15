using System.Windows;
using GamingCafe.AgentSetup.Services;

namespace GamingCafe.AgentSetup;

/// <summary>
/// Interaction logic for App.xaml. Normally opens the setup wizard; started with <c>--unattended-upgrade</c> by the
/// Client Agent it upgrades the existing installation without a window.
/// </summary>
public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (UnattendedUpgrade.IsRequested(e.Args))
        {
            int exitCode;
            try { exitCode = await UnattendedUpgrade.RunAsync(e.Args, InstallerService.DataDir); }
            catch { exitCode = 1; }
            Shutdown(exitCode);
            return;
        }
        MainWindow = new MainWindow();
        MainWindow.Show();
    }
}
