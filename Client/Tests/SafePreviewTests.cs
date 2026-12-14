using System.ComponentModel;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using GamingCafe.LockScreen;

namespace GamingCafe.Agent.Tests;

public class SafePreviewTests
{
    [Fact]
    public void PreviewIsWindowedClosableAndDoesNotStartTheAgentPipeOrTimer()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                var window = new MainWindow(preview: true);
                Assert.Equal(WindowState.Normal, window.WindowState);
                Assert.Equal(WindowStyle.SingleBorderWindow, window.WindowStyle);
                Assert.False(window.Topmost);
                Assert.True(window.ShowInTaskbar);
                Assert.False(((UIElement)window.Content).IsEnabled);
                Assert.Contains("preview", window.Title, StringComparison.OrdinalIgnoreCase);
                var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var timer = (DispatcherTimer)typeof(MainWindow).GetField("_countdownTimer", flags)!.GetValue(window)!;
                Assert.False(timer.IsEnabled);
                var ipc = typeof(MainWindow).GetField("_ipcClient", flags)!.GetValue(window)!;
                Assert.Null(ipc.GetType().GetField("_cts", flags)!.GetValue(ipc));
                var closing = new CancelEventArgs();
                typeof(MainWindow).GetMethod("Window_Closing", flags)!.Invoke(window, [window, closing]);
                Assert.False(closing.Cancel);
                app.Shutdown();
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "The preview construction did not complete.");
        if (failure != null) throw new InvalidOperationException("Safe preview verification failed.", failure);
    }
}
