using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.Api.BackgroundServices;

public class SessionTimerBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<SessionTimerBackgroundService> _logger;

    public SessionTimerBackgroundService(
        IServiceScopeFactory scopeFactory,
        IHostApplicationLifetime lifetime,
        ILogger<SessionTimerBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _lifetime = lifetime;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!await ServerStartup.WaitAsync(_lifetime, stoppingToken)) return;
        _logger.LogInformation("SessionTimerBackgroundService started. Monitoring active gaming session timers...");
        var sentEmptySnapshot = false;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var sessionService = scope.ServiceProvider.GetRequiredService<IGamingSessionService>();
                var hubContext = scope.ServiceProvider.GetRequiredService<IHubContext<AgentHub>>();

                // Sync and expire sessions whose allocated duration has concluded
                await sessionService.SyncSessionTimersAsync(stoppingToken);

                // Broadcast live active session timers to connected clients and Admin Dashboard
                var activeSessions = await sessionService.GetActiveSessionsAsync(stoppingToken);
                foreach (var session in activeSessions)
                {
                    // Push timer sync to specific PC client group
                    await hubContext.Clients.Group($"device_{session.DeviceId}").SendAsync("SessionUpdated", new ClientSessionNotificationDto
                    {
                        SessionId = session.Id,
                        DeviceId = session.DeviceId,
                        CustomerName = session.CustomerName,
                        SessionStatus = session.SessionStatus,
                        AllocatedDurationMinutes = session.AllocatedDurationMinutes,
                        ElapsedSeconds = session.ElapsedSeconds,
                        RemainingSeconds = session.RemainingSeconds,
                        StartTimeUtc = session.StartTimeUtc,
                        EndTimeUtc = session.EndTimeUtc,
                        PausedAtUtc = session.PausedAtUtc
                    }, stoppingToken);
                }

                // Broadcast summary to AdminDashboard
                // An empty snapshot is a state change too: clients must learn when the
                // last active session has expired or ended.
                if (activeSessions.Count > 0 || !sentEmptySnapshot)
                {
                    await hubContext.Clients.Group("AdminDashboard").SendAsync("ActiveSessionsUpdated", activeSessions, stoppingToken);
                    sentEmptySnapshot = activeSessions.Count == 0;
                }

                // High-precision server evaluation every 2 seconds
                await Task.Delay(2000, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in SessionTimerBackgroundService loop.");
                try
                {
                    await Task.Delay(2000, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        _logger.LogInformation("SessionTimerBackgroundService stopped.");
    }
}
