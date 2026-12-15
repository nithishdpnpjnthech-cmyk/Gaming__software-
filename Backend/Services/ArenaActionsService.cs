using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

public sealed class ArenaActionsService(
    GamingCafeDbContext db,
    IHubContext<AgentHub> hubContext,
    DeviceConnectionTracker? connectionTracker = null,
    IDeviceCommandService? commands = null)
{
    // How long the sender waits for the station to say it displayed a message.
    private static readonly TimeSpan MessageConfirmationWait = TimeSpan.FromSeconds(4);

    private bool IsConnected(Guid deviceId) => (connectionTracker?.CountForDevice(deviceId) ?? 0) > 0;

    public async Task<SessionTransfer> TransferSessionAsync(Guid sessionId, Guid targetDeviceId, string? reason, Guid adminUserId, CancellationToken ct = default)
    {
        var useTx = db.Database.IsRelational();
        await using var tx = useTx ? await db.Database.BeginTransactionAsync(ct) : null;

        var session = await db.GamingSessions.FirstOrDefaultAsync(s => s.Id == sessionId, ct)
            ?? throw new KeyNotFoundException("Session not found.");
        if (session.SessionStatus is not ("ACTIVE" or "PAUSED"))
            throw new InvalidOperationException("Only active or paused sessions can be transferred.");
        if (session.DeviceId == targetDeviceId)
            throw new InvalidOperationException("Destination PC must be different from the current PC.");

        var targetDevice = await db.Devices.Include(d => d.Status).FirstOrDefaultAsync(d => d.Id == targetDeviceId, ct)
            ?? throw new KeyNotFoundException("Destination device not found.");
        if (targetDevice.RegistrationStatus != "APPROVED")
            throw new InvalidOperationException("Destination PC is not approved.");
        // Expiry-aware: a lease that has run out must not keep blocking a transfer while the expiry sweep is catching up.
        if (DeviceState.IsInMaintenance(targetDevice, DateTime.UtcNow))
            throw new InvalidOperationException("Destination PC is in maintenance mode.");
        if (!IsConnected(targetDeviceId))
            throw new InvalidOperationException("Destination PC must be online to receive a transferred session.");

        bool targetBusy = await db.GamingSessions.AnyAsync(s => s.DeviceId == targetDeviceId &&
            (s.SessionStatus == "CREATED" || s.SessionStatus == "ACTIVE" || s.SessionStatus == "PAUSED"), ct);
        if (targetBusy)
            throw new InvalidOperationException("Destination PC already has an active, paused, or reserved session.");

        var fromDeviceId = session.DeviceId;
        if (targetDevice.BranchId != session.BranchId)
            throw new InvalidOperationException("Sessions cannot be transferred to a PC in another branch.");
        var fromDevice = await db.Devices.FirstOrDefaultAsync(d => d.Id == fromDeviceId, ct);
        var now = DateTime.UtcNow;
        int remainingSeconds = session.SessionStatus == "PAUSED" && session.EndTimeUtc.HasValue && session.PausedAtUtc.HasValue
            ? Math.Max(0, (int)(session.EndTimeUtc.Value - session.PausedAtUtc.Value).TotalSeconds)
            : (session.EndTimeUtc.HasValue
                ? Math.Max(0, (int)(session.EndTimeUtc.Value - now).TotalSeconds)
                : Math.Max(0, session.AllocatedDurationMinutes * 60 - session.ElapsedSeconds));

        // The remaining paid time must fit on the destination before another customer's reservation there (plus the
        // preparation buffer). Serialized with bookings of the destination station; paid time is never discarded silently.
        await StationOccupancyGuard.LockAsync(db, targetDeviceId, ct);
        try { await StationOccupancyGuard.EnsureSessionFitsAsync(db, targetDeviceId, session.CustomerId, now, now.AddSeconds(remainingSeconds), ct); }
        catch (SessionConflictException ex)
        {
            throw new SessionConflictException("The remaining session time does not fit on the destination PC: " + ex.Message, ex);
        }

        var destinationStationId = await db.Stations.AsNoTracking()
            .Where(s => s.DeviceId == targetDeviceId && s.BranchId == session.BranchId && s.IsActive)
            .Select(s => (Guid?)s.Id)
            .FirstOrDefaultAsync(ct);
        if (!destinationStationId.HasValue)
            throw new InvalidOperationException("Destination PC must be assigned to an active station before a session can be transferred.");

        session.DeviceId = targetDeviceId;
        session.StationId = destinationStationId.Value;
        session.UpdatedAt = now;
        if (fromDevice != null) fromDevice.DesiredKioskState = "LOCKED";
        targetDevice.DesiredKioskState = session.SessionStatus == "ACTIVE" ? "UNLOCKED" : "LOCKED";

        var transfer = new SessionTransfer
        {
            Id = Guid.NewGuid(),
            SessionId = session.Id,
            FromDeviceId = fromDeviceId,
            ToDeviceId = targetDeviceId,
            TransferredByUserId = adminUserId,
            Reason = reason?.Trim(),
            TransferredAtUtc = now
        };
        db.SessionTransfers.Add(transfer);
        db.SessionEvents.Add(new SessionEvent
        {
            SessionId = session.Id,
            DeviceId = targetDeviceId,
            EventType = "SESSION_TRANSFERRED",
            RemainingSecondsAtEvent = remainingSeconds,
            TriggeredByUserId = adminUserId,
            ActorType = "ADMIN",
            EventData = JsonSerializer.Serialize(new { fromDeviceId, toDeviceId = targetDeviceId, transfer.Reason }),
            OccurredAt = now
        });
        db.AuditLogs.Add(new AuditLog
        {
            UserId = adminUserId,
            Action = "SESSION_TRANSFERRED",
            TargetType = "GamingSession",
            TargetId = session.Id,
            Details = JsonSerializer.Serialize(new { fromDeviceId, toDeviceId = targetDeviceId, transfer.Reason }),
            OccurredAt = now
        });

        try
        {
            await db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            // The session carries optimistic tokens (status, end time, device, updated-at). Another action
            // (pause, resume, extend, end or an earlier transfer) changed it after it was read above, so nothing
            // was moved and no entitlement may be granted on the destination from the stale read. Report a
            // conflict (HTTP 409) instead of an unhandled error; the admin refreshes and retries.
            throw new SessionConflictException("The session changed while it was being transferred; refresh and retry.", ex);
        }

        await hubContext.Clients.Group($"device_{fromDeviceId}").SendAsync("SessionEnded", new ClientSessionEndedNotificationDto
        {
            SessionId = session.Id,
            DeviceId = fromDeviceId,
            Reason = "Transferred to another PC",
            EndedAtUtc = now
        }, ct);

        await hubContext.Clients.Group($"device_{targetDeviceId}").SendAsync("SessionStarted", new ClientSessionNotificationDto
        {
            SessionId = session.Id,
            DeviceId = targetDeviceId,
            CustomerName = session.CustomerName,
            RemainingSeconds = remainingSeconds,
            AllocatedDurationMinutes = session.AllocatedDurationMinutes,
            SessionStatus = session.SessionStatus
        }, ct);

        await AdminRealtime.SendAsync(hubContext.Clients, session.BranchId, "DeviceStatusChanged", new { fromDeviceId, toDeviceId = targetDeviceId, sessionId = session.Id }, ct);
        return transfer;
    }

    public Task<List<SessionTransfer>> ListTransfersAsync(int limit = 50, CancellationToken ct = default) =>
        db.SessionTransfers.AsNoTracking()
            .Include(t => t.FromDevice)
            .Include(t => t.ToDevice)
            .OrderByDescending(t => t.TransferredAtUtc)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(ct);

    public async Task<PlayerMessage> SendPlayerMessageAsync(Guid deviceId, string messageText, Guid adminUserId, CancellationToken ct = default)
    {
        var text = (messageText ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(text) || text.Length > 500)
            throw new ArgumentException("Message text must be between 1 and 500 characters.");

        var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == deviceId && d.RegistrationStatus == "APPROVED", ct)
            ?? throw new KeyNotFoundException("Approved target device not found.");

        var activeSession = await db.GamingSessions.AsNoTracking()
            .FirstOrDefaultAsync(s => s.DeviceId == deviceId && (s.SessionStatus == "ACTIVE" || s.SessionStatus == "PAUSED"), ct);

        var now = DateTime.UtcNow;
        var msg = new PlayerMessage
        {
            Id = Guid.NewGuid(),
            DeviceId = deviceId,
            SessionId = activeSession?.Id,
            MessageText = text,
            SentByUserId = adminUserId,
            SentAtUtc = now
        };

        if (!IsConnected(deviceId))
        {
            msg.DeliveryStatus = "FAILED";
            msg.FailureReason = "Target PC is not connected to SignalR.";
        }
        else if (commands is null)
        {
            msg.DeliveryStatus = "FAILED";
            msg.FailureReason = "Message delivery is unavailable.";
        }
        else
        {
            // Sent as a device command, so "delivered" means the Lock Screen confirmed it put the message on screen.
            var command = await commands.DispatchCommandAsync(deviceId, adminUserId, CommandTypes.PlayerMessage, null, 60, ct,
                JsonSerializer.Serialize(new { message = text }))
                ?? throw new InvalidOperationException("The message could not be dispatched.");
            msg.Id = command.Id;
            var (status, error) = await WaitForOutcomeAsync(command.Id, ct);
            msg.DeliveryStatus = status == "SUCCEEDED" ? "DELIVERED" : "FAILED";
            if (status != "SUCCEEDED")
            {
                var reason = error ?? "The station has not confirmed that the message was displayed.";
                msg.FailureReason = reason.Length > 300 ? reason[..300] : reason;
            }
        }

        db.PlayerMessages.Add(msg);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = adminUserId,
            Action = "PLAYER_MESSAGE_SENT",
            TargetType = "Device",
            TargetId = device.Id,
            Details = JsonSerializer.Serialize(new { msg.Id, msg.DeliveryStatus, msg.FailureReason }),
            OccurredAt = now
        });
        await db.SaveChangesAsync(ct);
        return msg;
    }

    private async Task<(string Status, string? Error)> WaitForOutcomeAsync(Guid commandId, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + MessageConfirmationWait;
        while (true)
        {
            var command = await db.DeviceCommands.AsNoTracking().Where(c => c.Id == commandId)
                .Select(c => new { c.CommandStatus, c.ErrorMessage }).SingleOrDefaultAsync(ct);
            var status = command?.CommandStatus ?? "UNKNOWN";
            if (status is not ("PENDING" or "DISPATCHED" or "ACKNOWLEDGED") || DateTime.UtcNow >= deadline)
                return (status, command?.ErrorMessage);
            await Task.Delay(100, ct);
        }
    }

    public async Task<List<PlayerMessage>> ListMessagesAsync(Guid? deviceId, int limit = 50, CancellationToken ct = default)
    {
        var query = db.PlayerMessages.AsNoTracking().Include(m => m.Device).AsQueryable();
        if (deviceId.HasValue) query = query.Where(m => m.DeviceId == deviceId.Value);
        var messages = await query.OrderByDescending(m => m.SentAtUtc).Take(Math.Clamp(limit, 1, 100)).ToListAsync(ct);

        // A confirmation that arrived after the sender stopped waiting still counts.
        var unconfirmed = messages.Where(m => m.DeliveryStatus == "FAILED").Select(m => m.Id).ToList();
        if (unconfirmed.Count == 0) return messages;
        var confirmed = await db.DeviceCommands.AsNoTracking()
            .Where(c => unconfirmed.Contains(c.Id) && c.CommandStatus == "SUCCEEDED").Select(c => c.Id).ToListAsync(ct);
        foreach (var message in messages.Where(m => confirmed.Contains(m.Id)))
        {
            message.DeliveryStatus = "DELIVERED";
            message.FailureReason = null;
        }
        return messages;
    }
}
