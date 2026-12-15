using System;
using System.Text.Json;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.LockScreen.Services;

public enum CompanionUiState
{
    Locked,
    Active,
    Paused,
    Expired,
    Maintenance
}

/// <summary>
/// Pure, UI-agnostic state machine for the GamingCafe Lock Screen Companion.
/// Processes IPC messages from GamingCafe_IPC and maintains synchronized session timers.
/// </summary>
public class LockScreenStateMachine
{
    private DeviceEnrollmentSnapshot? _enrollment;
    private bool _administrativeLock;
    private bool _isUpdating;
    private bool _isRecoveryRequired;
    private readonly Func<long> _monotonicMilliseconds;
    private long? _entitlementDeadline;

    public bool IsAdministrativeLock => _administrativeLock;
    public DeviceEnrollmentSnapshot? Enrollment => _enrollment;
    public bool IsUpdating => _isUpdating;
    public bool IsRecoveryRequired => _isRecoveryRequired;

    public string EnrollmentStatusText => !IsIpcConnected || _enrollment?.IsAvailable != true
        ? "Unavailable"
        : _enrollment.IsAuthorized || _enrollment.RegistrationStatus != "APPROVED"
            ? _enrollment.RegistrationStatus ?? "Unavailable"
            : "APPROVED ? Credential inactive";

    public string PcName { get; }
    public CompanionUiState UiState { get; private set; } = CompanionUiState.Locked;
    public Guid SessionId { get; private set; } = Guid.Empty;
    public string CustomerName { get; private set; } = "No Active Session";
    public string SessionStatusText { get; private set; } = "LOCKED";
    public int RemainingSeconds { get; private set; }
    public int AllocatedDurationMinutes { get; private set; }
    public bool IsIpcConnected { get; private set; }
    public DateTimeOffset? MaintenanceExpiresAtUtc { get; private set; }
    public AgentBackendConnectionState BackendConnectionState { get; private set; } = AgentBackendConnectionState.Unavailable;
    /// <summary>The server link as shown to players; the screen never uses internal component names.</summary>
    public string ServerStatusText => "Server: " + BackendConnectionState switch
    {
        AgentBackendConnectionState.Connected => "Connected",
        AgentBackendConnectionState.Connecting => "Connecting",
        AgentBackendConnectionState.Reconnecting => "Reconnecting",
        AgentBackendConnectionState.Disconnected => "Offline",
        _ => "Status unknown"
    };
    public string? ConnectionGuidance
    {
        get
        {
            if (_enrollment is { IsAuthorizationDenied: true } enrollment &&
                enrollment.RegistrationStatus != RegistrationStatuses.Pending)
            {
                return enrollment.RegistrationStatus switch
                {
                    RegistrationStatuses.Rejected => "Device approval was rejected. Contact the counter.",
                    RegistrationStatuses.Revoked => "Device approval was revoked. Contact the counter.",
                    _ => "Device authorization needs attention. Contact the counter."
                };
            }

            if (!IsIpcConnected) return "Local Agent connection lost. Retrying automatically.";
            if (_enrollment is { IsAvailable: true, RegistrationStatus: RegistrationStatuses.Pending })
                return "Waiting for device approval. Contact the counter.";

            return BackendConnectionState switch
            {
                AgentBackendConnectionState.Connected => null,
                AgentBackendConnectionState.Connecting => "Connecting to the server. Please wait.",
                AgentBackendConnectionState.Reconnecting => "Server connection interrupted. Reconnecting automatically.",
                AgentBackendConnectionState.Disconnected => "Server disconnected. The Agent will retry automatically.",
                _ => "Server status unavailable. Please wait or contact the counter."
            };
        }
    }

    public string NotificationMessage { get; private set; } = "Station Locked. Please contact the counter to start a session.";

    // A counter message is shown separately from the status banner: state syncs rewrite the banner every few seconds.
    public static readonly TimeSpan CounterMessageDuration = TimeSpan.FromSeconds(60);
    private string? _counterMessage;
    private long _counterMessageUntil;
    private Guid? _counterMessageId;
    public string? CounterMessage => _counterMessage != null && _monotonicMilliseconds() < _counterMessageUntil ? _counterMessage : null;
    /// <summary>Increases once per new message, so a retried delivery is not announced twice.</summary>
    public int CounterMessageSequence { get; private set; }
    public void DismissCounterMessage() => _counterMessage = null;

    // The answer to an "Add time" request. Shown in the in-game overlay, where the lock-screen banner is not visible.
    public static readonly TimeSpan ExtensionNoticeDuration = TimeSpan.FromSeconds(30);
    private string? _extensionNotice;
    private long _extensionNoticeUntil;
    public string? ExtensionNotice => _extensionNotice != null && _monotonicMilliseconds() < _extensionNoticeUntil ? _extensionNotice : null;
    public bool ExtensionRequestPending { get; private set; }

    private void Notify(string text)
    {
        NotificationMessage = text;
        _extensionNotice = text;
        _extensionNoticeUntil = _monotonicMilliseconds() + (long)ExtensionNoticeDuration.TotalMilliseconds;
    }

    public LockScreenStateMachine(string? pcName = null, Func<long>? monotonicMilliseconds = null)
    {
        PcName = string.IsNullOrWhiteSpace(pcName) ? Environment.MachineName : pcName;
        _monotonicMilliseconds = monotonicMilliseconds ?? (() => Environment.TickCount64);
    }

    public void SetConnectionState(bool connected)
    {
        IsIpcConnected = connected;
        if (!connected && UiState == CompanionUiState.Maintenance)
            ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "LOCK" });
        if (!connected) BackendConnectionState = AgentBackendConnectionState.Unavailable;
    }

    public bool ApplyIpcMessage(LockScreenIpcMessage message)
    {
        if (message == null || string.IsNullOrWhiteSpace(message.MessageType))
            return false;

        var type = message.MessageType.Trim().ToUpperInvariant();
        if (type == AgentBackendConnectionSnapshot.MessageType)
            return ApplyBackendConnection(message.PayloadJson);

        if (type == DeviceEnrollmentSnapshot.MessageType)
            return ApplyEnrollment(message.PayloadJson);

        if (type == "UPDATE_STATUS")
        {
            _isUpdating = ReadBoolFlag(message.PayloadJson, "isUpdating");
            return true;
        }

        if (type == "RECOVERY_STATUS")
        {
            _isRecoveryRequired = ReadBoolFlag(message.PayloadJson, "recoveryRequired");
            return true;
        }

        if (_enrollment?.IsAuthorizationDenied == true && type is "UNLOCK" or "RESUME" or "TIMESYNC" or "PAUSE" or "MAINTENANCE_MODE")
            return false;

        LockScreenTimeSyncPayload? sync = null;

        if (!string.IsNullOrWhiteSpace(message.PayloadJson))
        {
            try
            {
                sync = JsonSerializer.Deserialize<LockScreenTimeSyncPayload>(message.PayloadJson);
            }
            catch
            {
                // Ignore malformed payload; some messages like LOCK may carry a simple reason JSON
            }
        }

        switch (type)
        {
            case "EXTENSION_RESULT":
                try
                {
                    var result = JsonSerializer.Deserialize<ExtensionReviewNotificationDto>(message.PayloadJson ?? "");
                    if (result == null) return false;
                    // The Agent's answer to a request made from this screen: shown even after the session ended.
                    if (result.Status == "NOT_SENT")
                    {
                        ExtensionRequestPending = false;
                        Notify("Your extension request could not be sent. Please ask the counter to add time.");
                        return true;
                    }
                    if (result.SessionId != SessionId) return false;
                    if (result.Status == "REQUESTED") Notify($"Extension request (+{Math.Max(1, result.AdditionalMinutes)} min) sent to the counter. Waiting for approval.");
                    else if (result.Status == "APPROVED") Notify("Extension approved. The session timer will update shortly.");
                    else if (result.Status == "REJECTED") Notify("Extension request rejected. Please contact the counter.");
                    else return false;
                    ExtensionRequestPending = result.Status == "REQUESTED";
                    return true;
                }
                catch (JsonException) { return false; }

            case "PLAYER_MESSAGE":
                // The maintenance strip has no room for a message: report that it cannot be displayed.
                if (UiState == CompanionUiState.Maintenance) return false;
                try
                {
                    using var doc = JsonDocument.Parse(message.PayloadJson ?? "");
                    if (!doc.RootElement.TryGetProperty("message", out var msgEl) || msgEl.ValueKind != JsonValueKind.String)
                        return false;
                    var raw = msgEl.GetString()?.Trim();
                    if (string.IsNullOrWhiteSpace(raw)) return false;
                    var sanitized = new string(raw.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
                    if (string.IsNullOrWhiteSpace(sanitized)) return false;
                    if (sanitized.Length > 500) sanitized = sanitized[..500];
                    Guid? commandId = doc.RootElement.TryGetProperty("commandId", out var idElement) &&
                        idElement.ValueKind == JsonValueKind.String && idElement.TryGetGuid(out var parsedId) ? parsedId : null;
                    if (commandId != null && commandId == _counterMessageId) return true;
                    _counterMessageId = commandId;
                    _counterMessage = sanitized;
                    _counterMessageUntil = _monotonicMilliseconds() + (long)CounterMessageDuration.TotalMilliseconds;
                    CounterMessageSequence++;
                    NotificationMessage = $"Counter message: {sanitized}";
                    return true;
                }
                catch (JsonException) { return false; }

            case "LOCK":
                // A session ended: its message must not be left on screen for the next customer.
                if (SessionId != Guid.Empty)
                {
                    _counterMessage = null;
                    _extensionNotice = null;
                    ExtensionRequestPending = false;
                }
                _entitlementDeadline = null;
                _administrativeLock = HasAdministrativeLock(message.PayloadJson) || _administrativeLock;
                MaintenanceExpiresAtUtc = null;
                bool isExpiry = !string.IsNullOrWhiteSpace(message.PayloadJson) &&
                                message.PayloadJson.Contains("expired", StringComparison.OrdinalIgnoreCase);
                UiState = isExpiry ? CompanionUiState.Expired : CompanionUiState.Locked;
                SessionStatusText = isExpiry ? "EXPIRED" : "LOCKED";
                RemainingSeconds = 0;
                SessionId = Guid.Empty;
                CustomerName = "No Active Session";
                NotificationMessage = isExpiry
                    ? "Your gaming session has expired. Request an extension or contact the counter."
                    : "Station Locked. Please contact the counter to start a session.";
                return true;

            case "MAINTENANCE_MODE":
                try
                {
                    var lease = JsonSerializer.Deserialize<MaintenanceState>(message.PayloadJson ?? "null");
                    if (!IsIpcConnected || lease == null || lease.ExpiresAtUtc <= DateTimeOffset.UtcNow ||
                        (_administrativeLock && !lease.MayClearAdministrativeLock))
                        return false;
                    _administrativeLock = false;
                    MaintenanceExpiresAtUtc = lease.ExpiresAtUtc;
                    UiState = CompanionUiState.Maintenance;
                    SessionStatusText = "MAINTENANCE_MODE";
                    return true;
                }
                catch (JsonException)
                {
                    return false;
                }

            case "UNLOCK":
                if (!IsActiveEntitlement(sync) || (_administrativeLock && sync?.MayClearAdministrativeLock != true))
                    return false;
                _administrativeLock = false;
                UiState = CompanionUiState.Active;
                SessionStatusText = "ACTIVE";
                ApplySyncPayload(sync);
                SetDeadline();
                NotificationMessage = "Session active. Enjoy your game!";
                return true;

            case "PAUSE":
                _entitlementDeadline = null;
                UiState = CompanionUiState.Paused;
                SessionStatusText = "PAUSED";
                ApplySyncPayload(sync);
                NotificationMessage = "Session paused by administrator. Your remaining time is preserved.";
                return true;

            case "RESUME":
                if (!IsActiveEntitlement(sync) || (_administrativeLock && sync?.MayClearAdministrativeLock != true))
                    return false;
                _administrativeLock = false;
                UiState = CompanionUiState.Active;
                SessionStatusText = "ACTIVE";
                ApplySyncPayload(sync);
                SetDeadline();
                NotificationMessage = "Session resumed.";
                return true;

            case "TIMESYNC":
                if (!IsValidSessionSnapshot(sync) || _administrativeLock) return false;
                ApplySyncPayload(sync);
                if (string.Equals(sync!.SessionStatus, "PAUSED", StringComparison.OrdinalIgnoreCase))
                {
                    _entitlementDeadline = null;
                    UiState = CompanionUiState.Paused;
                    SessionStatusText = "PAUSED";
                }
                else if (string.Equals(sync.SessionStatus, "ACTIVE", StringComparison.OrdinalIgnoreCase))
                {
                    SetDeadline();
                    UiState = CompanionUiState.Active;
                    SessionStatusText = "ACTIVE";
                }
                return true;

            default:
                return false;
        }
    }

    private bool ApplyBackendConnection(string? payload)
    {
        if (!IsIpcConnected || string.IsNullOrWhiteSpace(payload)) return false;
        try
        {
            var snapshot = JsonSerializer.Deserialize<AgentBackendConnectionSnapshot>(payload);
            if (snapshot is null || !Enum.IsDefined(snapshot.State)) return false;
            BackendConnectionState = snapshot.State;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private bool ApplyEnrollment(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return false;

        DeviceEnrollmentSnapshot? snapshot;
        try
        {
            snapshot = JsonSerializer.Deserialize<DeviceEnrollmentSnapshot>(payload);
        }
        catch (JsonException)
        {
            return false;
        }

        if (snapshot is null) return false;
        _enrollment = snapshot.RegistrationStatus is not null || _enrollment is null
            ? snapshot
            : _enrollment with { IsAvailable = false };
        if (_enrollment.IsAuthorizationDenied)
        {
            _counterMessage = null;
            MaintenanceExpiresAtUtc = null;
            UiState = CompanionUiState.Locked;
            SessionStatusText = "LOCKED";
            SessionId = Guid.Empty;
            RemainingSeconds = 0;
            AllocatedDurationMinutes = 0;
            CustomerName = "No Active Session";
            NotificationMessage = "Device enrollment requires attention. Please contact the counter.";
        }
        else if (UiState == CompanionUiState.Locked && _enrollment.IsAuthorized)
        {
            NotificationMessage = "Station Locked. Please contact the counter to start a session.";
        }

        return true;
    }

    public void TickOneSecond()
    {
        if (UiState == CompanionUiState.Maintenance && MaintenanceExpiresAtUtc <= DateTimeOffset.UtcNow)
            ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "LOCK" });

        if (UiState != CompanionUiState.Active)
            return;

        if (_entitlementDeadline is long deadline)
        {
            var remainingMs = Math.Max(0, deadline - _monotonicMilliseconds());
            RemainingSeconds = Math.Min(Math.Max(0, RemainingSeconds - 1), (int)Math.Min(int.MaxValue, (remainingMs + 999) / 1000));
        }
        else RemainingSeconds = 0;

        if (RemainingSeconds == 0)
        {
            UiState = CompanionUiState.Expired;
            SessionStatusText = "EXPIRED";
            NotificationMessage = "Your gaming session time has reached 00:00:00.";
        }
    }

    private void SetDeadline() => _entitlementDeadline = _monotonicMilliseconds() + (long)RemainingSeconds * 1000;

    public string FormatRemainingTime()
    {
        int sec = Math.Max(0, RemainingSeconds);
        int h = sec / 3600;
        int m = (sec % 3600) / 60;
        int s = sec % 60;
        return $"{h:D2}:{m:D2}:{s:D2}";
    }

    private void ApplySyncPayload(LockScreenTimeSyncPayload? sync)
    {
        if (sync == null) return;
        if (sync.SessionId != Guid.Empty) SessionId = sync.SessionId;
        if (!string.IsNullOrWhiteSpace(sync.CustomerName)) CustomerName = sync.CustomerName;
        if (sync.AllocatedDurationMinutes > 0) AllocatedDurationMinutes = sync.AllocatedDurationMinutes;
        RemainingSeconds = Math.Max(0, sync.RemainingSeconds);
    }

    private static bool IsActiveEntitlement(LockScreenTimeSyncPayload? sync) => sync is { RemainingSeconds: > 0 } &&
        sync.SessionId != Guid.Empty && string.Equals(sync.SessionStatus, "ACTIVE", StringComparison.OrdinalIgnoreCase);

    private static bool IsValidSessionSnapshot(LockScreenTimeSyncPayload? sync) => sync is { RemainingSeconds: > 0 } &&
        sync.SessionId != Guid.Empty && (string.Equals(sync.SessionStatus, "ACTIVE", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(sync.SessionStatus, "PAUSED", StringComparison.OrdinalIgnoreCase));

    private static bool HasAdministrativeLock(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return false;
        try
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.TryGetProperty("administrativeLock", out var value) && value.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
    }

    private static bool ReadBoolFlag(string? payload, string propertyName)
    {
        if (string.IsNullOrWhiteSpace(payload)) return false;
        try
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
    }
}
