using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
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
                await ReconcileExpiredCommandsAsync(db, DateTime.UtcNow, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Command lifecycle reconciliation failed."); }
        }
    }

    internal static async Task ReconcileExpiredCommandsAsync(GamingCafeDbContext db, DateTime now, CancellationToken ct)
    {
        var stale = await db.DeviceCommands.Include(command => command.Device).Where(command => command.CompletionSessionId == null && command.CompletedAt == null && command.ExpiresAt <= now &&
            (command.CommandStatus == "PENDING" || command.CommandStatus == "DISPATCHED" ||
             command.CommandStatus == "ACKNOWLEDGED" || command.CommandStatus == "SCHEDULED"))
            .OrderBy(command => command.ExpiresAt).Take(100).ToListAsync(ct);
        foreach (var command in stale)
        {
            var neverDispatched = command.CommandStatus == "PENDING";
            var isLease = command.CommandType == "ENTER_MAINTENANCE" && command.CommandStatus == "SCHEDULED";
            command.CommandStatus = neverDispatched || isLease ? "EXPIRED" : "UNKNOWN";
            command.CompletedAt = now;
            command.ErrorMessage = isLease
                ? "Maintenance lease duration expired."
                : neverDispatched
                    ? "Command expired before dispatch."
                    : "Command was dispatched but its execution outcome was not confirmed before the deadline.";
            db.DeviceCommandLogs.Add(new DeviceCommandLog
            {
                CommandId = command.Id,
                EventType = command.CommandStatus,
                Details = command.ErrorMessage,
                EventTime = now
            });
            if (command.Device != null)
                DeviceNotifications.EnqueueScoped(db, "COMMAND_DEADLINE_OUTCOME", command.Device.BranchId, "CommandAcknowledged",
                    new { commandId = command.Id, deviceId = command.DeviceId });
            else
                DeviceNotifications.Enqueue(db, "COMMAND_DEADLINE_OUTCOME", "AdminDashboard", "CommandAcknowledged",
                    new { commandId = command.Id, deviceId = command.DeviceId });
        }
        if (stale.Count > 0) await db.SaveChangesAsync(ct);
    }
}
