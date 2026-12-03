using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Models;
using GamingCafe.Shared.Constants;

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
                await Task.Delay(5000, stoppingToken);

                await using var scope = _scopeFactory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
                var hubContext = scope.ServiceProvider.GetRequiredService<IHubContext<AgentHub>>();

                // Get timeout threshold
                int timeoutSeconds = 15;
                var timeoutSetting = await db.SystemSettings.FindAsync([ "heartbeat_timeout_seconds" ], stoppingToken);
                if (timeoutSetting != null && int.TryParse(timeoutSetting.SettingValue.Trim('"', ' '), out var s) &&
                    s is >= 10 and <= 3600)
                {
                    timeoutSeconds = s;
                }

                var cutoff = DateTime.UtcNow.AddSeconds(-timeoutSeconds);

                var timedOutDevices = await db.Devices
                    .Include(d => d.Status)
                    .Where(d => d.RegistrationStatus == RegistrationStatuses.Approved &&
                                d.Status != null &&
                                d.Status.LastSeenAt != null &&
                                d.Status.LastSeenAt < cutoff)
                    .ToListAsync(stoppingToken);

                foreach (var device in timedOutDevices)
                {
                    // A disconnect can precede the heartbeat timeout, or another
                    // connection for the same device may still be active. Notify
                    // only when the authoritative last-seen timestamp has expired.
                    var lastLog = await db.DeviceConnectionLogs
                        .Where(l => l.DeviceId == device.Id)
                        .OrderByDescending(l => l.EventTime)
                        .FirstOrDefaultAsync(stoppingToken);

                    if (lastLog == null || lastLog.EventType != "TIMEOUT")
                    {
                        await db.DeviceConnectionLogs.AddAsync(new DeviceConnectionLog
                        {
                            DeviceId = device.Id,
                            EventType = "TIMEOUT",
                            EventTime = DateTime.UtcNow,
                            Details = $"Heartbeat timed out (last seen: {device.Status!.LastSeenAt:o})"
                        }, stoppingToken);

                        await db.SaveChangesAsync(stoppingToken);

                        _logger.LogWarning("Device {DeviceCode} timed out and marked OFFLINE.", device.DeviceCode);

                        // Broadcast to admin dashboard
                        await hubContext.Clients.Group("AdminDashboard").SendAsync("DeviceStatusChanged", new
                        {
                            deviceId = device.Id,
                            deviceCode = device.DeviceCode,
                            isOnline = false,
                            lastSeenAt = device.Status.LastSeenAt
                        }, stoppingToken);
                    }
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
}
