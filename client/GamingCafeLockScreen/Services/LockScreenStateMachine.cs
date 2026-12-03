using System;
using System.Text.Json;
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
    public string PcName { get; }
    public CompanionUiState UiState { get; private set; } = CompanionUiState.Locked;
    public Guid SessionId { get; private set; } = Guid.Empty;
    public string CustomerName { get; private set; } = "No Active Session";
    public string SessionStatusText { get; private set; } = "LOCKED";
    public int RemainingSeconds { get; private set; }
    public int AllocatedDurationMinutes { get; private set; }
    public bool IsIpcConnected { get; private set; }
    public DateTimeOffset? MaintenanceExpiresAtUtc { get; private set; }
    public string NotificationMessage { get; private set; } = "Station Locked. Please contact the counter to start a session.";

    public LockScreenStateMachine(string? pcName = null)
    {
        PcName = string.IsNullOrWhiteSpace(pcName) ? Environment.MachineName : pcName;
    }

    public void SetConnectionState(bool connected)
    {
        IsIpcConnected = connected;
        if (!connected && UiState == CompanionUiState.Maintenance)
            ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "LOCK" });
    }

    public bool ApplyIpcMessage(LockScreenIpcMessage message)
    {
        if (message == null || string.IsNullOrWhiteSpace(message.MessageType))
            return false;

        var type = message.MessageType.Trim().ToUpperInvariant();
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
                    if (result == null || result.SessionId != SessionId) return false;
                    if (result.Status == "APPROVED") NotificationMessage = "Extension approved. The session timer will update shortly.";
                    else if (result.Status == "REJECTED") NotificationMessage = "Extension request rejected. Please contact the counter.";
                    else return false;
                    return true;
                }
                catch (JsonException) { return false; }

            case "LOCK":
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
                    if (!IsIpcConnected || lease == null || lease.ExpiresAtUtc <= DateTimeOffset.UtcNow)
                        return false;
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
                UiState = CompanionUiState.Active;
                SessionStatusText = "ACTIVE";
                ApplySyncPayload(sync);
                NotificationMessage = "Session active. Enjoy your game!";
                return true;

            case "PAUSE":
                UiState = CompanionUiState.Paused;
                SessionStatusText = "PAUSED";
                ApplySyncPayload(sync);
                NotificationMessage = "Session paused by administrator. Your remaining time is preserved.";
                return true;

            case "RESUME":
                UiState = CompanionUiState.Active;
                SessionStatusText = "ACTIVE";
                ApplySyncPayload(sync);
                NotificationMessage = "Session resumed.";
                return true;

            case "TIMESYNC":
                if (sync == null) return false;
                ApplySyncPayload(sync);
                if (string.Equals(sync.SessionStatus, "PAUSED", StringComparison.OrdinalIgnoreCase))
                {
                    UiState = CompanionUiState.Paused;
                    SessionStatusText = "PAUSED";
                }
                else if (string.Equals(sync.SessionStatus, "ACTIVE", StringComparison.OrdinalIgnoreCase))
                {
                    UiState = CompanionUiState.Active;
                    SessionStatusText = "ACTIVE";
                }
                return true;

            default:
                return false;
        }
    }

    public void TickOneSecond()
    {
        if (UiState == CompanionUiState.Maintenance && MaintenanceExpiresAtUtc <= DateTimeOffset.UtcNow)
            ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "LOCK" });

        if (UiState != CompanionUiState.Active)
            return;

        if (RemainingSeconds > 0)
        {
            RemainingSeconds--;
        }

        if (RemainingSeconds == 0)
        {
            UiState = CompanionUiState.Expired;
            SessionStatusText = "EXPIRED";
            NotificationMessage = "Your gaming session time has reached 00:00:00.";
        }
    }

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
}
