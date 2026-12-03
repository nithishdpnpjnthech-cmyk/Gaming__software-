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
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;

namespace GamingCafe.Api.BackgroundServices;

public class DeviceTimeoutBackgroundService : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<DeviceTimeoutBackgroundService> _logger;

    public DeviceTimeoutBackgroundService(
        IServiceProvider serviceProvider,
        ILogger<DeviceTimeoutBackgroundService> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("DeviceTimeoutBackgroundService started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(5000, stoppingToken);

                using var scope = _serviceProvider.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
                var hubContext = scope.ServiceProvider.GetRequiredService<IHubContext<AgentHub>>();

                var settings = scope.ServiceProvider.GetRequiredService<ISystemSettingsRepository>();
                var cutoff = await DevicePresence.GetCutoffAsync(settings, stoppingToken);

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
