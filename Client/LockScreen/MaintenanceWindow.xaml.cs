using System;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using GamingCafe.LockScreen.Services;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.LockScreen;

public partial class MaintenanceWindow : Window
{
    private readonly LockScreenIpcClient _ipc;
    private Guid _requestId;
    private TaskCompletionSource<bool>? _result;

    public MaintenanceWindow(LockScreenIpcClient ipc)
    {
        InitializeComponent();
        _ipc = ipc;
        Loaded += (_, _) => Masked.Focus();
        Closing += (_, args) => args.Cancel = _result is { Task.IsCompleted: false };
        Closed += (_, _) =>
        {
            Masked.Clear();
            VisiblePassword.Clear();
            _result?.TrySetCanceled();
        };
    }

    public void SetAdminLink(bool connected) =>
        AdminLink.Text = connected ? "Connected to the cafe server" : "Not connected to the cafe server";

    public void ReceiveResult(Guid requestId, bool allowed)
    {
        if (requestId == _requestId)
            _result?.TrySetResult(allowed);
    }

    private void TogglePassword(object sender, RoutedEventArgs e)
    {
        bool show = ((CheckBox)sender).IsChecked == true;
        if (show)
        {
            VisiblePassword.Text = Masked.Password;
            Masked.Clear();
        }
        else
        {
            Masked.Password = VisiblePassword.Text;
            VisiblePassword.Clear();
        }

        Masked.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        VisiblePassword.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Unlock_Click(object sender, RoutedEventArgs e)
    {
        if (!Unlock.IsEnabled) return;
        Unlock.IsEnabled = false;
        Cancel.IsEnabled = false;
        Validation.Text = "";
        _requestId = Guid.NewGuid();
        _result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = new LockScreenIpcMessage
        {
            MessageType = "MAINTENANCE_AUTH",
            RequestId = _requestId,
            PayloadJson = JsonSerializer.Serialize(Masked.IsVisible ? Masked.Password : VisiblePassword.Text)
        };

        Masked.Clear();
        VisiblePassword.Clear();

        try
        {
            bool sent = await _ipc.SendMessageAsync(request);
            request.PayloadJson = null;
            if (!sent)
                Validation.Text = "The local Agent Service is unavailable. Try again when it reconnects.";
            else if (!await _result.Task.WaitAsync(TimeSpan.FromSeconds(10)))
                Validation.Text = "Password was not accepted. Wait before trying again.";
            else
                Close();
        }
        catch (TimeoutException)
        {
            Validation.Text = "The local Agent Service did not respond. Try again.";
            _ipc.Reconnect();
        }
        catch (OperationCanceledException) { }
        finally
        {
            _result = null;
            Unlock.IsEnabled = true;
            Cancel.IsEnabled = true;
        }
    }
}
