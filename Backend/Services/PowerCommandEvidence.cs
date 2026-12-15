using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

/// <summary>
/// An Agent that reconnects proves only that it is connected. A restart or shutdown is confirmed when the PC
/// reports (through its uptime) that Windows booted after the command was sent to it.
/// </summary>
public static class PowerCommandEvidence
{
    // Windows is asked to restart or shut down five seconds after the command arrives, then has to boot.
    private static readonly TimeSpan EarliestBootAfterDispatch = TimeSpan.FromSeconds(3);
    // A boot long after the command's deadline may have another cause.
    private static readonly TimeSpan LatestBootAfterExpiry = TimeSpan.FromMinutes(5);

    /// <summary>Marks the commands the boot proves as succeeded and returns them. The caller saves.</summary>
    public static async Task<IReadOnlyList<DeviceCommand>> ApplyBootAsync(
        GamingCafeDbContext db, Guid deviceId, long? uptimeSeconds, DateTime receivedAtUtc, CancellationToken ct = default)
    {
        if (uptimeSeconds is not (> 0 and <= 3600)) return [];
        var bootedAt = receivedAtUtc.AddSeconds(-uptimeSeconds.Value);
        var latestExpiry = bootedAt - LatestBootAfterExpiry;
        var latestDispatch = bootedAt - EarliestBootAfterDispatch;
        var proven = await db.DeviceCommands.Where(c => c.DeviceId == deviceId &&
                (c.CommandType == "RESTART" || c.CommandType == "SHUTDOWN") &&
                (c.CommandStatus == "SCHEDULED" || c.CommandStatus == "UNKNOWN") &&
                c.DispatchedAt != null && c.DispatchedAt < latestDispatch && c.ExpiresAt >= latestExpiry)
            .ToListAsync(ct);
        foreach (var command in proven)
        {
            command.CommandStatus = "SUCCEEDED";
            command.CompletedAt = receivedAtUtc;
            command.ErrorMessage = null;
            command.ResultPayload = JsonSerializer.Serialize(new { verifiedOnline = true, bootedAtUtc = bootedAt });
            db.DeviceCommandLogs.Add(new DeviceCommandLog
            {
                CommandId = command.Id,
                EventType = "SUCCEEDED",
                Details = "The PC booted after this command was sent to it.",
                EventTime = receivedAtUtc
            });
        }
        return proven;
    }
}
