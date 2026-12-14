using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using GamingCafe.LockScreen.ViewModels;

namespace GamingCafe.LockScreen;

/// <summary>The "add time" popup (wallet-paid extension with the reservation restriction explained).</summary>
public partial class ExtendSessionWindow : Window
{
    private readonly CustomerExtensionViewModel _viewModel;
    private readonly Func<Task<bool>> _requestFromCounter;

    public ExtendSessionWindow(CustomerExtensionViewModel viewModel, Func<Task<bool>> requestFromCounter)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _requestFromCounter = requestFromCounter;
        DataContext = viewModel;
        viewModel.PropertyChanged += OnViewModelChanged;
        UpdateBanner();
        Loaded += async (_, _) => await viewModel.LoadAsync();
        Closed += (_, _) => viewModel.PropertyChanged -= OnViewModelChanged;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CustomerExtensionViewModel.Restriction) or nameof(CustomerExtensionViewModel.Alternatives)) UpdateBanner();
    }

    private void UpdateBanner() =>
        RestrictionBanner.Visibility = string.IsNullOrEmpty(_viewModel.Restriction) && string.IsNullOrEmpty(_viewModel.Alternatives)
            ? Visibility.Collapsed : Visibility.Visible;

    private async void Extend_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int minutes }) await _viewModel.ExtendAsync(minutes);
    }

    private async void Counter_Click(object sender, RoutedEventArgs e)
    {
        BtnCounter.IsEnabled = false;
        var sent = await _requestFromCounter();
        MessageBox.Show(this,
            sent ? "Your +30 min request was sent to the counter. Please wait for staff approval."
                 : "Unable to contact the station service right now. Please try again or visit the counter.",
            "Extension request", MessageBoxButton.OK, sent ? MessageBoxImage.Information : MessageBoxImage.Warning);
        BtnCounter.IsEnabled = true;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
