using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.BackgroundServices;

internal sealed class SessionCompletionLockDispatcher(
    IServiceScopeFactory scopes,
    AgentConnections connections,
    IHubContext<AgentHub> hub,
    ILogger<SessionCompletionLockDispatcher> logger)
{
    internal const string MethodName = "ReceiveSessionCompletionLock";
    private const int MaxAttempts = 5;

    internal async Task DispatchDueAsync(CancellationToken ct)
    {
        await using var batch = scopes.CreateAsyncScope();
        var db = batch.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        if (!db.Database.IsNpgsql()) return;
        var now = DateTime.UtcNow;
        var connected = connections.ConnectedDeviceIds();
        var due = await db.DeviceCommands
            .Where(c => c.CompletionSessionId != null && (c.CommandStatus == "PENDING" || c.CommandStatus == "DISPATCHED") &&
                        (c.CompletionNextAttemptUtc <= now || c.ExpiresAt <= now))
            .OrderByDescending(c => connected.Contains(c.DeviceId))
            .ThenBy(c => c.CompletionNextAttemptUtc).ThenBy(c => c.Id).Select(c => c.Id).Take(25).ToListAsync(ct);
        foreach (var id in due)
        {
            try { await DispatchAsync(id, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Failed to process durable session completion lock {CommandId}.", id);
            }
        }
    }

    private async Task DispatchAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var readiness = scope.ServiceProvider.GetRequiredService<DeviceConnectionTracker>();
        string? connectionId;
        DeviceCommand command;
        long sessionRevision;
        string? claimVersion = null;
        string priorStatus = "PENDING";
        DateTime? priorDispatchedAt = null;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var now = DateTime.UtcNow;
            var candidates = await db.DeviceCommands.FromSqlInterpolated($"""
                SELECT * FROM device_commands WHERE id = {id}
                AND completion_session_id IS NOT NULL AND command_status IN ('PENDING','DISPATCHED')
                AND (completion_next_attempt_utc <= {now} OR expires_at <= {now})
                FOR UPDATE SKIP LOCKED
                """).ToListAsync(ct);
            if (candidates.Count == 0) return;
            command = candidates[0];
            var device = await db.Devices.AsNoTracking().Include(d => d.Status).SingleAsync(d => d.Id == command.DeviceId, ct);
            sessionRevision = await SessionCompletionLockContext.ReadCurrentSessionRevisionAsync(db, command, ct);
            if (sessionRevision <= 0)
                Finish(db, command, "CANCELLED", "Superseded by a newer session or device assignment.", now);
            else if (device.RegistrationStatus != "APPROVED" || DeviceState.IsInMaintenance(device, now))
                Finish(db, command, "REJECTED", "Device enrollment or maintenance state forbids delivery. Review after restoring eligibility.", now);
            else if (command.ExpiresAt <= now || command.CompletionDispatchAttempts >= MaxAttempts)
                Finish(db, command, command.CompletionDispatchAttempts == 0 ? "EXPIRED" : "UNKNOWN",
                    $"Completion lock exhausted its delivery window or retry budget. {command.ErrorMessage}", now);

            connectionId = command.CompletedAt is null ? device.Status?.ObservationEpoch : null;
            if (connectionId is not null && !IsReady(readiness, command.DeviceId, connectionId))
                connectionId = null;
            if (command.CompletedAt is null && connectionId is null)
                return; // Leave it due for a server that owns the Agent connection.
            if (connectionId is not null)
            {
                priorStatus = command.CommandStatus;
                priorDispatchedAt = command.DispatchedAt;
                // Persist the attempt and the next retry before touching the transport.
                // An acknowledgement can arrive as soon as the Agent has the message.
                command.CompletionDispatchAttempts++;
                command.CompletionNextAttemptUtc = now.AddSeconds(5 * (1 << (command.CompletionDispatchAttempts - 1)));
                command.CommandStatus = "DISPATCHED";
                command.DispatchedAt = now;
                command.ErrorMessage = "Awaiting Agent acknowledgement; physical lock state is unconfirmed.";
                AddLog(db, command, "DISPATCHED", $"Claimed delivery attempt {command.CompletionDispatchAttempts}.", now);
            }

            await db.SaveChangesAsync(ct);
            if (connectionId is not null)
            {
                claimVersion = await db.Database.SqlQuery<string>($"""
                    SELECT xmin::text AS "Value" FROM device_commands WHERE id = {command.Id}
                    """).SingleAsync(ct);
            }
            await transaction.CommitAsync(ct);
        }

        if (connectionId is null || claimVersion is null) return;
        try
        {
            var device = await db.Devices.AsNoTracking().Include(d => d.Status).SingleAsync(d => d.Id == command.DeviceId, ct);
            var now = DateTime.UtcNow;
            var currentSessionRevision = await SessionCompletionLockContext.ReadCurrentSessionRevisionAsync(db, command, ct);
            if (command.ExpiresAt <= now || device.RegistrationStatus != "APPROVED" ||
                DeviceState.IsInMaintenance(device, now) || device.Status?.ObservationEpoch != connectionId ||
                currentSessionRevision != sessionRevision ||
                !await db.DeviceCommands.AnyAsync(c => c.Id == command.Id && c.CommandStatus == "DISPATCHED" &&
                    c.CompletionDispatchAttempts == command.CompletionDispatchAttempts, ct) ||
                !IsReady(readiness, command.DeviceId, connectionId))
            {
                if (currentSessionRevision == sessionRevision)
                    await ReleaseUnsentClaimAsync(db, command, claimVersion, priorStatus, priorDispatchedAt, ct);
                return;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            await hub.Clients.Client(connectionId).SendAsync(MethodName, new SessionCompletionLockDto
            {
                CommandId = command.Id, DeviceId = command.DeviceId, SessionId = command.CompletionSessionId!.Value,
                DeviceRevision = command.CompletionDeviceRevision!.Value, SessionRevision = sessionRevision,
                CommandType = command.CommandType, Reason = command.Reason, ExpiresAtUtc = command.ExpiresAt
            }, timeout.Token);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Completion lock {CommandId} delivery attempt {Attempt} failed.",
                command.Id, command.CompletionDispatchAttempts);
            command.ErrorMessage = $"Delivery attempt {command.CompletionDispatchAttempts} failed; retry is scheduled.";
            AddLog(db, command, "DISPATCHED", command.ErrorMessage, DateTime.UtcNow);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException)
            {
                // A concurrent acknowledgement or newer attempt owns the outcome.
            }
        }
    }

    private static Task<int> ReleaseUnsentClaimAsync(GamingCafeDbContext db, DeviceCommand command,
        string claimVersion, string priorStatus, DateTime? priorDispatchedAt, CancellationToken ct)
    {
        // The tuple version identifies the exact committed claim. Keep its retry
        // schedule and deadline, and leave newer writes and superseded intents alone.
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE device_commands AS c
            SET completion_dispatch_attempts = c.completion_dispatch_attempts - 1,
                command_status = {priorStatus}, dispatched_at = {priorDispatchedAt},
                error_message = 'Delivery skipped before transport invocation; retry is scheduled.'
            WHERE c.id = {command.Id} AND c.xmin::text = {claimVersion}
              AND c.command_status = 'DISPATCHED' AND c.completed_at IS NULL
              AND c.completion_dispatch_attempts = {command.CompletionDispatchAttempts}
              AND c.completion_dispatch_attempts > 0
              AND c.completion_session_id = {command.CompletionSessionId}
              AND c.completion_device_revision = {command.CompletionDeviceRevision}
              AND EXISTS (
                  SELECT 1 FROM device_session_revisions r
                  WHERE r.device_id = c.device_id AND r.revision = c.completion_device_revision
              )
            """, ct);
    }

    private static bool IsReady(DeviceConnectionTracker readiness, Guid deviceId, string connectionId) =>
        readiness.GetConnectionIds(deviceId).Contains(connectionId, StringComparer.Ordinal);

    private void Finish(GamingCafeDbContext db, DeviceCommand command, string status, string error, DateTime now)
    {
        command.CommandStatus = status;
        command.CompletedAt = now;
        command.ErrorMessage = error;
        command.ResultPayload ??= System.Text.Json.JsonSerializer.Serialize(new
        {
            commandId = command.Id,
            sessionId = command.CompletionSessionId,
            deviceRevision = command.CompletionDeviceRevision,
            terminalStatus = status,
            retryExhausted = status == "UNKNOWN" && command.CompletionDispatchAttempts >= MaxAttempts,
            attempts = command.CompletionDispatchAttempts,
            recordedAtUtc = now
        });
        AddLog(db, command, status, error, now);
        if (status is "FAILED" or "REJECTED" or "UNSUPPORTED" or "EXPIRED" or "UNKNOWN")
            DeviceNotifications.RecordCommandOutcome(db, command, deadline: status is "EXPIRED" or "UNKNOWN");
        else
            DeviceNotifications.Enqueue(db, "SESSION_COMPLETION_LOCK_OUTCOME", "AdminDashboard", "CommandAcknowledged",
                new { commandId = command.Id, deviceId = command.DeviceId });
        logger.LogWarning("Completion lock {CommandId} ended as {Status}: {Reason}", command.Id, status, error);
    }

    private static void AddLog(GamingCafeDbContext db, DeviceCommand command, string status, string detail, DateTime now) =>
        db.DeviceCommandLogs.Add(new DeviceCommandLog { CommandId = command.Id, EventType = status, Details = detail, EventTime = now });
}
