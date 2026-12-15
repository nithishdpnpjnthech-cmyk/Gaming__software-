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

    // While a click is unanswered the button stays disabled, so one request is not sent several times.
    private long _awaitingAnswerUntil;
    private string? _shownNotice;
    private string? _noticeBeforeRequest;

    private async void Counter_Click(object sender, RoutedEventArgs e)
    {
        _noticeBeforeRequest = _shownNotice;
        _awaitingAnswerUntil = Environment.TickCount64 + 15_000;
        BtnCounter.IsEnabled = false;
        SetCounterText("Sending your request to the counter...");
        // Handing the request to the station service is not delivery: the answer arrives through ShowCounterRequest.
        if (await _requestFromCounter()) return;
        _awaitingAnswerUntil = 0;
        SetCounterText("Unable to contact the station service right now. Please try again or visit the counter.");
        BtnCounter.IsEnabled = true;
    }

    /// <summary>The station's knowledge about the request made to the counter: pending, or its latest answer.</summary>
    public void ShowCounterRequest(bool pending, string? notice)
    {
        _shownNotice = notice;
        var awaiting = _awaitingAnswerUntil != 0;
        if (awaiting && !pending && (notice == null || notice == _noticeBeforeRequest))
        {
            if (Environment.TickCount64 < _awaitingAnswerUntil) return;
            _awaitingAnswerUntil = 0;
            SetCounterText("No answer yet from the station service. Please check with the counter.");
            BtnCounter.IsEnabled = true;
            return;
        }
        _awaitingAnswerUntil = 0;
        if (notice != null) SetCounterText(notice);
        else if (pending) SetCounterText("Your request is waiting for staff approval.");
        BtnCounter.IsEnabled = !pending;
    }

    private void SetCounterText(string? text)
    {
        TxtCounterRequest.Text = text ?? string.Empty;
        TxtCounterRequest.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
