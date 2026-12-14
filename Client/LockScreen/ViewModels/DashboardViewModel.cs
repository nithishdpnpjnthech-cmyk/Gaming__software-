using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using GamingCafe.LockScreen.Services;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.LockScreen.ViewModels;

public enum LockScreenScreenState
{
    Starting,
    Connecting,
    AwaitingApproval,
    AvailablePc,
    CustomerLogin,
    GuestSession,
    Paused,
    Expired,
    AdminLock,
    Revoked,
    ServerDisconnected,
    Maintenance,
    Updating,
    RecoveryRequired
}

public enum DashboardTab
{
    Games,
    Session,
    Notifications,
    Support,
    Account,
    Wallet,
    Food
}

public sealed record ScreenPresentation(
    LockScreenScreenState ScreenState,
    string BadgeText,
    string Heading,
    string GuidanceText,
    string AccentHex,
    bool RequiresLockOverlay,
    bool CanRequestExtension);

public sealed record GameCardViewModel(
    Guid GameId,
    string Title,
    string Category,
    string? Publisher,
    string? ArtworkDataUri,
    bool IsInstalled,
    bool IsFavorite,
    bool IsRecentlyPlayed,
    string AvailabilityLabel);

public sealed record NotificationEntry(
    DateTimeOffset Timestamp,
    string Category,
    string Message);

public sealed class DashboardViewModel : INotifyPropertyChanged
{
    private readonly IPlayerPreferencesStore _preferences;
    private readonly List<NotificationEntry> _notifications = [];
    private string _cafeName = "GAMING CAFE LOUNGE";
    private string _searchQuery = string.Empty;
    private string _selectedCategory = "All";
    private DashboardTab _activeTab = DashboardTab.Games;
    private bool _loginModeRequested;
    private bool _hasConnectedIpcOnce;

    public DashboardViewModel(IPlayerPreferencesStore? preferences = null)
    {
        _preferences = preferences ?? new PlayerPreferencesStore();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string CafeName
    {
        get => _cafeName;
        set
        {
            var next = string.IsNullOrWhiteSpace(value) ? "GAMING CAFE LOUNGE" : value.Trim();
            if (_cafeName == next) return;
            _cafeName = next;
            OnPropertyChanged();
        }
    }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            var next = value ?? string.Empty;
            if (_searchQuery == next) return;
            _searchQuery = next;
            OnPropertyChanged();
        }
    }

    public string SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            var next = string.IsNullOrWhiteSpace(value) ? "All" : value;
            if (_selectedCategory == next) return;
            _selectedCategory = next;
            OnPropertyChanged();
        }
    }

    public DashboardTab ActiveTab
    {
        get => _activeTab;
        set
        {
            if (_activeTab == value) return;
            _activeTab = value;
            OnPropertyChanged();
        }
    }

    public bool LoginModeRequested
    {
        get => _loginModeRequested;
        set
        {
            if (_loginModeRequested == value) return;
            _loginModeRequested = value;
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<NotificationEntry> Notifications
    {
        get
        {
            lock (_notifications)
                return _notifications.ToArray();
        }
    }

    public void AddNotification(string category, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        lock (_notifications)
        {
            if (_notifications.Count > 0 &&
                string.Equals(_notifications[0].Message, message, StringComparison.Ordinal))
                return;
            _notifications.Insert(0, new NotificationEntry(DateTimeOffset.Now, category, message.Trim()));
            if (_notifications.Count > 40)
                _notifications.RemoveRange(40, _notifications.Count - 40);
        }
        OnPropertyChanged(nameof(Notifications));
    }

    public void MarkIpcConnected()
    {
        _hasConnectedIpcOnce = true;
    }

    public ScreenPresentation ResolvePresentation(LockScreenStateMachine stateMachine) =>
        ResolveScreenPresentation(
            stateMachine.UiState,
            stateMachine.IsIpcConnected,
            _hasConnectedIpcOnce,
            stateMachine.BackendConnectionState,
            stateMachine.Enrollment,
            stateMachine.IsAdministrativeLock,
            stateMachine.IsUpdating,
            stateMachine.IsRecoveryRequired,
            stateMachine.CustomerName,
            _loginModeRequested);

    public static ScreenPresentation ResolveScreenPresentation(
        CompanionUiState uiState,
        bool isIpcConnected,
        bool hasConnectedIpcOnce,
        AgentBackendConnectionState backendState,
        DeviceEnrollmentSnapshot? enrollment,
        bool isAdministrativeLock,
        bool isUpdating,
        bool isRecoveryRequired,
        string customerName,
        bool loginModeRequested)
    {
        if (isUpdating)
        {
            return new(
                LockScreenScreenState.Updating,
                "UPDATING",
                "Updating Station Software",
                "Installing a verified client update. Please wait while your station restarts protection.",
                "#F59E0B",
                RequiresLockOverlay: true,
                CanRequestExtension: false);
        }

        if (isRecoveryRequired)
        {
            return new(
                LockScreenScreenState.RecoveryRequired,
                "RECOVERY",
                "Recovery Required",
                "This gaming PC requires staff inspection before customer sessions can begin.",
                "#E11D48",
                RequiresLockOverlay: true,
                CanRequestExtension: false);
        }

        if (uiState == CompanionUiState.Maintenance)
        {
            return new(
                LockScreenScreenState.Maintenance,
                "MAINTENANCE",
                "Maintenance Mode Active",
                "Technician session authorized. Customer controls are unlocked for maintenance.",
                "#F59E0B",
                RequiresLockOverlay: false,
                CanRequestExtension: false);
        }

        if (uiState == CompanionUiState.Active)
        {
            bool isGuest = IsGuestName(customerName);
            return new(
                isGuest ? LockScreenScreenState.GuestSession : LockScreenScreenState.CustomerLogin,
                isGuest ? "GUEST SESSION" : "ACTIVE SESSION",
                isGuest ? "Guest Gaming Session" : $"Welcome, {customerName}",
                "Your session timer is running. Open the Gaming Dashboard anytime from the top-right HUD.",
                "#22C55E",
                RequiresLockOverlay: false,
                CanRequestExtension: true);
        }

        if (uiState == CompanionUiState.Paused)
        {
            return new(
                LockScreenScreenState.Paused,
                "PAUSED",
                "Session Paused",
                "Your remaining session time is saved safely while paused by cafe staff.",
                "#F59E0B",
                RequiresLockOverlay: true,
                CanRequestExtension: true);
        }

        if (uiState == CompanionUiState.Expired)
        {
            return new(
                LockScreenScreenState.Expired,
                "TIME UP",
                "Session Ended",
                "Your time has reached 00:00:00. Request more time below or check in at the counter.",
                "#E11D48",
                RequiresLockOverlay: true,
                CanRequestExtension: true);
        }

        if (!isIpcConnected)
        {
            return hasConnectedIpcOnce
                ? new(
                    LockScreenScreenState.ServerDisconnected,
                    "RECONNECTING",
                    "Station Service Interrupted",
                    "Reconnecting to local station protection automatically. Please wait a moment.",
                    "#F59E0B",
                    RequiresLockOverlay: true,
                    CanRequestExtension: false)
                : new(
                    LockScreenScreenState.Starting,
                    "STARTING",
                    "Starting Gaming Station",
                    "Initializing security protection and preparing your seat.",
                    "#F59E0B",
                    RequiresLockOverlay: true,
                    CanRequestExtension: false);
        }

        if (enrollment is { IsAvailable: true })
        {
            if (enrollment.RegistrationStatus is RegistrationStatuses.Rejected or RegistrationStatuses.Revoked ||
                (enrollment.IsAuthorizationDenied && enrollment.RegistrationStatus != RegistrationStatuses.Pending &&
                 enrollment.RegistrationStatus != null && enrollment.CredentialStatus is CredentialStatuses.Revoked or CredentialStatuses.Expired))
            {
                return new(
                    LockScreenScreenState.Revoked,
                    "SUSPENDED",
                    "Station Authorization Suspended",
                    "Please contact cafe staff to authorize or re-enroll this gaming station.",
                    "#E11D48",
                    RequiresLockOverlay: true,
                    CanRequestExtension: false);
            }

            if (enrollment.RegistrationStatus == RegistrationStatuses.Pending)
            {
                return new(
                    LockScreenScreenState.AwaitingApproval,
                    "PENDING APPROVAL",
                    "Awaiting Counter Approval",
                    "This gaming PC is registered and waiting for counter staff approval.",
                    "#F59E0B",
                    RequiresLockOverlay: true,
                    CanRequestExtension: false);
            }
        }

        if (isAdministrativeLock)
        {
            return new(
                LockScreenScreenState.AdminLock,
                "ADMIN LOCKED",
                "Locked by Administrator",
                "This seat is locked by the counter team. Speak with staff when ready to play.",
                "#E11D48",
                RequiresLockOverlay: true,
                CanRequestExtension: false);
        }

        if (backendState == AgentBackendConnectionState.Connecting)
        {
            return new(
                LockScreenScreenState.Connecting,
                "CONNECTING",
                "Connecting to Cafe Server",
                "Syncing seat status and installed games with the central counter.",
                "#F59E0B",
                RequiresLockOverlay: true,
                CanRequestExtension: false);
        }

        if (backendState is AgentBackendConnectionState.Disconnected or AgentBackendConnectionState.Reconnecting or AgentBackendConnectionState.Unavailable)
        {
            return new(
                LockScreenScreenState.ServerDisconnected,
                "OFFLINE",
                "Counter Connection Offline",
                "Connection to the cafe counter server is temporarily interrupted. Retrying automatically.",
                "#F59E0B",
                RequiresLockOverlay: true,
                CanRequestExtension: false);
        }

        if (loginModeRequested)
        {
            return new(
                LockScreenScreenState.CustomerLogin,
                "CHECK IN",
                "Member & Guest Check-In",
                "Provide your member name or walk-in guest ticket at the cafe counter to unlock this seat immediately.",
                "#22C55E",
                RequiresLockOverlay: true,
                CanRequestExtension: false);
        }

        return new(
            LockScreenScreenState.AvailablePc,
            "AVAILABLE",
            "Station Ready for Play",
            "Visit the front counter with your station code or pick Guest Play to begin a session.",
            "#22C55E",
            RequiresLockOverlay: true,
            CanRequestExtension: false);
    }

    public IReadOnlyList<string> BuildCategoryTabs(IReadOnlyList<ApprovedGameLibraryEntry> games)
    {
        var tabs = new List<string> { "All", "Favorites", "Recent" };
        foreach (var category in games
            .Select(g => string.IsNullOrWhiteSpace(g.Category) ? "General" : g.Category.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase))
        {
            if (!tabs.Contains(category, StringComparer.OrdinalIgnoreCase))
                tabs.Add(category);
        }
        return tabs;
    }

    public IReadOnlyList<GameCardViewModel> FilterGames(IReadOnlyList<ApprovedGameLibraryEntry> games)
    {
        var recentOrder = _preferences.GetRecentIds();
        var recentSet = recentOrder.ToHashSet();
        var query = _searchQuery.Trim();

        var cards = games
            .Select(g =>
            {
                bool fav = _preferences.IsFavorite(g.GameId);
                bool recent = recentSet.Contains(g.GameId);
                string category = string.IsNullOrWhiteSpace(g.Category) ? "General" : g.Category.Trim();
                return new GameCardViewModel(
                    g.GameId,
                    g.Title,
                    category,
                    g.Publisher,
                    g.ArtworkDataUri,
                    g.IsInstalled,
                    fav,
                    recent,
                    g.IsInstalled ? "Installed • Ready" : "Not installed on this PC");
            })
            .Where(card =>
            {
                if (!string.IsNullOrEmpty(query))
                {
                    bool matched =
                        card.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        card.Category.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        (card.Publisher?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
                    if (!matched) return false;
                }

                return _selectedCategory switch
                {
                    "All" => true,
                    "Favorites" => card.IsFavorite,
                    "Recent" => card.IsRecentlyPlayed,
                    _ => string.Equals(card.Category, _selectedCategory, StringComparison.OrdinalIgnoreCase)
                };
            });

        if (string.Equals(_selectedCategory, "Recent", StringComparison.OrdinalIgnoreCase))
        {
            return cards
                .OrderBy(c =>
                {
                    int idx = IndexOfGuid(recentOrder, c.GameId);
                    return idx < 0 ? int.MaxValue : idx;
                })
                .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        return cards
            .OrderByDescending(c => c.IsFavorite)
            .ThenByDescending(c => c.IsInstalled)
            .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public bool ToggleFavorite(Guid gameId)
    {
        var result = _preferences.ToggleFavorite(gameId);
        OnPropertyChanged(nameof(SelectedCategory));
        return result;
    }

    public void RecordGameLaunched(Guid gameId)
    {
        _preferences.RecordLaunched(gameId);
        OnPropertyChanged(nameof(SelectedCategory));
    }

    private static int IndexOfGuid(IReadOnlyList<Guid> list, Guid target)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] == target) return i;
        }
        return -1;
    }

    private static bool IsGuestName(string? name) =>
        string.IsNullOrWhiteSpace(name) ||
        name.Trim().StartsWith("Guest", StringComparison.OrdinalIgnoreCase) ||
        name.Trim().Equals("Walk-In", StringComparison.OrdinalIgnoreCase);

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
