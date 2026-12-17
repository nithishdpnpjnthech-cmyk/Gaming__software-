using System;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.Security.Principal;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GamingCafe.LockScreen.Services;
using GamingCafe.LockScreen.ViewModels;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.LockScreen;

public partial class MainWindow : Window
{
    private readonly LockScreenStateMachine _stateMachine = new();
    private readonly SessionNotificationPolicy _notificationPolicy = new();
    private readonly SessionWarningScheduler _warnings = new();
    private TimerSettingsDto _timerSettings = new();
    private GlobalHotkey? _hotkey;
    private KeyboardLockdownHook? _keyboardHook;
    private bool _hudHiddenByPlayer;
    private Guid _hudSessionId;
    private int? _shownWarningMinutes;
    private long _warningVisibleUntil;
    private readonly DashboardViewModel _viewModel = new();
    private readonly MultiMonitorOverlayManager _multiMonitor = new();
    private readonly LockScreenIpcClient _ipcClient = new();
    // The four customer fields are not set in preview mode, where the window's whole content is disabled.
    private readonly CustomerPortalIpc _customerPortal = null!;
    private readonly ViewModels.CustomerAccountViewModel _customerAccount = null!;
    private readonly ViewModels.CustomerBillViewModel _bill = null!;
    private readonly ViewModels.CustomerFoodViewModel _food = null!;
    private long _nextFoodRefresh;
    private string? _foodBanner;
    private long _foodBannerUntil;
    private static readonly SolidColorBrush Lime = Freeze(new SolidColorBrush(Color.FromRgb(0xB7, 0xF5, 0x2A)));
    private static readonly SolidColorBrush LimeText = Freeze(new SolidColorBrush(Color.FromRgb(0x09, 0x0B, 0x10)));
    private static readonly SolidColorBrush CardBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x14, 0x19, 0x23)));
    private static readonly SolidColorBrush ElevatedBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x1B, 0x22, 0x30)));
    private static readonly SolidColorBrush BorderLine = Freeze(new SolidColorBrush(Color.FromRgb(0x29, 0x32, 0x43)));
    private static readonly SolidColorBrush TextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF5, 0xF7, 0xFA)));
    private static readonly SolidColorBrush MutedBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)));
    private static readonly SolidColorBrush WarningBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)));
    private static readonly SolidColorBrush CriticalBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)));
    private static readonly SolidColorBrush SuccessBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E)));
    private static SolidColorBrush Freeze(SolidColorBrush brush) { brush.Freeze(); return brush; }
    private bool _customerSessionWasActive;
    private readonly ApprovedStandaloneGameCatalog _gameCatalog = new();
    private readonly StandaloneGameLauncher _gameLauncher;
    private readonly DispatcherTimer _countdownTimer;
    private bool _allowExit;
    private MaintenanceWindow? _maintenanceWindow;
    private RecoveryCenterWindow? _recoveryWindow;
    private SessionNotificationWindow? _notificationWindow;
    private QuickHudWindow? _quickHudWindow;
    private bool _adminLinkConnected;
    private bool _showGameLibrary;
    private readonly bool _preview;

    public MainWindow() : this(preview: false) { }

    public MainWindow(bool preview)
    {
        _preview = preview;
        InitializeComponent();
        _gameLauncher = new StandaloneGameLauncher(_stateMachine, _gameCatalog);
        _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        if (preview)
        {
            // Read-only visual preview: do not start IPC, monitoring, timers, overlays or recovery.
            // The standard window chrome remains usable, including its close button.
            _allowExit = true;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            Topmost = false;
            ShowInTaskbar = true;
            Width = 1100;
            Height = 720;
            Title = "GCMS preview — no protection active";
            TxtScreenHeading.Text = "Preview: station locked";
            TxtNotificationBanner.Text = "Visual preview only. No workstation protection or server connection is active.";
            if (Content is UIElement content) content.IsEnabled = false;
            return;
        }
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource source)
            {
                _hotkey = new GlobalHotkey(source, () => Dispatcher.Invoke(ToggleHudByShortcut));
                _hotkey.Register(_timerSettings.HudShortcut);
            }
        };
        Loaded += (_, _) =>
        {
            // Win key, Alt+Tab, Alt+F4 ... are swallowed only while the screen is locked/expired (see KeyboardLockdownPolicy).
            _keyboardHook = new KeyboardLockdownHook();
            if (!_keyboardHook.Install())
                CompanionDiagnostics.Record("Keyboard", "the keyboard lock-down hook could not be installed; the Windows keys stay available");
            RefreshUi();
            if (_stateMachine.IsIpcConnected)
                _ = SendKioskObservationAsync();
        };

        _countdownTimer.Tick += (_, _) =>
        {
            var previousState = _stateMachine.UiState;
            _stateMachine.TickOneSecond();
            RefreshFoodPeriodically();
            _keyboardHook?.Tick();
            RefreshUi();
            if (previousState == CompanionUiState.Active && _stateMachine.UiState == CompanionUiState.Expired)
                _ = SendKioskObservationAsync();
        };
        _countdownTimer.Start();

        _ipcClient.OnConnectionChanged += connected =>
        {
            Dispatcher.Invoke(() =>
            {
                if (connected) _viewModel.MarkIpcConnected();
                _stateMachine.SetConnectionState(connected);
                if (!connected)
                {
                    _adminLinkConnected = false;
                    _maintenanceWindow?.SetAdminLink(false);
                    _viewModel.AddNotification("Connection", "Reconnecting to local station protection service...");
                }
                else
                {
                    _viewModel.AddNotification("Connection", "Connected to local station protection service.");
                }
                RefreshUi();
                if (connected)
                    _ = SendKioskObservationAsync();
            });
        };

        _customerPortal = new CustomerPortalIpc(_ipcClient.SendMessageAsync);
        _customerAccount = new ViewModels.CustomerAccountViewModel(_customerPortal);
        CustomerPanel.DataContext = _customerAccount;
        _bill = new ViewModels.CustomerBillViewModel(_customerPortal);
        TabWalletPanel.DataContext = _bill;
        _food = new ViewModels.CustomerFoodViewModel(_customerPortal);
        TabFoodPanel.DataContext = _food;
        _food.OrderStatusChanged += message =>
        {
            _viewModel.AddNotification("Food order", message);
            _foodBanner = message;
            _foodBannerUntil = Environment.TickCount64 + 10_000;
            RefreshUi();
        };
        _ipcClient.OnMessageReceived += msg =>
        {
            _customerPortal.OnMessage(msg);
            Dispatcher.Invoke(() =>
            {
                // A gaming session ended (active -> LOCK): the Agent signed the customer out; show a clean form.
                if (msg.MessageType is "UNLOCK" or "TIMESYNC") _customerSessionWasActive = true;
                else if (msg.MessageType == "LOCK" && _customerSessionWasActive) { _customerSessionWasActive = false; _customerAccount.ResetForNextCustomer(); _food.Reset(); }
                if (msg.MessageType == "ADMIN_LINK")
                {
                    _adminLinkConnected = msg.PayloadJson == "true";
                    _maintenanceWindow?.SetAdminLink(_adminLinkConnected);
                }
                if (msg.MessageType == "MAINTENANCE_RESULT")
                {
                    _maintenanceWindow?.ReceiveResult(msg.RequestId, msg.PayloadJson == "true");
                    _recoveryWindow?.ReceiveMaintenanceAuthResult(msg.RequestId, msg.PayloadJson == "true");
                }
                if (msg.MessageType == "CONFIG_REFRESHED")
                {
                    TryApplyBranding(msg.PayloadJson);
                    _viewModel.AddNotification("System", "Station configuration synchronized.");
                    RefreshUi();
                    return;
                }
                if (msg.MessageType == "TIMER_SETTINGS")
                {
                    ApplyTimerSettings(msg.PayloadJson);
                    RefreshUi();
                    return;
                }
                if (msg.MessageType == "GAME_CATALOG")
                {
                    try { _gameCatalog.Replace(JsonSerializer.Deserialize<List<ApprovedGameLaunchDto>>(msg.PayloadJson ?? "[]") ?? []); }
                    catch (JsonException) { _gameCatalog.Replace([]); }
                    RefreshFeaturedGames();
                    RefreshUi();
                    return;
                }

                var announced = _stateMachine.CounterMessageSequence;
                if (_stateMachine.ApplyIpcMessage(msg))
                {
                    if (_stateMachine.CounterMessageSequence != announced)
                        _viewModel.AddNotification("Counter Message", _stateMachine.NotificationMessage);
                    if (_stateMachine.UiState is CompanionUiState.Active or CompanionUiState.Paused)
                        _maintenanceWindow?.Close();
                    RefreshUi();
                    _ = SendKioskObservationAsync();
                }
            });
        };

        _ipcClient.ObservationProvider = _ => Dispatcher.Invoke(CaptureObservedUiSnapshot);

        _ipcClient.OnCommandReceived += async msg => await Dispatcher.InvokeAsync(() =>
        {
            if (msg.MessageType == "UI_PING") return true;
            if (msg.MessageType == "LAUNCH_GAME")
            {
                if (StandaloneGameLauncher.ReadRequestedGame(msg.PayloadJson) is not { } gameId ||
                    _gameLauncher.Launch(gameId) != GameLaunchResult.Started)
                    return false;
                _viewModel.RecordGameLaunched(gameId);
                return true;
            }
            if (msg.MessageType is not ("LOCK" or "UNLOCK" or "PLAYER_MESSAGE" or "MAINTENANCE_MODE")) return false;
            var announcedMessages = _stateMachine.CounterMessageSequence;
            if (!_stateMachine.ApplyIpcMessage(msg)) return false;
            if (_stateMachine.CounterMessageSequence != announcedMessages)
                _viewModel.AddNotification("Counter Message", _stateMachine.NotificationMessage);
            RefreshUi();
            // "Displayed" is reported only when a surface that carries the message is actually on screen.
            return msg.MessageType != "PLAYER_MESSAGE" || _stateMachine.CounterMessage == null || IsCounterMessageOnScreen();
        });

        _ipcClient.Start();
        RefreshUi();
    }

    /// <summary>Admin timer settings from the Agent (replayed after a Lock Screen restart); unusable values fall back to defaults.</summary>
    private void ApplyTimerSettings(string? payloadJson)
    {
        try
        {
            _timerSettings = TimerSettingsRules.Normalize(JsonSerializer.Deserialize<TimerSettingsDto>(payloadJson ?? "null",
                new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        }
        catch (JsonException) { _timerSettings = new TimerSettingsDto(); }
        _warnings.Configure(_timerSettings.WarningMinutes);
        _quickHudWindow?.ApplySettings(_timerSettings);
        _hotkey?.Register(_timerSettings.HudShortcut);
    }

    /// <summary>The player's shortcut (Ctrl+Shift+G by default) shows or hides the floating timer during a session.</summary>
    private void ToggleHudByShortcut()
    {
        if (_stateMachine.UiState != CompanionUiState.Active) return;
        _hudHiddenByPlayer = !_hudHiddenByPlayer;
        if (!_hudHiddenByPlayer && _quickHudWindow?.Mode == QuickHudWindow.HudMode.Minimized)
            _quickHudWindow.SetMode(QuickHudWindow.HudMode.Compact);
        RefreshUi();
    }

    private void TryApplyBranding(string? payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson)) return;
        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("displayName", out var prop) &&
                prop.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(prop.GetString()))
            {
                _viewModel.CafeName = $"GAMING CAFE • {prop.GetString()!.Trim().ToUpperInvariant()}";
            }
        }
        catch (JsonException) { }
    }

    private LockScreenObservationSnapshot CaptureObservedUiSnapshot()
    {
        string state = UiObservationPolicy.Evaluate(_stateMachine.UiState, IsLoaded, IsVisible,
            LockOverlayPanel.Visibility == Visibility.Visible, ActiveHudPanel.Visibility == Visibility.Visible,
            WindowState == WindowState.Maximized, Topmost);
        bool verified = state is "LOCKED" or "UNLOCKED";
        return new LockScreenObservationSnapshot(state, _stateMachine.IsAdministrativeLock, true, DateTime.UtcNow, verified, "LOCKSCREEN_UI");
    }

    private Task SendKioskObservationAsync() =>
        _ipcClient.SendMessageAsync(new LockScreenIpcMessage
        {
            MessageType = "KIOSK_OBSERVATION",
            Observation = CaptureObservedUiSnapshot(),
            TimestampUtc = DateTime.UtcNow
        });

    private void RefreshUi()
    {
        var presentation = _viewModel.ResolvePresentation(_stateMachine);
        if (_keyboardHook != null) _keyboardHook.Enforce = KeyboardLockdownPolicy.IsEnforcing(_stateMachine.UiState);

        TxtCafeBrand.Text = _viewModel.CafeName;
        TxtClock.Text = DateTime.Now.ToString("HH:mm");
        TxtPcName.Text = $"STATION: {_stateMachine.PcName}";
        TxtDashStationLabel.Text = _stateMachine.PcName;
        TxtCustomerName.Text = _stateMachine.CustomerName;
        TxtSessionStatus.Text = presentation.BadgeText;
        TxtScreenHeading.Text = presentation.Heading;
        TxtEnrollmentStatus.Text = $"Enrollment: {_stateMachine.EnrollmentStatusText}";
        bool showRecoveryHint = _stateMachine.IsRecoveryRequired && _stateMachine.UiState == CompanionUiState.Locked;
        string? counterMessage = _stateMachine.CounterMessage;
        TxtCounterMessage.Text = counterMessage ?? string.Empty;
        CounterMessagePanel.Visibility = counterMessage == null ? Visibility.Collapsed : Visibility.Visible;
        TxtNotificationBanner.Text = showRecoveryHint
            ? "Setup Recovery Verification Required: Click 'Admin Recovery' (top right), unlock with your Maintenance Password, then click 'Close & Relock' to activate kiosk protection."
            : _stateMachine.UiState == CompanionUiState.Locked &&
              (presentation.ScreenState is LockScreenScreenState.AvailablePc or LockScreenScreenState.CustomerLogin ||
               _stateMachine.NotificationMessage.StartsWith("Counter message:", StringComparison.Ordinal))
                ? presentation.GuidanceText
                : _stateMachine.NotificationMessage;

        bool hasCounterMessage = counterMessage != null;
        string? foodNews = _foodBanner != null && Environment.TickCount64 < _foodBannerUntil ? _foodBanner : null;
        var notification = _notificationPolicy.Update(_stateMachine.SessionId, _stateMachine.UiState,
            _stateMachine.RemainingSeconds, Environment.TickCount64);
        // The 15/10-minute popups of the older policy are replaced by the Admin-configured schedule (15, 10, 5, 4, 3, 2, 1 by default).
        if (notification is SessionNotificationMode.Warning15Minutes or SessionNotificationMode.Warning10Minutes)
            notification = SessionNotificationMode.Hidden;
        if (_warnings.Update(_stateMachine.SessionId, _stateMachine.UiState, _stateMachine.RemainingSeconds) is int warnMinutes)
        {
            _shownWarningMinutes = warnMinutes;
            _warningVisibleUntil = Environment.TickCount64 + _timerSettings.WarningDisplaySeconds * 1000L;
        }
        if (_stateMachine.UiState != CompanionUiState.Active || Environment.TickCount64 >= _warningVisibleUntil) _shownWarningMinutes = null;
        string? warningText = _shownWarningMinutes is int m
            ? $"{(m == 1 ? "1 minute" : $"{m} minutes")} left in your session. The PC locks automatically when time runs out."
            : null;
        bool showTimer = notification != SessionNotificationMode.Hidden || warningText != null;
        TxtHudWarning.Text = warningText ?? (notification == SessionNotificationMode.Countdown ? "Your session is ending soon." : string.Empty);
        TxtHudWarning.Visibility = showTimer ? Visibility.Visible : Visibility.Collapsed;
        TxtHudTimer.Visibility = showTimer ? Visibility.Visible : Visibility.Collapsed;
        BtnHudExtension.Visibility = showTimer ? Visibility.Visible : Visibility.Collapsed;
        string? overlayMessage = hasCounterMessage ? $"Counter message: {counterMessage}" : _stateMachine.ExtensionNotice ?? foodNews;
        TxtHudNotification.Text = overlayMessage ?? string.Empty;
        TxtHudNotification.Visibility = overlayMessage != null ? Visibility.Visible : Visibility.Collapsed;

        string timeText = _stateMachine.FormatRemainingTime();
        TxtRemainingTime.Text = timeText;
        TxtHudTimer.Text = timeText;
        TxtSidebarTimer.Text = timeText;
        TxtDashRemainingTime.Text = timeText;
        TxtHudCustomer.Text = $"{_stateMachine.PcName} • {_stateMachine.CustomerName}";
        TxtDashPlayerBadge.Text = _stateMachine.CustomerName;
        TxtDashSessionPlayer.Text = _stateMachine.CustomerName;
        TxtDashSessionMeta.Text = $"Station {_stateMachine.PcName} • Allocated: {_stateMachine.AllocatedDurationMinutes} min";
        TxtAccountSummary.Text = $"Seat: {_stateMachine.PcName} | Player: {_stateMachine.CustomerName} | Remaining: {timeText}";

        bool connected = _stateMachine.IsIpcConnected;
        string ipcStatus = connected ? "Station service: Connected" : "Station service: Reconnecting";
        string backendStatus = _stateMachine.ServerStatusText;
        TxtConnectionStatus.Text = TxtHudIpcStatus.Text = ipcStatus;
        TxtBackendConnectionStatus.Text = TxtHudBackendStatus.Text = backendStatus;
        var guidance = _stateMachine.ConnectionGuidance;
        TxtConnectionGuidance.Text = TxtHudConnectionGuidance.Text = guidance ?? string.Empty;
        TxtConnectionGuidance.Visibility = TxtHudConnectionGuidance.Visibility =
            guidance == null ? Visibility.Collapsed : Visibility.Visible;
        var connBrush = connected
            ? new SolidColorBrush(Color.FromRgb(34, 197, 94))
            : new SolidColorBrush(Color.FromRgb(245, 158, 11));
        ConnectionDot.Fill = connBrush;
        HudConnDot.Fill = connBrush;

        bool canToggleLogin = presentation.ScreenState is LockScreenScreenState.AvailablePc or LockScreenScreenState.CustomerLogin;
        LockModeSwitchPanel.Visibility = canToggleLogin ? Visibility.Visible : Visibility.Collapsed;
        bool loginShown = presentation.ScreenState == LockScreenScreenState.CustomerLogin;
        LoginCheckInCard.Visibility = loginShown ? Visibility.Visible : Visibility.Collapsed;
        WelcomeCard.Visibility = canToggleLogin && !loginShown ? Visibility.Visible : Visibility.Collapsed;
        BtnViewAvailable.Tag = loginShown ? null : "Selected";
        BtnViewCheckIn.Tag = loginShown ? "Selected" : null;
        // The time well matters only while a session exists (paused, expired, awaiting the counter).
        RemainingWell.Visibility = _stateMachine.SessionId != Guid.Empty ? Visibility.Visible : Visibility.Collapsed;
        FeaturedGamesSection.Visibility = FeaturedGamesPanel.Children.Count > 0 && canToggleLogin ? Visibility.Visible : Visibility.Collapsed;

        bool maintenance = _stateMachine.UiState == CompanionUiState.Maintenance;
        bool active = _stateMachine.UiState == CompanionUiState.Active;
        if (!active) _showGameLibrary = false;
        bool showNotification = active && (showTimer || overlayMessage != null || guidance != null);
        MaintenancePanel.Visibility = maintenance ? Visibility.Visible : Visibility.Collapsed;
        GameLibraryPanel.Visibility = active && _showGameLibrary ? Visibility.Visible : Visibility.Collapsed;

        if (active || maintenance)
        {
            LockOverlayPanel.Visibility = Visibility.Collapsed;
            ActiveHudPanel.Visibility = maintenance || _showGameLibrary ? Visibility.Collapsed : Visibility.Visible;
            WindowState = WindowState.Normal;
            if (_showGameLibrary)
            {
                // The Player Hub uses most of the screen while the game keeps running behind it.
                Width = Math.Max(960, SystemParameters.WorkArea.Width * 0.86);
                Height = Math.Max(640, SystemParameters.WorkArea.Height * 0.86);
                Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - Width) / 2;
                Top = SystemParameters.WorkArea.Top + (SystemParameters.WorkArea.Height - Height) / 2;
                Topmost = false;
            }
            else if (maintenance)
            {
                Width = SystemParameters.WorkArea.Width;
                Height = 54;
                Left = SystemParameters.WorkArea.Left;
                Top = SystemParameters.WorkArea.Top;
                Topmost = true;
            }
            else
            {
                Width = 280;
                Height = 110;
                Left = SystemParameters.WorkArea.Right - Width - 16;
                Top = SystemParameters.WorkArea.Top + 14;
                Topmost = true;
            }
            TxtHudTimer.Foreground = _stateMachine.RemainingSeconds <= 300 ? CriticalBrush : Lime;
        }
        else
        {
            ActiveHudPanel.Visibility = Visibility.Collapsed;
            LockOverlayPanel.Visibility = Visibility.Visible;
            Left = 0;
            Top = 0;
            Width = SystemParameters.PrimaryScreenWidth;
            Height = SystemParameters.PrimaryScreenHeight;
            WindowState = WindowState.Maximized;
            Topmost = true;

            var statusColor = (Color)ColorConverter.ConvertFromString(presentation.AccentHex);
            TxtSessionStatus.Foreground = new SolidColorBrush(statusColor);
            StatusPill.BorderBrush = new SolidColorBrush(statusColor);
            BtnRequestExtension.Visibility = presentation.CanRequestExtension ? Visibility.Visible : Visibility.Collapsed;
        }

        _multiMonitor.Synchronize(presentation.RequiresLockOverlay, _stateMachine.PcName, presentation.Heading, presentation.GuidanceText);

        _extendWindow?.ShowCounterRequest(_stateMachine.ExtensionRequestPending, _stateMachine.ExtensionNotice);
        UpdateActiveOverlays(active, showNotification, timeText, guidance, overlayMessage, hasCounterMessage, notification, warningText);

        if (IsLoaded && !active && !IsVisible)
        {
            Show();
            if (!maintenance) HoldForeground();
        }
        else if (IsLoaded && !active && !maintenance)
        {
            Topmost = true;
            HoldForeground();
        }
        else if (IsLoaded && active && IsVisible && !_showGameLibrary)
            Hide();

        if (_showGameLibrary)
            RefreshDashboardWorkspace();
    }

    /// <summary>Keeps the locked kiosk in front without taking the keyboard away from a dialog it owns.</summary>
    private void HoldForeground()
    {
        var dialog = OwnedWindows.OfType<Window>().LastOrDefault(window => window.IsVisible && window.ShowActivated);
        switch (KioskFocusPolicy.Decide(dialog != null, ForegroundIsThisProcess()))
        {
            case KioskFocusAction.ActivateKiosk: Activate(); break;
            case KioskFocusAction.ActivateDialog: dialog!.Activate(); break;
        }
    }

    private static bool ForegroundIsThisProcess()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return false;
        _ = GetWindowThreadProcessId(foreground, out var processId);
        return processId == (uint)Environment.ProcessId;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    private bool IsCounterMessageOnScreen() =>
        CounterMessagePanel.IsVisible || _notificationWindow is { IsVisible: true };

    private void DismissCounterMessage()
    {
        _stateMachine.DismissCounterMessage();
        RefreshUi();
    }

    private void BtnDismissCounterMessage_Click(object sender, RoutedEventArgs e) => DismissCounterMessage();

    private void UpdateActiveOverlays(
        bool active,
        bool showNotification,
        string timeText,
        string? guidance,
        string? overlayMessage,
        bool hasCounterMessage,
        SessionNotificationMode notification,
        string? warningText)
    {
        if (active && _stateMachine.SessionId != _hudSessionId)
        {
            // A new session: the timer appears automatically (unless the Admin turned that off) at the Admin's corner.
            _hudSessionId = _stateMachine.SessionId;
            _hudHiddenByPlayer = !_timerSettings.HudAutoShow;
        }
        if (!active) _hudSessionId = Guid.Empty;
        if (active && !_showGameLibrary && !_hudHiddenByPlayer)
        {
            if (_quickHudWindow == null)
            {
                _quickHudWindow = new QuickHudWindow();
                _quickHudWindow.ApplySettings(_timerSettings);
                _quickHudWindow.DashboardRequested += (_, _) => Dispatcher.Invoke(() => BtnHudGames_Click(this, new RoutedEventArgs()));
                _quickHudWindow.ExtensionRequested += (_, _) => Dispatcher.Invoke(() => BtnExtend_Click(this, new RoutedEventArgs()));
            }
            _quickHudWindow.BeginSession(_stateMachine.SessionId);
            _quickHudWindow.UpdateHud(_stateMachine.PcName, _stateMachine.CustomerName, timeText, _stateMachine.RemainingSeconds, _stateMachine.IsIpcConnected,
                DateTime.Now.AddSeconds(Math.Max(0, _stateMachine.RemainingSeconds)));
            if (!_quickHudWindow.IsVisible) _quickHudWindow.Show();
        }
        else if (_quickHudWindow?.IsVisible == true)
        {
            _quickHudWindow.Hide();
        }

        if (showNotification)
        {
            if (_notificationWindow == null)
            {
                _notificationWindow = new SessionNotificationWindow();
                _notificationWindow.ExtensionRequested += (_, _) => BtnExtend_Click(this, new RoutedEventArgs());
                _notificationWindow.DashboardRequested += (_, _) => BtnHudGames_Click(this, new RoutedEventArgs());
                _notificationWindow.MessageDismissed += (_, _) => DismissCounterMessage();
            }
            _notificationWindow.Update(_stateMachine.PcName, timeText, guidance,
                overlayMessage,
                notification, warningText, dismissible: hasCounterMessage);
            if (!_notificationWindow.IsVisible) _notificationWindow.Show();
        }
        else if (_notificationWindow?.IsVisible == true)
        {
            _notificationWindow.Hide();
        }
    }

    private void BtnSwitchAvailable_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.LoginModeRequested = false;
        RefreshUi();
    }

    private void BtnSwitchLogin_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.LoginModeRequested = true;
        RefreshUi();
    }

    private void BtnHudGames_Click(object sender, RoutedEventArgs e)
    {
        if (_stateMachine.UiState != CompanionUiState.Active) return;
        _showGameLibrary = true;
        RefreshUi();
        Show();
        Activate();
    }

    private void BtnCloseGames_Click(object sender, RoutedEventArgs e)
    {
        _showGameLibrary = false;
        RefreshUi();
    }

    private void NavGames_Click(object sender, RoutedEventArgs e) { _viewModel.ActiveTab = DashboardTab.Games; RefreshDashboardWorkspace(); }
    private void NavSession_Click(object sender, RoutedEventArgs e) { _viewModel.ActiveTab = DashboardTab.Session; RefreshDashboardWorkspace(); }
    private void NavNotifications_Click(object sender, RoutedEventArgs e) { _viewModel.ActiveTab = DashboardTab.Notifications; RefreshDashboardWorkspace(); }
    private void NavSupport_Click(object sender, RoutedEventArgs e) { _viewModel.ActiveTab = DashboardTab.Support; RefreshDashboardWorkspace(); }
    private void NavAccount_Click(object sender, RoutedEventArgs e) { _viewModel.ActiveTab = DashboardTab.Account; RefreshDashboardWorkspace(); }
    private void NavFood_Click(object sender, RoutedEventArgs e) { _viewModel.ActiveTab = DashboardTab.Food; RefreshDashboardWorkspace(); _ = _food.LoadAsync(); }

    /// <summary>Every 15 seconds while a session runs: fresh prices while the menu is open, and the kitchen's progress on open orders.</summary>
    private void RefreshFoodPeriodically()
    {
        if (_stateMachine.UiState != CompanionUiState.Active || Environment.TickCount64 < _nextFoodRefresh) return;
        _nextFoodRefresh = Environment.TickCount64 + 15_000;
        if (_showGameLibrary && _viewModel.ActiveTab == DashboardTab.Food) _ = _food.LoadAsync();
        else if (_food.HasOpenOrders) _ = _food.RefreshOrdersAsync();
    }

    private void NavWallet_Click(object sender, RoutedEventArgs e) { _viewModel.ActiveTab = DashboardTab.Wallet; RefreshDashboardWorkspace(); _ = _bill.LoadAsync(); }

    private void TxtGameSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        _viewModel.SearchQuery = TxtGameSearch.Text;
        TxtGameSearchPlaceholder.Visibility = string.IsNullOrEmpty(TxtGameSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        RefreshGameLibrary();
    }

    private void RefreshDashboardWorkspace()
    {
        TabGamesPanel.Visibility = _viewModel.ActiveTab == DashboardTab.Games ? Visibility.Visible : Visibility.Collapsed;
        TabSessionPanel.Visibility = _viewModel.ActiveTab == DashboardTab.Session ? Visibility.Visible : Visibility.Collapsed;
        TabNotificationsPanel.Visibility = _viewModel.ActiveTab == DashboardTab.Notifications ? Visibility.Visible : Visibility.Collapsed;
        TabSupportPanel.Visibility = _viewModel.ActiveTab == DashboardTab.Support ? Visibility.Visible : Visibility.Collapsed;
        TabAccountPanel.Visibility = _viewModel.ActiveTab == DashboardTab.Account ? Visibility.Visible : Visibility.Collapsed;
        TabWalletPanel.Visibility = _viewModel.ActiveTab == DashboardTab.Wallet ? Visibility.Visible : Visibility.Collapsed;
        TabFoodPanel.Visibility = _viewModel.ActiveTab == DashboardTab.Food ? Visibility.Visible : Visibility.Collapsed;
        NavBtnFood.Tag = _viewModel.ActiveTab == DashboardTab.Food ? "Selected" : null;
        NavBtnGames.Tag = _viewModel.ActiveTab == DashboardTab.Games ? "Selected" : null;
        NavBtnSession.Tag = _viewModel.ActiveTab == DashboardTab.Session ? "Selected" : null;
        NavBtnWallet.Tag = _viewModel.ActiveTab == DashboardTab.Wallet ? "Selected" : null;
        NavBtnNotifications.Tag = _viewModel.ActiveTab == DashboardTab.Notifications ? "Selected" : null;
        NavBtnSupport.Tag = _viewModel.ActiveTab == DashboardTab.Support ? "Selected" : null;
        NavBtnAccount.Tag = _viewModel.ActiveTab == DashboardTab.Account ? "Selected" : null;

        TxtDashTitle.Text = _viewModel.ActiveTab switch
        {
            DashboardTab.Games => "Approved Game Library",
            DashboardTab.Session => "Session & Remaining Time",
            DashboardTab.Notifications => "Announcements & Alerts",
            DashboardTab.Support => "Customer Support",
            DashboardTab.Account => "Account & Station Summary",
            DashboardTab.Wallet => "Wallet & Current Bill",
            DashboardTab.Food => "Food & Drinks",
            _ => "Gaming Dashboard"
        };

        if (_viewModel.ActiveTab == DashboardTab.Games)
            RefreshGameLibrary();
        else if (_viewModel.ActiveTab == DashboardTab.Notifications)
            RefreshNotificationsFeed();
    }

    private void RefreshNotificationsFeed()
    {
        NotificationsFeedPanel.Children.Clear();
        var items = _viewModel.Notifications;
        if (items.Count == 0)
        {
            NotificationsFeedPanel.Children.Add(new TextBlock
            {
                Text = "No announcements yet during this session.",
                Foreground = MutedBrush,
                FontSize = 13
            });
            return;
        }

        foreach (var item in items)
        {
            NotificationsFeedPanel.Children.Add(new Border
            {
                Background = CardBrush,
                BorderBrush = BorderLine,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(0, 0, 0, 8),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = $"{item.Category} • {item.Timestamp:HH:mm:ss}", FontSize = 11, Foreground = Lime, FontWeight = FontWeights.SemiBold },
                        new TextBlock { Text = item.Message, FontSize = 13.5, Foreground = TextBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) }
                    }
                }
            });
        }
    }

    private void RefreshGameLibrary()
    {
        var allGames = _gameCatalog.List();
        CategoryTabsPanel.Children.Clear();
        foreach (var category in _viewModel.BuildCategoryTabs(allGames))
        {
            bool selected = string.Equals(_viewModel.SelectedCategory, category, StringComparison.OrdinalIgnoreCase);
            var pill = new Button
            {
                Content = category,
                Margin = new Thickness(0, 0, 8, 0),
                Padding = new Thickness(12, 6, 12, 6),
                Cursor = Cursors.Hand,
                Foreground = selected ? LimeText : TextBrush,
                Background = selected ? Lime : CardBrush,
                BorderBrush = BorderLine,
                BorderThickness = new Thickness(1),
                FontWeight = selected ? FontWeights.Bold : FontWeights.Normal
            };
            pill.Click += (_, _) => { _viewModel.SelectedCategory = category; RefreshGameLibrary(); };
            CategoryTabsPanel.Children.Add(pill);
        }

        GameLibraryList.Children.Clear();
        var filtered = _viewModel.FilterGames(allGames);
        TxtGameLibraryStatus.Text = allGames.Count == 0
            ? "No approved games are available for this station yet. Ask counter staff for help."
            : filtered.Count == 0
                ? "No games match your current search or filter."
                : $"Showing {filtered.Count} approved title(s) for {_stateMachine.PcName}.";

        foreach (var game in filtered)
        {
            GameLibraryList.Children.Add(BuildGameCard(game));
        }
    }

    /// <summary>A cover tile: approved artwork (or a lettered placeholder), title, category and the launch / favourite actions.</summary>
    private Border BuildGameCard(GameCardViewModel game)
    {
        var cover = new Grid { Height = 220 };
        if (TryLoadArtwork(game.ArtworkDataUri) is { } artwork)
            cover.Children.Add(new Image { Source = artwork, Stretch = Stretch.UniformToFill });
        else
            cover.Children.Add(new Border
            {
                Background = new LinearGradientBrush(Color.FromRgb(0x1B, 0x22, 0x30), Color.FromRgb(0x10, 0x14, 0x1C), 90),
                Child = new TextBlock
                {
                    Text = game.Title.Length >= 2 ? game.Title[..2].ToUpperInvariant() : "GC",
                    Foreground = Lime, FontSize = 46, FontWeight = FontWeights.Black,
                    FontFamily = new FontFamily("Bahnschrift, Segoe UI"),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            });
        var fav = new Button
        {
            Content = game.IsFavorite ? "★" : "☆",
            Width = 34, Height = 34, Margin = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x09, 0x0B, 0x10)),
            Foreground = game.IsFavorite ? WarningBrush : TextBrush,
            BorderThickness = new Thickness(0), Cursor = Cursors.Hand, FontSize = 16,
            ToolTip = game.IsFavorite ? "Remove from favourites" : "Add to favourites"
        };
        fav.Click += (_, _) => { _viewModel.ToggleFavorite(game.GameId); RefreshGameLibrary(); };
        cover.Children.Add(fav);

        var play = new Button
        {
            Content = game.IsInstalled ? "PLAY" : "UNAVAILABLE",
            IsEnabled = game.IsInstalled,
            Style = (Style)FindResource(game.IsInstalled ? "EaPrimaryButton" : "EaGhostButton"),
            Padding = new Thickness(12, 8, 12, 8), FontSize = 13, Margin = new Thickness(0, 10, 0, 0)
        };
        play.Click += (_, _) => LaunchFromLibrary(game);

        var details = new StackPanel { Margin = new Thickness(14, 12, 14, 14) };
        details.Children.Add(new TextBlock { Text = game.Title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = TextBrush, TextTrimming = TextTrimming.CharacterEllipsis });
        details.Children.Add(new TextBlock
        {
            Text = $"{game.Category}{(string.IsNullOrWhiteSpace(game.Publisher) ? string.Empty : $" • {game.Publisher}")}",
            FontSize = 11.5, Foreground = MutedBrush, TextTrimming = TextTrimming.CharacterEllipsis
        });
        details.Children.Add(new TextBlock { Text = game.AvailabilityLabel, FontSize = 11.5, Foreground = game.IsInstalled ? SuccessBrush : WarningBrush });
        details.Children.Add(play);

        var body = new StackPanel();
        body.Children.Add(new Border { CornerRadius = new CornerRadius(14, 14, 0, 0), ClipToBounds = true, Child = cover });
        body.Children.Add(details);
        return new Border
        {
            Width = 196,
            Background = CardBrush,
            BorderBrush = BorderLine,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Margin = new Thickness(0, 0, 14, 14),
            Child = body
        };
    }

    /// <summary>Approved covers on the lock screen (read-only teaser; launching needs an active session).</summary>
    private void RefreshFeaturedGames()
    {
        FeaturedGamesPanel.Children.Clear();
        foreach (var game in _viewModel.FilterGames(_gameCatalog.List()).Take(6))
        {
            UIElement face = TryLoadArtwork(game.ArtworkDataUri) is { } art
                ? new Image { Source = art, Stretch = Stretch.UniformToFill }
                : new TextBlock { Text = game.Title.Length >= 2 ? game.Title[..2].ToUpperInvariant() : "GC", Foreground = Lime, FontSize = 30, FontWeight = FontWeights.Black, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var tile = new StackPanel { Width = 118, Margin = new Thickness(0, 0, 12, 12) };
            tile.Children.Add(new Border { Height = 156, CornerRadius = new CornerRadius(12), Background = ElevatedBrush, BorderBrush = BorderLine, BorderThickness = new Thickness(1), ClipToBounds = true, Child = face });
            tile.Children.Add(new TextBlock { Text = game.Title, Foreground = TextBrush, FontSize = 12, Margin = new Thickness(2, 6, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            FeaturedGamesPanel.Children.Add(tile);
        }
    }

    private static BitmapImage? TryLoadArtwork(string? dataUri)
    {
        if (string.IsNullOrWhiteSpace(dataUri) || !dataUri.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var separator = dataUri.IndexOf(',');
            if (separator < 0) return null;
            var bytes = Convert.FromBase64String(dataUri[(separator + 1)..]);
            if (bytes.Length is < 16 or > 1_000_000) return null;
            using var stream = new System.IO.MemoryStream(bytes, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or NotSupportedException or System.IO.IOException)
        {
            return null;
        }
    }

    private void LaunchFromLibrary(GameCardViewModel game)
    {
        var result = _gameLauncher.Launch(game.GameId);
        if (result == GameLaunchResult.Started)
        {
            _viewModel.RecordGameLaunched(game.GameId);
            _showGameLibrary = false;
            RefreshUi();
            return;
        }

        TxtGameLibraryStatus.Text = result switch
        {
            GameLaunchResult.NoActiveSession => "An active session is required to launch games.",
            GameLaunchResult.NotInstalled => $"{game.Title} is not installed on this station. Ask counter staff for help.",
            _ => $"{game.Title} could not be launched right now. Ask counter staff for help."
        };
    }

    private ExtendSessionWindow? _extendWindow;

    /// <summary>
    /// Add time: a signed-in customer pays from the wallet in the popup, which explains any reservation limit. Without a signed-in
    /// customer the popup offers the counter request (staff approval), as before.
    /// </summary>
    private void BtnExtend_Click(object sender, RoutedEventArgs e)
    {
        if (_extendWindow != null) { _extendWindow.Activate(); return; }
        _extendWindow = new ExtendSessionWindow(new ViewModels.CustomerExtensionViewModel(_customerPortal), () => _ipcClient.SendExtensionRequestAsync(30));
        if (IsVisible) _extendWindow.Owner = this;
        _extendWindow.Closed += (_, _) => _extendWindow = null;
        _extendWindow.ShowCounterRequest(_stateMachine.ExtensionRequestPending, _stateMachine.ExtensionNotice);
        _extendWindow.Show();
    }

    private void BtnSupportHelp_Click(object sender, RoutedEventArgs e)
    {
        TxtSupportConfirmation.Text = "No request was sent from this PC. Please speak with or signal the counter team.";
        TxtSupportConfirmation.Visibility = Visibility.Visible;
        _viewModel.AddNotification("Support", $"Customer support requested for {_stateMachine.PcName}.");
    }

    private void BtnAdminRecovery_Click(object sender, RoutedEventArgs e) => TriggerAdminRecovery();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (_preview) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.F12 && Keyboard.IsKeyDown(Key.RightCtrl) && Keyboard.IsKeyDown(Key.RightAlt) &&
            !Keyboard.IsKeyDown(Key.LeftAlt) && (Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Windows)) == 0)
        {
            e.Handled = true;
            if (!e.IsRepeat && _maintenanceWindow == null &&
                _stateMachine.UiState is CompanionUiState.Locked or CompanionUiState.Expired)
            {
                _maintenanceWindow = new MaintenanceWindow(_ipcClient) { Owner = this };
                _maintenanceWindow.SetAdminLink(_stateMachine.IsIpcConnected && _adminLinkConnected);
                try { _maintenanceWindow.ShowDialog(); }
                finally { _maintenanceWindow = null; }
            }
            return;
        }

        if (key == Key.F12 &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt)) ==
            (ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt))
        {
            TriggerAdminRecovery();
            e.Handled = true;
        }
    }

    private async void Relock_Click(object sender, RoutedEventArgs e)
    {
        Task<bool> send = _ipcClient.SendMessageAsync(new LockScreenIpcMessage { MessageType = "MAINTENANCE_RELOCK" });
        _stateMachine.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "LOCK" });
        RefreshUi();
        if (!await send)
            _ipcClient.Reconnect();
    }

    private void TriggerAdminRecovery()
    {
        if (_recoveryWindow != null) return;
        _recoveryWindow = new RecoveryCenterWindow(_ipcClient, _gameCatalog, _stateMachine, () =>
        {
            _allowExit = true;
            Close();
        })
        {
            Owner = this
        };
        try { _recoveryWindow.ShowDialog(); }
        finally { _recoveryWindow = null; }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_allowExit)
        {
            e.Cancel = true;
            return;
        }

        _countdownTimer.Stop();
        _hotkey?.Dispose();
        _keyboardHook?.Dispose();
        _notificationWindow?.Close();
        _quickHudWindow?.Close();
        _multiMonitor.Dispose();
        _ipcClient.Dispose();
    }
}
