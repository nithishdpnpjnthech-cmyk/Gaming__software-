using System;

namespace GamingCafe.Shared.DTOs;

public class LockScreenIpcMessage
{
    public string MessageType { get; set; } = string.Empty; // LOCK, UNLOCK, PAUSE, RESUME, TIMESYNC, EXTENSION_REQUEST, ADMIN_OVERRIDE
    public string? PayloadJson { get; set; }
    public Guid? CorrelationId { get; set; }
    public bool? Succeeded { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public Guid RequestId { get; set; }
}

public sealed record MaintenanceState(DateTimeOffset ExpiresAtUtc);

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
}
