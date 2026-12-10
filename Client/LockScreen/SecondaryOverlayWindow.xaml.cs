using System.ComponentModel;
using System.Windows;

namespace GamingCafe.LockScreen;

public partial class SecondaryOverlayWindow : Window
{
    private bool _allowClose;

    public SecondaryOverlayWindow()
    {
        InitializeComponent();
    }

    public void UpdateStatus(string stationName, string heading, string guidance)
    {
        TxtStation.Text = stationName;
        TxtHeading.Text = heading;
        TxtGuidance.Text = guidance;
    }

    public void AllowForceClose() => _allowClose = true;

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose)
            e.Cancel = true;
    }
}
