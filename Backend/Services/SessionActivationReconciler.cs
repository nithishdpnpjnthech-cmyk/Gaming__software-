using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

/// <summary>
/// Resolves customer-paid sessions that are waiting for the gaming PC to unlock.
/// - The Agent's UNLOCK command SUCCEEDED (it acknowledges only after observing the overlay unlocked): ACTIVE.
/// - The command FAILED / EXPIRED / CANCELLED / UNKNOWN, or nothing was confirmed by the deadline: refund the wallet once
///   (fixed idempotency key per session) and cancel the session, so the station is locked again even if a late unlock
///   happened. A late success arriving after this is harmless: the session is cancelled and the Agent locks.
/// - Staff ended, cancelled or otherwise handled the session meanwhile: SUPERSEDED (no automatic money movement).
/// - Compensation keeps failing for 10 minutes after the deadline: REVIEW, the session is ended (station locked) and staff are
///   notified to settle the payment manually.
/// - The sale stopped before the wallet was debited: the session is never reported active; after the deadline it is cancelled
///   (nothing to refund). The same applies to a self-service session that never got an activation record.
/// - Extra time was added but the wallet debit never ran: it is completed once, or reported to staff if it cannot be.
/// Every step is idempotent and state lives in the database, so a Backend restart simply continues.
/// </summary>
public sealed class SessionActivationReconciler(GamingCafeDbContext db, IGamingSessionService sessions, CustomerWalletService wallets,
    ILogger<SessionActivationReconciler>? logger = null)
{
    public static readonly TimeSpan ReviewAfter = TimeSpan.FromMinutes(10);
    /// <summary>An extension still unpaid after this long is no longer being paid by the request that added it.</summary>
    public static readonly TimeSpan ExtensionSettleAfter = TimeSpan.FromMinutes(2);
    private const long PassLockKey = 7_471_100_001; // one reconciliation pass at a time, even across Backend processes

    public async Task<int> ReconcileAsync(DateTime? nowUtc = null, CancellationToken ct = default)
    {
        var npgsql = db.Database.IsNpgsql();
        if (!npgsql) return await ReconcilePassAsync(nowUtc ?? DateTime.UtcNow, ct);
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock({PassLockKey}) AS \"Value\"").SingleAsync(ct)) return 0;
            try { return await ReconcilePassAsync(nowUtc ?? DateTime.UtcNow, ct); }
            finally { await db.Database.SqlQuery<bool>($"SELECT pg_advisory_unlock({PassLockKey}) AS \"Value\"").SingleAsync(CancellationToken.None); }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private async Task<int> ReconcilePassAsync(DateTime now, CancellationToken ct)
    {
        var pending = await db.SessionActivations.Where(a => a.Status == "PENDING_UNLOCK").OrderBy(a => a.CreatedAtUtc).Take(50).ToListAsync(ct);
        var resolved = 0;
        foreach (var activation in pending)
        {
            try { if (await ReconcileOneAsync(activation, now, ct)) resolved++; }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogWarning(ex, "Activation {SessionId} could not be reconciled yet.", activation.SessionId);
                db.ChangeTracker.Clear();
            }
        }
        resolved += await CancelAbandonedStartsAsync(now, ct);
        resolved += await SettleExtensionsAsync(now, ct);
        return resolved;
    }

    /// <summary>Self-service sessions that are running with no activation record and no payment: the server stopped right after starting them.</summary>
    private async Task<int> CancelAbandonedStartsAsync(DateTime now, CancellationToken ct)
    {
        var cutoff = now - CustomerSessionService.ActivationDeadline;
        var abandoned = await db.GamingSessions.AsNoTracking()
            .Where(s => s.CreatedByUserId == CustomerSessionService.SelfServiceActorId &&
                        (s.SessionStatus == SessionStatuses.Active || s.SessionStatus == SessionStatuses.Paused) && s.StartTimeUtc < cutoff &&
                        !db.SessionActivations.Any(a => a.SessionId == s.Id) &&
                        !db.SessionPayments.Any(p => p.SessionId == s.Id && p.PaymentStatus == "PAID"))
            .Select(s => new { s.Id, s.DeviceId }).Take(20).ToListAsync(ct);
        var cancelled = 0;
        foreach (var session in abandoned)
        {
            try
            {
                await sessions.CancelSessionAsync(session.Id, CustomerSessionService.SelfServiceActorId, "WALLET_PAYMENT_FAILED", ct);
                ReportNeverPaid(session.Id, session.DeviceId, now);
                await db.SaveChangesAsync(ct);
                cancelled++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogWarning(ex, "Abandoned self-service session {SessionId} could not be cancelled yet.", session.Id);
                db.ChangeTracker.Clear();
            }
        }
        return cancelled;
    }

    /// <summary>
    /// The customer chose and confirmed these extensions and the time was given, but the debit never ran. It is completed with the
    /// same key as the original request (so it can only happen once), or handed to staff, after which it is not retried.
    /// </summary>
    private async Task<int> SettleExtensionsAsync(DateTime now, CancellationToken ct)
    {
        var oldest = now.AddHours(-24);
        var newest = now - ExtensionSettleAfter;
        var unpaid = await (
            from order in db.CustomerExtensionOrders.AsNoTracking()
            join request in db.SessionExtensionRequests.AsNoTracking() on order.ExtensionRequestId equals request.Id
            from invoice in db.SessionInvoices.AsNoTracking()
            where invoice.SessionId == request.SessionId && request.ReviewedAt == (DateTime?)invoice.CreatedAtUtc &&
                  order.CreatedAtUtc >= oldest && order.CreatedAtUtc <= newest && request.RequestStatus == ExtensionRequestStatuses.Approved &&
                  invoice.InvoiceStatus == "ISSUED" && invoice.TotalAmount > 0 &&
                  db.GamingSessions.Any(s => s.Id == request.SessionId && s.SessionStatus != SessionStatuses.Cancelled) &&
                  !db.AuditLogs.Any(a => a.TargetId == request.Id && a.Action == CustomerSessionService.UnpaidExtensionAction)
            orderby order.CreatedAtUtc
            select new { order.IdempotencyKey, RequestId = request.Id, request.SessionId, InvoiceId = invoice.Id, invoice.TotalAmount })
            .Take(20).ToListAsync(ct);

        var settled = 0;
        foreach (var extension in unpaid)
        {
            try
            {
                await wallets.DebitForInvoiceAsync(extension.InvoiceId, extension.TotalAmount, extension.IdempotencyKey,
                    CustomerSessionService.SelfServiceActorId, reference: $"Self-service extension {extension.SessionId.ToString()[..8].ToUpperInvariant()}", ct: ct);
                settled++;
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException)
            {
                db.ChangeTracker.Clear();
                await CustomerSessionService.ReportUnpaidExtensionAsync(db, extension.RequestId, extension.SessionId, extension.InvoiceId,
                    extension.TotalAmount, ex.Message, ct);
                settled++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogWarning(ex, "Extension {RequestId} could not be settled yet.", extension.RequestId);
                db.ChangeTracker.Clear();
            }
        }
        return settled;
    }

    private async Task<bool> ReconcileOneAsync(SessionActivation activation, DateTime now, CancellationToken ct)
    {
        var refundKey = RefundKey(activation.SessionId);
        var session = await db.GamingSessions.AsNoTracking().FirstAsync(s => s.Id == activation.SessionId, ct);
        if (session.SessionStatus is not (SessionStatuses.Active or SessionStatuses.Paused or SessionStatuses.Created))
        {
            // Our own compensation may have committed before a restart: then it is REFUNDED, not staff-handled.
            if (await db.SessionPayments.AsNoTracking().AnyAsync(p => p.IdempotencyKey == refundKey, ct))
                return await ResolveAsync(activation.Id, "REFUNDED", "Wallet refunded and session cancelled (completed after restart).", null, ct);
            return await ResolveAsync(activation.Id, "SUPERSEDED", $"Session became {session.SessionStatus} before activation was confirmed.", null, ct);
        }

        // The activation record is written before the debit, so it may not be paid (yet). An unpaid session is never "ACTIVE".
        if (!await db.SessionPayments.AsNoTracking().AnyAsync(p => p.InvoiceId == activation.InvoiceId && p.PaymentStatus == "PAID", ct))
        {
            if (now < activation.DeadlineUtc) return false; // the sale may still be writing the payment
            await sessions.CancelSessionAsync(activation.SessionId, CustomerSessionService.SelfServiceActorId, "WALLET_PAYMENT_FAILED", ct);
            await CancelWaitingUnlocksAsync(activation, now, ct);
            ReportNeverPaid(activation.SessionId, activation.DeviceId, now);
            return await ResolveAsync(activation.Id, "SUPERSEDED", CustomerSessionService.NeverPaidDetail, null, ct);
        }

        var command = await db.DeviceCommands.AsNoTracking()
            .Where(c => c.DeviceId == activation.DeviceId && c.CommandType == CommandTypes.Unlock && c.RequestedBy == CustomerSessionService.SelfServiceActorId &&
                        c.RequestedAt >= activation.CreatedAtUtc.AddMinutes(-2))
            .OrderByDescending(c => c.RequestedAt).FirstOrDefaultAsync(ct);
        if (command?.CommandStatus == "SUCCEEDED")
            return await ResolveAsync(activation.Id, "ACTIVE", "Unlock confirmed by the Agent.", command.Id, ct);

        var failed = command?.CommandStatus is "FAILED" or "EXPIRED" or "CANCELLED" or "UNKNOWN";
        if (!failed && now < activation.DeadlineUtc) return false; // still waiting for the acknowledgement

        // Compensate: refund once (idempotent key), then cancel the session (the Agent locks the station).
        var reason = failed ? $"Unlock command {command!.CommandStatus.ToLowerInvariant()}" : "Unlock not confirmed before the deadline";
        try
        {
            await wallets.RefundToWalletAsync(activation.InvoiceId, activation.Amount, refundKey,
                CustomerSessionService.SelfServiceActorId, "The gaming PC could not be unlocked: automatic refund.", ct: ct);
            var current = await db.GamingSessions.AsNoTracking().Where(s => s.Id == activation.SessionId).Select(s => s.SessionStatus).FirstAsync(ct);
            if (current is SessionStatuses.Active or SessionStatuses.Paused or SessionStatuses.Created)
                await sessions.CancelSessionAsync(activation.SessionId, CustomerSessionService.SelfServiceActorId, "ACTIVATION_FAILED", ct);
            await CancelWaitingUnlocksAsync(activation, now, ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException or SessionConflictException or DbUpdateException)
        {
            db.ChangeTracker.Clear();
            var row = await db.SessionActivations.FirstAsync(a => a.Id == activation.Id, ct);
            if (row.Status != "PENDING_UNLOCK") return false;
            row.Attempts++;
            row.Detail = Trim($"Compensation attempt failed: {ex.Message}");
            if (now > activation.DeadlineUtc + ReviewAfter)
            {
                row.Status = "REVIEW";
                row.ResolvedAtUtc = now;
                db.AuditLogs.Add(new AuditLog { UserId = CustomerSessionService.SelfServiceActorId, Action = "SESSION_ACTIVATION_NEEDS_REVIEW", TargetType = "GamingSession",
                    TargetId = activation.SessionId, Details = JsonSerializer.Serialize(new { activation.Amount, reason, error = row.Detail }), OccurredAt = now });
                Notify("SESSION_ACTIVATION_REVIEW", activation, now, reason);
            }
            await db.SaveChangesAsync(ct);
            if (row.Status != "REVIEW") return false;
            // The money could not be returned automatically: still never leave the PC usable. Ending the session locks it;
            // staff settle the payment from the review notification.
            try
            {
                var current = await db.GamingSessions.AsNoTracking().Where(s => s.Id == activation.SessionId).Select(s => s.SessionStatus).FirstAsync(ct);
                if (current is SessionStatuses.Active or SessionStatuses.Paused)
                    await sessions.EndSessionAsync(activation.SessionId, CustomerSessionService.SelfServiceActorId, "ACTIVATION_FAILED_REVIEW", ct);
            }
            catch (Exception endError) when (endError is not OperationCanceledException)
            {
                logger?.LogError(endError, "Activation {SessionId} needs review and its session could not be ended.", activation.SessionId);
            }
            return true;
        }
        db.AuditLogs.Add(new AuditLog { UserId = CustomerSessionService.SelfServiceActorId, Action = "SESSION_ACTIVATION_FAILED_REFUNDED", TargetType = "GamingSession",
            TargetId = activation.SessionId, Details = JsonSerializer.Serialize(new { activation.Amount, reason, commandId = command?.Id }), OccurredAt = now });
        Notify("SESSION_ACTIVATION_FAILED", activation, now, reason);
        return await ResolveAsync(activation.Id, "REFUNDED", reason + "; wallet refunded and session cancelled.", command?.Id, ct);
    }

    /// <summary>An UNLOCK still waiting for the Agent must never run later; the cancellation already queued a LOCK.</summary>
    private async Task CancelWaitingUnlocksAsync(SessionActivation activation, DateTime now, CancellationToken ct)
    {
        var stale = await db.DeviceCommands.Where(c => c.DeviceId == activation.DeviceId && c.CommandType == CommandTypes.Unlock &&
                c.RequestedBy == CustomerSessionService.SelfServiceActorId && c.CommandStatus == "PENDING" && c.RequestedAt >= activation.CreatedAtUtc.AddMinutes(-2))
            .ToListAsync(ct);
        foreach (var c in stale) { c.CommandStatus = "CANCELLED"; c.CompletedAt = now; c.ErrorMessage = "Activation failed; the session was cancelled."; }
        if (stale.Count > 0) await db.SaveChangesAsync(ct);
    }

    /// <summary>Audit and staff notice for a session cancelled because it was never paid (the caller saves).</summary>
    private void ReportNeverPaid(Guid sessionId, Guid deviceId, DateTime now)
    {
        var payload = JsonSerializer.Serialize(new { sessionId, deviceId, reason = CustomerSessionService.NeverPaidDetail, timestamp = now });
        db.AuditLogs.Add(new AuditLog { UserId = CustomerSessionService.SelfServiceActorId, Action = "SESSION_ACTIVATION_UNPAID_CANCELLED",
            TargetType = "GamingSession", TargetId = sessionId, Details = payload, OccurredAt = now });
        db.NotificationOutbox.Add(new NotificationOutbox
        {
            EventType = "SESSION_ACTIVATION_UNPAID_CANCELLED", TargetGroup = "AdminDashboard", MethodName = "SessionActivation",
            CreatedAtUtc = now, NextAttemptAtUtc = now, PayloadJson = payload,
        });
    }

    private async Task<bool> ResolveAsync(Guid id, string status, string detail, Guid? commandId, CancellationToken ct)
    {
        var row = await db.SessionActivations.FirstAsync(a => a.Id == id, ct);
        if (row.Status != "PENDING_UNLOCK") return false; // resolved concurrently
        row.Status = status;
        row.Detail = Trim(detail);
        row.UnlockCommandId = commandId ?? row.UnlockCommandId;
        row.ResolvedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return true;
    }

    private void Notify(string eventType, SessionActivation activation, DateTime now, string reason) =>
        db.NotificationOutbox.Add(new NotificationOutbox
        {
            EventType = eventType, TargetGroup = "AdminDashboard", MethodName = "SessionActivation", CreatedAtUtc = now, NextAttemptAtUtc = now,
            PayloadJson = JsonSerializer.Serialize(new { sessionId = activation.SessionId, deviceId = activation.DeviceId, amount = activation.Amount, reason, timestamp = now }),
        });

    public static string RefundKey(Guid sessionId) => $"activation-refund:{sessionId:N}";

    private static string Trim(string value) => value.Length > 400 ? value[..400] : value;
}

/// <summary>Runs <see cref="SessionActivationReconciler"/> every 5 seconds (and once at start-up, after a restart).</summary>
public sealed class SessionActivationReconcilerService(IServiceScopeFactory scopes, ILogger<SessionActivationReconcilerService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                if (scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>().Database.IsRelational())
                    await scope.ServiceProvider.GetRequiredService<SessionActivationReconciler>().ReconcileAsync(ct: stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Session activation reconciliation pass failed."); }
            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); } catch (OperationCanceledException) { }
        }
    }
}
