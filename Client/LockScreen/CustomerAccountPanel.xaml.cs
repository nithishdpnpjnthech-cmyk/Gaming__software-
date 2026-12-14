using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GamingCafe.LockScreen.ViewModels;

namespace GamingCafe.LockScreen;

/// <summary>
/// Customer sign-in / registration / OTP / recovery panel (Electric Arena design). Code-behind only forwards PasswordBox
/// values (which cannot be data-bound) to the view model and clears them immediately afterwards.
/// </summary>
public partial class CustomerAccountPanel : UserControl
{
    public CustomerAccountViewModel? ViewModel => DataContext as CustomerAccountViewModel;

    public CustomerAccountPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is INotifyPropertyChanged old) old.PropertyChanged -= OnViewModelChanged;
            if (e.NewValue is INotifyPropertyChanged now) now.PropertyChanged += OnViewModelChanged;
            UpdateSections();
        };
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CustomerAccountViewModel.Step) or nameof(CustomerAccountViewModel.Busy))
            Dispatcher.Invoke(UpdateSections);
    }

    private void UpdateSections()
    {
        var step = ViewModel?.Step ?? CustomerAccountStep.SignIn;
        SignInSection.Visibility = step == CustomerAccountStep.SignIn ? Visibility.Visible : Visibility.Collapsed;
        RegisterSection.Visibility = step == CustomerAccountStep.Register ? Visibility.Visible : Visibility.Collapsed;
        OtpSection.Visibility = step == CustomerAccountStep.Otp ? Visibility.Visible : Visibility.Collapsed;
        RecoveryStartSection.Visibility = step == CustomerAccountStep.RecoveryStart ? Visibility.Visible : Visibility.Collapsed;
        RecoveryCompleteSection.Visibility = step == CustomerAccountStep.RecoveryComplete ? Visibility.Visible : Visibility.Collapsed;
        SignedInSection.Visibility = step == CustomerAccountStep.SignedIn ? Visibility.Visible : Visibility.Collapsed;
        IsEnabled = ViewModel?.Busy != true;
        if (step == CustomerAccountStep.Otp) TxtCode.Focus();
    }

    private static string Take(PasswordBox box) { var value = box.Password; box.Clear(); return value; }

    private async void SignIn_Click(object sender, RoutedEventArgs e) { if (ViewModel is { } vm) await vm.SignInAsync(Take(PwdSignIn)); }
    private void PwdSignIn_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) SignIn_Click(sender, e); }
    private async void Register_Click(object sender, RoutedEventArgs e) { if (ViewModel is { } vm) await vm.RegisterAsync(Take(PwdRegister), Take(PwdRegisterConfirm)); }
    private async void Verify_Click(object sender, RoutedEventArgs e) { if (ViewModel is { } vm) await vm.VerifyAsync(); }
    private void TxtCode_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) Verify_Click(sender, e); }
    private async void Resend_Click(object sender, RoutedEventArgs e) { if (ViewModel is { } vm) await vm.ResendAsync(); }
    private async void StartRecovery_Click(object sender, RoutedEventArgs e) { if (ViewModel is { } vm) await vm.StartRecoveryAsync(); }
    private async void CompleteRecovery_Click(object sender, RoutedEventArgs e) { if (ViewModel is { } vm) await vm.CompleteRecoveryAsync(Take(PwdNew), Take(PwdNewConfirm)); }
    private async void StartPackage_Click(object sender, RoutedEventArgs e) { if (ViewModel is { } vm && sender is Button { Tag: System.Guid id }) await vm.StartPackageAsync(id); }
    private async void SignOut_Click(object sender, RoutedEventArgs e) { if (ViewModel is { } vm) await vm.SignOutAsync(); }
    private void ShowSignIn_Click(object sender, RoutedEventArgs e) => ViewModel?.ShowSignIn();
    private void ShowRegister_Click(object sender, RoutedEventArgs e) => ViewModel?.ShowRegister();
    private void ShowRecovery_Click(object sender, RoutedEventArgs e) => ViewModel?.ShowRecovery();
}
