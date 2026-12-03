using System;
using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GamingCafe.LockScreen.Services;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.LockScreen;

public partial class MainWindow : Window
{
    private readonly LockScreenStateMachine _stateMachine = new();
    private readonly LockScreenIpcClient _ipcClient = new();
    private readonly DispatcherTimer _countdownTimer;
    private bool _allowExit = false;

    public MainWindow()
    {
        InitializeComponent();

        _countdownTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _countdownTimer.Tick += (_, _) =>
        {
            _stateMachine.TickOneSecond();
            RefreshUi();
        };
        _countdownTimer.Start();

        _ipcClient.OnConnectionChanged += connected =>
        {
            Dispatcher.Invoke(() =>
            {
                _stateMachine.SetConnectionState(connected);
                RefreshUi();
            });
        };

        _ipcClient.OnMessageReceived += msg =>
        {
            Dispatcher.Invoke(() =>
            {
                if (_stateMachine.ApplyIpcMessage(msg))
                {
                    RefreshUi();
                }
            });
        };

        _ipcClient.OnCommandReceived += async msg => await Dispatcher.InvokeAsync(() =>
        {
            if (msg.MessageType != "LOCK" && msg.MessageType != "UNLOCK") return false;
            if (!_stateMachine.ApplyIpcMessage(msg)) return false;
            RefreshUi();
            return true;
        });

        _ipcClient.Start();
        RefreshUi();
    }

    private void RefreshUi()
    {
        TxtPcName.Text = $"STATION: {_stateMachine.PcName}";
        TxtCustomerName.Text = _stateMachine.CustomerName;
        TxtSessionStatus.Text = _stateMachine.SessionStatusText;
        TxtEnrollmentStatus.Text = $"Enrollment: {_stateMachine.EnrollmentStatusText}";
        TxtNotificationBanner.Text = _stateMachine.NotificationMessage;

        string timeText = _stateMachine.FormatRemainingTime();
        TxtRemainingTime.Text = timeText;
        TxtHudTimer.Text = timeText;
        TxtHudCustomer.Text = $"{_stateMachine.PcName} • {_stateMachine.CustomerName}";

        bool connected = _stateMachine.IsIpcConnected;
        string ipcStatus = connected ? "Agent IPC: Connected" : "Agent IPC: Reconnecting";
        string backendStatus = $"Backend: {_stateMachine.BackendConnectionState}";
        TxtConnectionStatus.Text = TxtHudIpcStatus.Text = ipcStatus;
        TxtBackendConnectionStatus.Text = TxtHudBackendStatus.Text = backendStatus;
        var guidance = _stateMachine.ConnectionGuidance;
        TxtConnectionGuidance.Text = TxtHudConnectionGuidance.Text = guidance ?? string.Empty;
        TxtConnectionGuidance.Visibility = TxtHudConnectionGuidance.Visibility =
            guidance == null ? Visibility.Collapsed : Visibility.Visible;
        var connBrush = connected
            ? new SolidColorBrush(Color.FromRgb(16, 185, 129))
            : new SolidColorBrush(Color.FromRgb(245, 158, 11));
        ConnectionDot.Fill = connBrush;
        HudConnDot.Fill = connBrush;

        if (_stateMachine.UiState == CompanionUiState.Active)
        {
            // Switch to compact top-right HUD so the customer can play games
            LockOverlayPanel.Visibility = Visibility.Collapsed;
            ActiveHudPanel.Visibility = Visibility.Visible;
            WindowState = WindowState.Normal;
            Width = 260;
            Height = guidance == null ? 108 : 152;
            Left = SystemParameters.WorkArea.Right - Width - 16;
            Top = SystemParameters.WorkArea.Top + 16;
            Topmost = true;
            TxtHudTimer.Foreground = _stateMachine.RemainingSeconds <= 300
                ? new SolidColorBrush(Color.FromRgb(239, 68, 68))
                : new SolidColorBrush(Color.FromRgb(16, 185, 129));
        }
        else
        {
            // Fullscreen lock / pause / expiry overlay
            ActiveHudPanel.Visibility = Visibility.Collapsed;
            LockOverlayPanel.Visibility = Visibility.Visible;
            Left = 0;
            Top = 0;
            Width = SystemParameters.PrimaryScreenWidth;
            Height = SystemParameters.PrimaryScreenHeight;
            WindowState = WindowState.Maximized;
            Topmost = true;

            var statusColor = _stateMachine.UiState switch
            {
                CompanionUiState.Paused => Color.FromRgb(245, 158, 11),
                CompanionUiState.Expired => Color.FromRgb(239, 68, 68),
                _ => Color.FromRgb(248, 113, 113)
            };
            TxtSessionStatus.Foreground = new SolidColorBrush(statusColor);
            StatusPill.BorderBrush = new SolidColorBrush(statusColor);
            BtnRequestExtension.Visibility = _stateMachine.UiState == CompanionUiState.Expired || _stateMachine.UiState == CompanionUiState.Paused
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private async void BtnExtend_Click(object sender, RoutedEventArgs e)
    {
        bool sent = await _ipcClient.SendExtensionRequestAsync(30);
        MessageBox.Show(
            sent
                ? "Extension request (+30 min) sent to the cafe counter. Please wait for approval."
                : "Unable to send extension request: Agent IPC is currently disconnected.",
            "Extension Request",
            MessageBoxButton.OK,
            sent ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void BtnAdminRecovery_Click(object sender, RoutedEventArgs e)
    {
        TriggerAdminRecovery();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        // Documented Administrator Recovery shortcut: Ctrl + Shift + Alt + F12
        if (e.Key == Key.F12 &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt)) ==
            (ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt))
        {
            TriggerAdminRecovery();
            e.Handled = true;
        }
    }

    private void TriggerAdminRecovery()
    {
        // Only allow exit if running elevated as Windows Administrator OR local recovery hash matches
        bool isWindowsAdmin = false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            isWindowsAdmin = principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { }

        if (isWindowsAdmin)
        {
            var confirm = MessageBox.Show(
                "Windows Administrator privileges detected. Exit Lock Screen Companion for maintenance?",
                "Admin Recovery",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm == MessageBoxResult.Yes)
            {
                _allowExit = true;
                Close();
            }
            return;
        }

        MessageBox.Show(
            "Administrator Recovery requires an elevated Windows Administrator session or unlocking from the Admin Dashboard.",
            "Access Denied",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_allowExit)
        {
            // Prevent standard gaming user from closing via Alt+F4 while locked
            e.Cancel = true;
            return;
        }

        _countdownTimer.Stop();
        _ipcClient.Dispose();
    }
}
