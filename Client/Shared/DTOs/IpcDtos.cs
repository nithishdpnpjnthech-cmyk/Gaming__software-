using System;
using GamingCafe.Shared.Constants;

namespace GamingCafe.Shared.DTOs;

public class LockScreenIpcMessage
{
    public string MessageType { get; set; } = string.Empty; // LOCK, UNLOCK, PAUSE, RESUME, TIMESYNC, EXTENSION_REQUEST, ADMIN_OVERRIDE
    public string? PayloadJson { get; set; }
    public Guid? CorrelationId { get; set; }
    public bool? Succeeded { get; set; }
    // A concise, non-sensitive explanation for a correlated command refusal.
    // This travels only over the authenticated local pipe and is persisted by
    // the Agent as command evidence; never place credentials or raw exception
    // messages here.
    public string? ErrorMessage { get; set; }
    public LockScreenObservationSnapshot? Observation { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public Guid RequestId { get; set; }
}

// MayClearAdministrativeLock: set only for maintenance that an administrator requested from the server.
public sealed record MaintenanceState(DateTimeOffset ExpiresAtUtc, bool MayClearAdministrativeLock = false);

public sealed record LockScreenObservationSnapshot(string State, bool AdministrativeLock, bool CompanionConnected,
    DateTime ObservedAtUtc, bool OverlayVerified = false, string? Source = null);

public sealed record MaintenanceAuditEvent(
    Guid EventId, Guid LocalDeviceId, string DeviceCode, Guid? DeviceId,
    DateTimeOffset TimestampUtc, string EventType, bool AdminLinkConnected,
    DateTimeOffset? StartedAtUtc = null, long? DurationSeconds = null);

public class LockScreenTimeSyncPayload
{
    public Guid SessionId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public int RemainingSeconds { get; set; }
    public int AllocatedDurationMinutes { get; set; }
    public string SessionStatus { get; set; } = string.Empty;
    // Only an authoritative session transition or an entitlement-checked admin
    // request may clear an administrative lock.  This travels with the IPC
    // message so a queued/stale timer update cannot make the companion active.
    public bool MayClearAdministrativeLock { get; set; }
}

public sealed record DeviceEnrollmentSnapshot(string? RegistrationStatus, string? CredentialStatus, bool IsAvailable)
{
    public const string MessageType = "ENROLLMENT_STATUS";

    public bool IsAuthorized => RegistrationStatus == RegistrationStatuses.Approved &&
        CredentialStatus == CredentialStatuses.Active;

    public bool IsAuthorizationDenied => RegistrationStatus != null && !IsAuthorized;
}

public enum AgentBackendConnectionState
{
    Unavailable,
    Connecting,
    Connected,
    Reconnecting,
    Disconnected
}

public sealed record AgentBackendConnectionSnapshot(AgentBackendConnectionState State)
{
    public const string MessageType = "BACKEND_CONNECTION_STATUS";
}
