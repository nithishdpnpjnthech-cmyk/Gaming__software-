using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;

namespace GamingCafe.Api.BackgroundServices;

public class DeviceTimeoutBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<DeviceTimeoutBackgroundService> _logger;

    public DeviceTimeoutBackgroundService(
        IServiceScopeFactory scopeFactory,
        IHostApplicationLifetime lifetime,
        ILogger<DeviceTimeoutBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _lifetime = lifetime;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!await ServerStartup.WaitAsync(_lifetime, stoppingToken)) return;
        _logger.LogInformation("DeviceTimeoutBackgroundService started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);

                await using var scope = _scopeFactory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
                await ExpireMaintenanceAsync(db, DateTime.UtcNow, stoppingToken);
                var timeoutSetting = await db.SystemSettings.FindAsync([DeviceConnectivity.SettingKey], stoppingToken);
                var cutoff = DeviceConnectivity.Cutoff(DateTime.UtcNow, timeoutSetting?.SettingValue);
                var timedOutDevices = await db.Devices.AsNoTracking()
                    .Where(DeviceConnectivity.TimedOut(cutoff))
                    .Where(d => !db.DeviceConnectionLogs.Any(l => l.DeviceId == d.Id &&
                        l.EventType == "TIMEOUT" && l.EventTime >= d.Status!.LastSeenAt))
                    .OrderBy(d => d.Status!.LastSeenAt)
                    .Select(d => d.Id)
                    .Take(100)
                    .ToListAsync(stoppingToken);

                foreach (var id in timedOutDevices)
                {
                    await using var transaction = await DeviceWriteTransaction.BeginAsync(db, id.ToString(), stoppingToken);
                    var device = await db.Devices.Include(d => d.Status)
                        .Where(DeviceConnectivity.TimedOut(cutoff))
                        .SingleOrDefaultAsync(d => d.Id == id && !db.DeviceConnectionLogs.Any(l =>
                            l.DeviceId == id && l.EventType == "TIMEOUT" &&
                            l.EventTime >= d.Status!.LastSeenAt), stoppingToken);
                    if (device == null)
                        continue;

                    var lastSeenAt = device.Status!.LastSeenAt;
                    db.DeviceConnectionLogs.Add(new DeviceConnectionLog
                    {
                        DeviceId = id,
                        EventType = "TIMEOUT",
                        EventTime = DateTime.UtcNow,
                        Details = $"Heartbeat timed out (last seen: {lastSeenAt:o})"
                    });
                    var observedAt = DateTime.UtcNow;
                    if (MarkObservationUnknown(device, observedAt))
                        DeviceNotifications.EnqueueScoped(db, "KIOSK_STATE_UPDATED", device.BranchId, "KioskStateUpdated", new
                        {
                            deviceId = id, observedKioskState = "UNKNOWN",
                            desiredKioskState = device.DesiredKioskState, timestamp = observedAt
                        });
                    DeviceNotifications.EnqueueStatus(db, device, false, lastSeenAt);
                    await db.SaveChangesAsync(stoppingToken);
                    if (transaction != null) await transaction.CommitAsync(stoppingToken);
                    _logger.LogInformation("Device {DeviceCode} heartbeat timed out.", device.DeviceCode);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in DeviceTimeoutBackgroundService");
            }
        }
    }

    internal static bool MarkObservationUnknown(Device device, DateTime now)
    {
        if (device.ObservedKioskState == "UNKNOWN") return false;
        device.ObservedKioskState = "UNKNOWN";
        device.KioskStateUpdatedAtUtc = now;
        return true;
    }

    private static async Task ExpireMaintenanceAsync(GamingCafeDbContext db, DateTime now, CancellationToken ct)
    {
        var agentCutoff = new DateTimeOffset(now);
        var ids = await db.Devices.AsNoTracking()
            .Where(d => (d.IsMaintenance && d.MaintenanceUntilUtc <= now) || d.Status!.MaintenanceExpiresAtUtc <= agentCutoff)
            .OrderBy(d => d.Id).Select(d => d.Id).Take(100).ToListAsync(ct);
        foreach (var id in ids)
        {
            await using var transaction = await DeviceWriteTransaction.BeginAsync(db, id.ToString(), ct);
            var device = await db.Devices.Include(d => d.Status).SingleAsync(d => d.Id == id, ct);
            var expiredAdmin = device.IsMaintenance && device.MaintenanceUntilUtc <= now;
            var expiredAgent = device.Status?.MaintenanceExpiresAtUtc <= agentCutoff;
            if (!expiredAdmin && !expiredAgent) continue;

            if (expiredAdmin)
            {
                device.IsMaintenance = false;
                device.MaintenanceReason = null;
                device.MaintenanceUntilUtc = null;
                device.UpdatedAt = now;
            }
            if (expiredAgent) device.Status!.MaintenanceExpiresAtUtc = null;

            var payload = new { deviceId = id, isMaintenance = DeviceState.IsInMaintenance(device, now),
                reason = device.MaintenanceReason, timestamp = now };
            db.AuditLogs.Add(new AuditLog { Action = "DEVICE_MAINTENANCE_EXPIRED", TargetType = "Device", TargetId = id });
            DeviceNotifications.EnqueueScoped(db, "DEVICE_MAINTENANCE_CHANGED", device.BranchId, "DeviceMaintenanceChanged", payload);
            DeviceNotifications.Enqueue(db, "DEVICE_MAINTENANCE_CHANGED", $"device_{id}", "DeviceMaintenanceChanged", payload);
            await db.SaveChangesAsync(ct);
            if (transaction != null) await transaction.CommitAsync(ct);
        }
    }
}
