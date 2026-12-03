using System.Text.Json;
using GamingCafe.Api.Models;

namespace GamingCafe.Api.Services;

internal static class DeviceState
{
    public static bool IsInMaintenance(Device device, DateTime now) =>
        (device.IsMaintenance && (device.MaintenanceUntilUtc == null || device.MaintenanceUntilUtc > now)) ||
        device.Status?.MaintenanceExpiresAtUtc > new DateTimeOffset(now);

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
