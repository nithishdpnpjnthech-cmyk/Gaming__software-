using System;
using System.Windows;

namespace GamingCafe.AgentSetup.Views;

public partial class CustomerOverlayWindow : Window
{
    public Action<int>? OnExtensionRequested { get; set; }

    public CustomerOverlayWindow()
    {
        InitializeComponent();
    }

    public void UpdateSessionInfo(string stationCode, string customerName, string status, int remainingSeconds)
    {
        TxtStationCode.Text = stationCode;
        TxtCustomer.Text = $"Customer: {customerName}";
        TxtStatus.Text = status;

        if (remainingSeconds <= 0)
        {
            TxtRemainingTime.Text = "00:00:00";
            TxtRemainingTime.Foreground = System.Windows.Media.Brushes.Crimson;
        }
        else
        {
            var h = remainingSeconds / 3600;
            var m = (remainingSeconds % 3600) / 60;
            var s = remainingSeconds % 60;
            TxtRemainingTime.Text = $"{h:D2}:{m:D2}:{s:D2}";
        }
    }

    private void BtnExtend_Click(object sender, RoutedEventArgs e)
    {
        var res = MessageBox.Show(
            "Request a 30-minute time extension from the cafe admin? (Approx ₹30)",
            "Request Time Extension",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (res == MessageBoxResult.Yes)
        {
            OnExtensionRequested?.Invoke(30);
            MessageBox.Show(
                "Your extension request has been sent to the admin dashboard! Please wait for approval.",
                "Request Submitted",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
    }

    private void BtnFood_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            "Snack & Beverage ordering service is available at the counter or via cafe QR code.",
            "Food & Refreshments",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }
}
