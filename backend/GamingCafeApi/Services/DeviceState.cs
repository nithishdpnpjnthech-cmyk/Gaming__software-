using System.Text.Json;
using GamingCafe.Api.Models;

namespace GamingCafe.Api.Services;

public sealed record LatestCompletionLockSummary(
    Guid CommandId,
    Guid CompletionSessionId,
    long? CompletionDeviceRevision,
    string CommandStatus,
    int DispatchAttempts,
    DateTime? NextAttemptUtc,
    string? ErrorMessage,
    DateTime? CompletedAt,
    DateTime ExpiresAt);

internal static class DeviceState
{
    public static bool IsInMaintenance(Device device, DateTime now) =>
        (device.IsMaintenance && (device.MaintenanceUntilUtc == null || device.MaintenanceUntilUtc > now)) ||
        device.Status?.MaintenanceExpiresAtUtc > new DateTimeOffset(now);

    public static bool IsValidKioskState(string? state) =>
        state is "LOCKED" or "UNLOCKED" or "TRANSITIONING" or "ERROR" or "UNKNOWN";

    public static bool TryApplyObservedKioskState(
        Device device,
        string? normalizedState,
        string? observationEpoch,
        DateTime? observedAtUtc,
        DateTime now,
        out bool changed)
    {
        changed = false;
        if (string.IsNullOrWhiteSpace(normalizedState)) return false;
        var state = normalizedState.Trim().ToUpperInvariant();
        if (!IsValidKioskState(state)) return false;

        if (!string.IsNullOrWhiteSpace(device.Status?.ObservationEpoch) &&
            !string.Equals(observationEpoch, device.Status.ObservationEpoch, StringComparison.Ordinal))
        {
            return false;
        }

        var effectiveObservedAt = observedAtUtc is { } clientTime && clientTime != default
            ? (clientTime.Kind == DateTimeKind.Utc ? clientTime : clientTime.ToUniversalTime())
            : now;
        if (effectiveObservedAt > now) effectiveObservedAt = now;

        if (device.KioskStateUpdatedAtUtc is { } updated && updated >= effectiveObservedAt)
            return false;

        changed = !string.Equals(device.ObservedKioskState, state, StringComparison.Ordinal);
        device.ObservedKioskState = state;
        device.KioskStateUpdatedAtUtc = effectiveObservedAt;
        return true;
    }

    public static string ComputeLockVisibilityState(
        Device device,
        bool isOnline,
        bool isMaintenance,
        DeviceCommand? latestCompletionLock,
        DateTime? observationCutoffUtc = null)
    {
        if (isMaintenance) return "MAINTENANCE";

        if (latestCompletionLock != null &&
            latestCompletionLock.CommandStatus is "UNKNOWN" or "FAILED" &&
            latestCompletionLock.CompletionDispatchAttempts >= 5)
        {
            return "RETRY_EXHAUSTED";
        }

        if (latestCompletionLock?.CommandStatus == "CANCELLED")
        {
            var supersededAt = latestCompletionLock.CompletedAt ?? latestCompletionLock.RequestedAt;
            var hasNewerObservedUnlock = isOnline &&
                device.DesiredKioskState == "UNLOCKED" &&
                device.ObservedKioskState == "UNLOCKED" &&
                device.KioskStateUpdatedAtUtc is DateTime obsTime &&
                obsTime > supersededAt &&
                (!observationCutoffUtc.HasValue || obsTime >= observationCutoffUtc.Value);
            if (!hasNewerObservedUnlock)
                return "LOCK_SUPERSEDED";
        }

        if (latestCompletionLock != null && device.DesiredKioskState == "LOCKED")
        {
            switch (latestCompletionLock.CommandStatus)
            {
                case "PENDING":
                    return "LOCK_PENDING";
                case "DISPATCHED":
                    if (latestCompletionLock.CompletionDispatchAttempts > 0 &&
                        (latestCompletionLock.ErrorMessage?.Contains("failed", StringComparison.OrdinalIgnoreCase) == true ||
                         latestCompletionLock.ErrorMessage?.Contains("Recoverable", StringComparison.OrdinalIgnoreCase) == true))
                        return "LOCK_FAILED";
                    return "LOCK_DISPATCHED";
                case "FAILED":
                case "REJECTED":
                    return "LOCK_FAILED";
                case "UNKNOWN":
                    return latestCompletionLock.CompletionDispatchAttempts >= 5
                        ? "RETRY_EXHAUSTED"
                        : "OBSERVED_UNKNOWN";
                case "CANCELLED":
                    return "LOCK_SUPERSEDED";
                case "SUCCEEDED":
                    if (!isOnline)
                        return "OBSERVED_UNKNOWN";
                    if (observationCutoffUtc.HasValue &&
                        (device.KioskStateUpdatedAtUtc is not DateTime lockedAt || lockedAt < observationCutoffUtc.Value))
                        return "OBSERVED_UNKNOWN";
                    if (device.ObservedKioskState == "LOCKED")
                        return "LOCKED";
                    return device.ObservedKioskState == "UNLOCKED" ? "STATE_MISMATCH" : "OBSERVED_UNKNOWN";
            }
        }

        // Never report stale historical LOCKED or UNLOCKED observations when offline or past freshness window.
        if (!isOnline)
            return "OBSERVED_UNKNOWN";
        if (observationCutoffUtc.HasValue &&
            (device.KioskStateUpdatedAtUtc is not DateTime updatedAt || updatedAt < observationCutoffUtc.Value))
            return "OBSERVED_UNKNOWN";

        if (device.ObservedKioskState == "UNKNOWN")
            return "OBSERVED_UNKNOWN";

        if (device.DesiredKioskState == "UNLOCKED")
            return device.ObservedKioskState == "UNLOCKED" ? "UNLOCKED" : "STATE_MISMATCH";

        if (device.DesiredKioskState == "LOCKED")
            return device.ObservedKioskState == "LOCKED" ? "LOCKED" : "STATE_MISMATCH";

        return "OBSERVED_UNKNOWN";
    }

    public static LatestCompletionLockSummary? ToSummary(DeviceCommand? command) =>
        command?.CompletionSessionId is not Guid sessionId ? null : new LatestCompletionLockSummary(
            command.Id,
            sessionId,
            command.CompletionDeviceRevision,
            command.CommandStatus,
            command.CompletionDispatchAttempts,
            command.CompletionNextAttemptUtc,
            command.ErrorMessage,
            command.CompletedAt,
            command.ExpiresAt);

    public static object Telemetry(DeviceTelemetry? telemetry, DateTime now, int seconds)
    {
        var stale = telemetry == null || telemetry.ReceivedAtUtc <= now.AddSeconds(-seconds);
        return new
        {
            receivedAtUtc = telemetry?.ReceivedAtUtc,
            isStale = stale,
            freshnessSeconds = seconds,
            lastObservation = telemetry == null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(telemetry.Payload)
        };
    }
}
