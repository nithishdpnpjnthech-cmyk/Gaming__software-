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
using GamingCafe.Api.Data;
using Microsoft.EntityFrameworkCore;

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
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Sync and expire sessions whose allocated duration has concluded
                await using (var expiryScope = _scopeFactory.CreateAsyncScope())
                {
                    var expiry = expiryScope.ServiceProvider.GetRequiredService<IGamingSessionService>();
                    await expiry.SyncSessionTimersAsync(stoppingToken);
                }

                // Read committed snapshots without reusing tracked entities from expiry.
                await using var scope = _scopeFactory.CreateAsyncScope();
                var sessionService = scope.ServiceProvider.GetRequiredService<IGamingSessionService>();
                var hubContext = scope.ServiceProvider.GetRequiredService<IHubContext<AgentHub>>();
                var activeSessions = await sessionService.GetActiveSessionsAsync(stoppingToken);
                // An idle snapshot repairs stale membership even if no active
                // snapshot was sent between a start and a completion.
                await hubContext.Clients.Group("AdminDashboard").SendAsync(AgentHub.ActiveSessionsUpdated, activeSessions, stoppingToken);

                // Send an empty snapshot too, so each branch can clear sessions
                // that ended without ever receiving another branch's data.
                var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
                var branches = await db.Branches.AsNoTracking().Select(b => b.Id).ToListAsync(stoppingToken);
                foreach (var branch in branches)
                {
                    var scopedSessions = activeSessions.Where(s => s.BranchId == branch).ToList();
                    await hubContext.Clients.Group(AdminRealtime.BranchGroup(branch))
                        .SendAsync(AgentHub.ActiveSessionsUpdated, scopedSessions, stoppingToken);
                }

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
