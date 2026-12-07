using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GamingCafe.Api.BackgroundServices;

/// <summary>Turns abandoned command reservations into terminal records after their deadline.</summary>
public sealed class CommandLifecycleBackgroundService(IServiceScopeFactory scopes, IHostApplicationLifetime lifetime,
    ILogger<CommandLifecycleBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!await ServerStartup.WaitAsync(lifetime, stoppingToken)) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<SessionCompletionLockDispatcher>().DispatchDueAsync(stoppingToken);
                var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
                var now = DateTime.UtcNow;
                var stale = await db.DeviceCommands.Where(command => command.CompletionSessionId == null && command.ExpiresAt <= now &&
                    (command.CommandStatus == "PENDING" || command.CommandStatus == "DISPATCHED" || command.CommandStatus == "SCHEDULED"))
                    .OrderBy(command => command.ExpiresAt).Take(100).ToListAsync(stoppingToken);
                foreach (var command in stale)
                {
                    // Only a command that was never dispatched can be called
                    // expired without evidence that execution was attempted.
                    var neverDispatched = command.CommandStatus == "PENDING";
                    command.CommandStatus = neverDispatched ? "EXPIRED" : "UNKNOWN";
                    command.CompletedAt = now;
                    command.ErrorMessage = neverDispatched
                        ? "Command expired before dispatch."
                        : "Command was dispatched but its execution outcome was not confirmed before the deadline.";
                    db.DeviceCommandLogs.Add(new DeviceCommandLog { CommandId = command.Id, EventType = command.CommandStatus,
                        Details = command.ErrorMessage, EventTime = now });
                }
                if (stale.Count > 0) await db.SaveChangesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Command lifecycle reconciliation failed."); }
        }
    }
}
