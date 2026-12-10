using System;
using System.Windows;
using System.Windows.Interop;
using GamingCafe.LockScreen.Services;

namespace GamingCafe.LockScreen;

/// <summary>A non-modal, non-activating notification surface; the Agent remains responsible for enforcement.</summary>
public partial class SessionNotificationWindow : Window
{
    public event EventHandler? ExtensionRequested;
    public event EventHandler? DashboardRequested;

    public SessionNotificationWindow()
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

    public void Update(string station, string remaining, string? guidance, string? message, SessionNotificationMode mode)
    {
        StationText.Text = station;
        GuidanceText.Text = guidance ?? string.Empty;
        GuidanceText.Visibility = string.IsNullOrEmpty(guidance) ? Visibility.Collapsed : Visibility.Visible;
        MessageText.Text = message ?? string.Empty;
        MessageText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        WarningText.Text = mode switch
        {
            SessionNotificationMode.Warning15Minutes => "About 15 minutes remaining in your session.",
            SessionNotificationMode.Warning10Minutes => "About 10 minutes remaining in your session.",
            SessionNotificationMode.Countdown => "Less than 5 minutes remaining.",
            _ => string.Empty
        };
        WarningText.Visibility = mode == SessionNotificationMode.Hidden ? Visibility.Collapsed : Visibility.Visible;
        TimerText.Text = remaining;
        TimerPanel.Visibility = mode == SessionNotificationMode.Hidden ? Visibility.Collapsed : Visibility.Visible;
        Left = SystemParameters.WorkArea.Right - Width - 16;
        Top = SystemParameters.WorkArea.Top + 72;
    }

    private void RequestExtension_Click(object sender, RoutedEventArgs e) =>
        ExtensionRequested?.Invoke(this, EventArgs.Empty);

    private void OpenDashboard_Click(object sender, RoutedEventArgs e) =>
        DashboardRequested?.Invoke(this, EventArgs.Empty);
}
