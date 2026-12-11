using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

internal static class DeviceOperationalAlerts
{
    internal static async Task ReconcileAsync(GamingCafeDbContext db, DateTime now, DateTime cutoff,
        TimeSpan kioskGrace, CancellationToken ct)
    {
        var ids = await db.Devices.AsNoTracking().Where(d => d.RegistrationStatus == RegistrationStatuses.Approved ||
            db.AuditLogs.Any(a => a.TargetType == "Device" && a.TargetId == d.Id &&
                (a.Action == "STALE_AGENT_OPENED" || a.Action == "KIOSK_MISMATCH_OPENED")))
            .OrderBy(d => d.Id).Select(d => d.Id).ToListAsync(ct);
        foreach (var id in ids)
        {
            await using var tx = await DeviceWriteTransaction.BeginAsync(db, id.ToString(), ct);
            var device = await db.Devices.AsNoTracking().Include(d => d.Status).SingleOrDefaultAsync(d => d.Id == id, ct);
            if (device == null) continue;
            var approved = device.RegistrationStatus == RegistrationStatuses.Approved;
            var eligible = approved && !DeviceState.IsInMaintenance(device, now);
            var lastSeen = device.Status?.LastSeenAt;
            var online = lastSeen > cutoff;
            var intentionalPowerState = device.Status?.ReportedPowerState is "SHUTDOWN" or "SLEEP" or "HIBERNATE";
            var stale = eligible && !intentionalPowerState && lastSeen.HasValue && !online;

            var staleState = await LastAsync("STALE_AGENT_OPENED", "STALE_AGENT_RESOLVED");
            if (stale && staleState?.Action != "STALE_AGENT_OPENED")
                Record("STALE_AGENT_OPENED", "FAILURE", true);
            else if (!stale && staleState?.Action == "STALE_AGENT_OPENED")
                Record("STALE_AGENT_RESOLVED", eligible && online ? "RECOVERED" : "NO_LONGER_APPLICABLE", true);

            var fresh = eligible && online && !intentionalPowerState && device.KioskStateUpdatedAtUtc > cutoff;
            var mismatch = fresh && (device.ObservedKioskState is "LOCKED" or "UNLOCKED") &&
                device.ObservedKioskState != device.DesiredKioskState;
            var kiosk = await LastAsync("KIOSK_MISMATCH_OBSERVED", "KIOSK_MISMATCH_OPENED", "KIOSK_MISMATCH_RESOLVED");
            if (mismatch)
            {
                if (kiosk == null || kiosk.Action == "KIOSK_MISMATCH_RESOLVED")
                    Record("KIOSK_MISMATCH_OBSERVED", "PENDING", false);
                else if (kiosk.Action == "KIOSK_MISMATCH_OBSERVED" && now - kiosk.OccurredAt >= kioskGrace)
                    Record("KIOSK_MISMATCH_OPENED", "FAILURE", true);
            }
            else if (kiosk is { Action: "KIOSK_MISMATCH_OPENED" or "KIOSK_MISMATCH_OBSERVED" })
            {
                var matched = fresh && device.ObservedKioskState == device.DesiredKioskState;
                // An unavailable observation cannot establish recovery of an already-open incident.
                if (matched || !eligible || kiosk.Action == "KIOSK_MISMATCH_OBSERVED")
                    Record("KIOSK_MISMATCH_RESOLVED", matched ? "RECOVERED" : "NO_LONGER_APPLICABLE",
                        kiosk.Action == "KIOSK_MISMATCH_OPENED");
            }

            if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();

            Task<AuditLog?> LastAsync(params string[] actions) => db.AuditLogs.AsNoTracking()
                .Where(a => a.TargetType == "Device" && a.TargetId == id && actions.Contains(a.Action))
                .OrderByDescending(a => a.Id).FirstOrDefaultAsync(ct);

            void Record(string action, string outcome, bool notify)
            {
                db.AuditLogs.Add(new AuditLog
                {
                    Action = action, TargetType = "Device", TargetId = id, OccurredAt = now,
                    Details = JsonSerializer.Serialize(new { actorType = "SYSTEM", outcome, lastSeenAtUtc = lastSeen,
                        desiredState = device.DesiredKioskState, observedState = device.ObservedKioskState })
                });
                if (notify)
                    DeviceNotifications.Enqueue(db, action, "AdminDashboard", "OperationalAlertChanged",
                        new { deviceId = id, outcome, timestamp = now });
            }
        }
    }
}
