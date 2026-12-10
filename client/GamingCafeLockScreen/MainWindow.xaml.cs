using System;
using System.Collections.Generic;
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
    private readonly DashboardViewModel _viewModel = new();
    private readonly MultiMonitorOverlayManager _multiMonitor = new();
    private readonly LockScreenIpcClient _ipcClient = new();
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

    public MainWindow()
    {
        InitializeComponent();
        _gameLauncher = new StandaloneGameLauncher(_stateMachine, _gameCatalog);
        Loaded += (_, _) =>
        {
            RefreshUi();
            if (_stateMachine.IsIpcConnected)
                _ = SendKioskObservationAsync();
        };

        _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _countdownTimer.Tick += (_, _) =>
        {
            var previousState = _stateMachine.UiState;
            _stateMachine.TickOneSecond();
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

        _ipcClient.OnMessageReceived += msg =>
        {
            Dispatcher.Invoke(() =>
            {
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
                if (msg.MessageType == "GAME_CATALOG")
                {
                    try { _gameCatalog.Replace(JsonSerializer.Deserialize<List<ApprovedGameLaunchDto>>(msg.PayloadJson ?? "[]") ?? []); }
                    catch (JsonException) { _gameCatalog.Replace([]); }
                    RefreshUi();
                    return;
                }

                if (_stateMachine.ApplyIpcMessage(msg))
                {
                    if (msg.MessageType == "PLAYER_MESSAGE")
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
                try
                {
                    var request = JsonSerializer.Deserialize<GameLaunchRequest>(msg.PayloadJson ?? "");
                    if (request is { GameId: var gameId } && _gameLauncher.Launch(gameId) == GameLaunchResult.Started)
                    {
                        _viewModel.RecordGameLaunched(gameId);
                        return true;
                    }
                    return false;
                }
                catch (JsonException) { return false; }
            }
            if (msg.MessageType is not ("LOCK" or "UNLOCK" or "PLAYER_MESSAGE")) return false;
            if (!_stateMachine.ApplyIpcMessage(msg)) return false;
            if (msg.MessageType == "PLAYER_MESSAGE")
                _viewModel.AddNotification("Counter Message", _stateMachine.NotificationMessage);
            RefreshUi();
            return true;
        });

        _ipcClient.Start();
        RefreshUi();
    }

    private sealed class GameLaunchRequest { public Guid GameId { get; set; } }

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

        TxtCafeBrand.Text = _viewModel.CafeName;
        TxtPcName.Text = $"STATION: {_stateMachine.PcName}";
        TxtDashStationLabel.Text = _stateMachine.PcName;
        TxtCustomerName.Text = _stateMachine.CustomerName;
        TxtSessionStatus.Text = presentation.BadgeText;
        TxtScreenHeading.Text = presentation.Heading;
        TxtEnrollmentStatus.Text = $"Enrollment: {_stateMachine.EnrollmentStatusText}";
        bool showRecoveryHint = _stateMachine.IsRecoveryRequired && _stateMachine.UiState == CompanionUiState.Locked;
        TxtNotificationBanner.Text = showRecoveryHint
            ? "Setup Recovery Verification Required: Click 'Admin Recovery' (top right), unlock with your Maintenance Password, then click 'Close & Relock' to activate kiosk protection."
            : _stateMachine.UiState == CompanionUiState.Locked &&
              presentation.ScreenState is LockScreenScreenState.AvailablePc or LockScreenScreenState.CustomerLogin
                ? presentation.GuidanceText
                : _stateMachine.NotificationMessage;

        bool hasCounterMessage = _stateMachine.NotificationMessage.StartsWith("Counter message:", StringComparison.Ordinal);
        var notification = _notificationPolicy.Update(_stateMachine.SessionId, _stateMachine.UiState,
            _stateMachine.RemainingSeconds, Environment.TickCount64);
        bool showTimer = notification != SessionNotificationMode.Hidden;
        TxtHudWarning.Text = notification switch
        {
            SessionNotificationMode.Warning15Minutes => "About 15 minutes remaining.",
            SessionNotificationMode.Warning10Minutes => "About 10 minutes remaining.",
            SessionNotificationMode.Countdown => "Your session is ending soon.",
            _ => string.Empty
        };
        TxtHudWarning.Visibility = showTimer ? Visibility.Visible : Visibility.Collapsed;
        TxtHudTimer.Visibility = showTimer ? Visibility.Visible : Visibility.Collapsed;
        BtnHudExtension.Visibility = showTimer ? Visibility.Visible : Visibility.Collapsed;
        TxtHudNotification.Text = hasCounterMessage ? _stateMachine.NotificationMessage : string.Empty;
        TxtHudNotification.Visibility = hasCounterMessage ? Visibility.Visible : Visibility.Collapsed;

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
        string ipcStatus = connected ? "Agent IPC: Connected" : "Agent IPC: Reconnecting";
        string backendStatus = $"Backend: {_stateMachine.BackendConnectionState}";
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
        LoginCheckInCard.Visibility = presentation.ScreenState == LockScreenScreenState.CustomerLogin ? Visibility.Visible : Visibility.Collapsed;

        bool maintenance = _stateMachine.UiState == CompanionUiState.Maintenance;
        bool active = _stateMachine.UiState == CompanionUiState.Active;
        if (!active) _showGameLibrary = false;
        bool showNotification = active && (showTimer || hasCounterMessage || guidance != null);
        MaintenancePanel.Visibility = maintenance ? Visibility.Visible : Visibility.Collapsed;
        GameLibraryPanel.Visibility = active && _showGameLibrary ? Visibility.Visible : Visibility.Collapsed;

        if (active || maintenance)
        {
            LockOverlayPanel.Visibility = Visibility.Collapsed;
            ActiveHudPanel.Visibility = maintenance || _showGameLibrary ? Visibility.Collapsed : Visibility.Visible;
            WindowState = WindowState.Normal;
            if (_showGameLibrary)
            {
                Width = 940;
                Height = 640;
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
            TxtHudTimer.Foreground = _stateMachine.RemainingSeconds <= 300
                ? new SolidColorBrush(Color.FromRgb(225, 29, 72))
                : new SolidColorBrush(Color.FromRgb(34, 197, 94));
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

        UpdateActiveOverlays(active, showNotification, timeText, guidance, hasCounterMessage, notification);

        if (IsLoaded && !active && !IsVisible)
        {
            Show();
            if (!maintenance) Activate();
        }
        else if (IsLoaded && !active && !maintenance)
        {
            Topmost = true;
            Activate();
        }
        else if (IsLoaded && active && IsVisible && !_showGameLibrary)
            Hide();

        if (_showGameLibrary)
            RefreshDashboardWorkspace();
    }

    private void UpdateActiveOverlays(
        bool active,
        bool showNotification,
        string timeText,
        string? guidance,
        bool hasCounterMessage,
        SessionNotificationMode notification)
    {
        if (active && !_showGameLibrary)
        {
            if (_quickHudWindow == null)
            {
                _quickHudWindow = new QuickHudWindow();
                _quickHudWindow.DashboardRequested += (_, _) => Dispatcher.Invoke(() => BtnHudGames_Click(this, new RoutedEventArgs()));
                _quickHudWindow.ExtensionRequested += (_, _) => Dispatcher.Invoke(() => BtnExtend_Click(this, new RoutedEventArgs()));
            }
            _quickHudWindow.UpdateHud(_stateMachine.PcName, _stateMachine.CustomerName, timeText, _stateMachine.RemainingSeconds, _stateMachine.IsIpcConnected);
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
            }
            _notificationWindow.Update(_stateMachine.PcName, timeText, guidance,
                hasCounterMessage ? _stateMachine.NotificationMessage : null, notification);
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

        TxtDashTitle.Text = _viewModel.ActiveTab switch
        {
            DashboardTab.Games => "Approved Game Library",
            DashboardTab.Session => "Session & Remaining Time",
            DashboardTab.Notifications => "Announcements & Alerts",
            DashboardTab.Support => "Customer Support",
            DashboardTab.Account => "Account & Station Summary",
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
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                FontSize = 13
            });
            return;
        }

        foreach (var item in items)
        {
            NotificationsFeedPanel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(21, 25, 34)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(38, 47, 66)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 8),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = $"{item.Category} • {item.Timestamp:HH:mm:ss}", FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(245, 158, 11)), FontWeight = FontWeights.SemiBold },
                        new TextBlock { Text = item.Message, FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(241, 245, 249)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) }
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
                Foreground = Brushes.White,
                Background = selected
                    ? new SolidColorBrush(Color.FromRgb(225, 29, 72))
                    : new SolidColorBrush(Color.FromRgb(21, 25, 34)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(38, 47, 66)),
                BorderThickness = new Thickness(1)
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

    private Border BuildGameCard(GameCardViewModel game)
    {
        var row = new DockPanel { LastChildFill = true };

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var favBtn = new Button
        {
            Content = game.IsFavorite ? "★ Favorite" : "☆ Favorite",
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 0, 8, 0),
            Background = new SolidColorBrush(Color.FromRgb(28, 34, 48)),
            Foreground = game.IsFavorite ? new SolidColorBrush(Color.FromRgb(245, 158, 11)) : Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(38, 47, 66)),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand
        };
        favBtn.Click += (_, _) => { _viewModel.ToggleFavorite(game.GameId); RefreshGameLibrary(); };
        actions.Children.Add(favBtn);

        var playBtn = new Button
        {
            Content = game.IsInstalled ? "Launch" : "Unavailable",
            IsEnabled = game.IsInstalled,
            Padding = new Thickness(14, 6, 14, 6),
            Background = game.IsInstalled ? new SolidColorBrush(Color.FromRgb(225, 29, 72)) : new SolidColorBrush(Color.FromRgb(51, 65, 85)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            FontWeight = FontWeights.Bold,
            Cursor = game.IsInstalled ? Cursors.Hand : Cursors.Arrow
        };
        playBtn.Click += (_, _) => LaunchFromLibrary(game);
        actions.Children.Add(playBtn);
        DockPanel.SetDock(actions, Dock.Right);
        row.Children.Add(actions);

        var info = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (TryLoadArtwork(game.ArtworkDataUri) is { } artwork)
        {
            info.Children.Add(new Image { Source = artwork, Width = 48, Height = 48, Stretch = Stretch.UniformToFill, Margin = new Thickness(0, 0, 12, 0) });
        }
        else
        {
            info.Children.Add(new Border
            {
                Width = 48,
                Height = 48,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromRgb(28, 34, 48)),
                Margin = new Thickness(0, 0, 12, 0),
                Child = new TextBlock
                {
                    Text = game.Title.Length >= 2 ? game.Title[..2].ToUpperInvariant() : "GC",
                    Foreground = new SolidColorBrush(Color.FromRgb(225, 29, 72)),
                    FontWeight = FontWeights.Black,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
        }

        var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        meta.Children.Add(new TextBlock { Text = game.Title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        meta.Children.Add(new TextBlock
        {
            Text = $"{game.Category}{(string.IsNullOrWhiteSpace(game.Publisher) ? string.Empty : $" • {game.Publisher}")} • {game.AvailabilityLabel}",
            FontSize = 11.5,
            Foreground = game.IsInstalled ? new SolidColorBrush(Color.FromRgb(34, 197, 94)) : new SolidColorBrush(Color.FromRgb(245, 158, 11))
        });
        info.Children.Add(meta);
        row.Children.Add(info);

        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(21, 25, 34)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(38, 47, 66)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 8),
            Child = row
        };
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

    private async void BtnExtend_Click(object sender, RoutedEventArgs e)
    {
        bool sent = await _ipcClient.SendExtensionRequestAsync(30);
        MessageBox.Show(
            sent
                ? "Extension request (+30 min) sent to the counter. Please wait for approval."
                : "Unable to contact station service right now. Please try again or visit the counter.",
            "Extension Request",
            MessageBoxButton.OK,
            sent ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void BtnSupportHelp_Click(object sender, RoutedEventArgs e)
    {
        TxtSupportConfirmation.Text = "Staff assistance noted. Please speak with or signal the counter team for immediate help at your seat.";
        TxtSupportConfirmation.Visibility = Visibility.Visible;
        _viewModel.AddNotification("Support", $"Customer support requested for {_stateMachine.PcName}.");
    }

    private void BtnAdminRecovery_Click(object sender, RoutedEventArgs e) => TriggerAdminRecovery();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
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
        _notificationWindow?.Close();
        _quickHudWindow?.Close();
        _multiMonitor.Dispose();
        _ipcClient.Dispose();
    }
}
