using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace GamingCafe.LockScreen;

/// <summary>Compact, non-activating active-session HUD pill positioned cleanly at top-right.</summary>
public partial class QuickHudWindow : Window
{
    public event EventHandler? DashboardRequested;
    public event EventHandler? ExtensionRequested;

    public QuickHudWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource source)
                source.AddHook(PreventMouseActivation);
        };
    }

    private static IntPtr PreventMouseActivation(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmMouseActivate = 0x0021;
        const int MaNoActivate = 3;
        if (message != WmMouseActivate) return IntPtr.Zero;
        handled = true;
        return new IntPtr(MaNoActivate);
    }

    public void UpdateHud(string station, string customerName, string timerText, int remainingSeconds, bool ipcConnected)
    {
        TxtHeader.Text = $"{station} • {customerName}";
        TxtTimer.Text = timerText;
        TxtTimer.Foreground = remainingSeconds <= 300
            ? new SolidColorBrush(Color.FromRgb(225, 29, 72))
            : new SolidColorBrush(Color.FromRgb(241, 245, 249));
        StatusDot.Fill = ipcConnected
            ? new SolidColorBrush(Color.FromRgb(34, 197, 94))
            : new SolidColorBrush(Color.FromRgb(245, 158, 11));
        Left = SystemParameters.WorkArea.Right - Width - 16;
        Top = SystemParameters.WorkArea.Top + 14;
    }

    private void OpenDashboard_Click(object sender, RoutedEventArgs e) =>
        DashboardRequested?.Invoke(this, EventArgs.Empty);

    private void RequestExtension_Click(object sender, RoutedEventArgs e) =>
        ExtensionRequested?.Invoke(this, EventArgs.Empty);
}
