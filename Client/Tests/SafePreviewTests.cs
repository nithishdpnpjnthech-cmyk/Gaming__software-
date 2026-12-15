using System.ComponentModel;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GamingCafe.LockScreen;

namespace GamingCafe.Agent.Tests;

public class SafePreviewTests
{
    private static void Snapshot(FrameworkElement root, Size size, string text)
    {
        var folder = Environment.GetEnvironmentVariable("TEMP_UI_SNAPSHOTS");
        if (folder is null) return;
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(root);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = System.IO.File.Create(System.IO.Path.Combine(folder, $"{size.Width}x{size.Height}-{text.Split(' ')[0]}.png"));
        png.Save(file);
    }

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

                // Long lock headings stay on one line beside the account panel, down to 1024 logical pixels wide.
                var root = (FrameworkElement)window.Content;
                var heading = (TextBlock)window.FindName("TxtScreenHeading");
                foreach (var size in new[] { new Size(1024, 768), new Size(1280, 720), new Size(1920, 1080), new Size(3840, 2160) })
                foreach (var text in new[] { "Locked by Administrator", "Awaiting Counter Approval", "Station Locked" })
                {
                    heading.Text = text;
                    root.Measure(size);
                    root.Arrange(new Rect(size));
                    root.UpdateLayout();
                    Assert.True(heading.ActualHeight < heading.FontSize * 1.6, $"'{text}' wraps at {size.Width}x{size.Height}");
                    var shown = heading.TransformToAncestor(root).TransformBounds(new Rect(heading.RenderSize));
                    var column = size.Width - 64 - 64 - 40 - 500;
                    Assert.True(shown.Width <= column + 0.5, $"'{text}' is cut off at {size.Width}x{size.Height}");
                    Snapshot(root, size, text);
                    var addTime = (Button)window.FindName("BtnRequestExtension");
                    var button = addTime.TransformToAncestor(root).TransformBounds(new Rect(addTime.RenderSize));
                    Assert.True(button.Right <= 64 + column + 0.5, $"Add time is cut off at {size.Width}x{size.Height}");
                }

                // The recovery password screen works from the keyboard and can reveal what was typed.
                var recovery = new RecoveryCenterWindow(new GamingCafe.LockScreen.Services.LockScreenIpcClient("unused-preview-pipe"),
                    new GamingCafe.LockScreen.Services.ApprovedStandaloneGameCatalog(),
                    new GamingCafe.LockScreen.Services.LockScreenStateMachine("PC-01"), () => { });
                var masked = (PasswordBox)recovery.FindName("TxtAuthPassword");
                Assert.True(((Button)recovery.FindName("BtnAuthenticate")).IsDefault, "Enter does not submit the password");
                Assert.True((recovery.FindName("BtnCancelAuth") as Button)?.IsCancel, "Escape does not cancel");
                // Checked as a declaration: pumping the dispatcher here would run the real application startup.
                Assert.Equal(masked.Name, System.Windows.Data.BindingOperations.GetBinding(recovery, System.Windows.Input.FocusManager.FocusedElementProperty)?.ElementName);
                var reveal = (CheckBox)recovery.FindName("ChkShowPassword");
                var visible = (TextBox)recovery.FindName("TxtAuthPasswordVisible");
                masked.Password = "typed-secret";
                reveal.IsChecked = true;
                Assert.Equal("typed-secret", visible.Text);
                Assert.Equal(string.Empty, masked.Password);
                Assert.Equal(Visibility.Visible, visible.Visibility);
                reveal.IsChecked = false;
                Assert.Equal("typed-secret", masked.Password);
                Assert.Equal(string.Empty, visible.Text);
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
