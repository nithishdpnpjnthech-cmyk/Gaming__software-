using System.Data;
using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;
using GamingCafe.Api.Hubs;

namespace GamingCafe.Api.Services;

public sealed class BillingService(GamingCafeDbContext db)
{
    private static bool IsLegacyDiscount(SessionPayment p) => p.PaymentType == "ADJUSTMENT" && p.Amount < 0 && p.PaymentStatus == "PAID";
    public static decimal LegacyDiscountTotal(SessionInvoice invoice) => -invoice.Payments.Where(IsLegacyDiscount).Sum(p => p.Amount);
    public static decimal CollectedTotal(SessionInvoice invoice) =>
        invoice.Payments.Where(p => p.PaymentStatus is "PAID" or "REFUNDED" && !IsLegacyDiscount(p)).Sum(p => p.Amount);

    public async Task<(List<SessionInvoice> Items, int TotalCount)> ListInvoicesPagedAsync(
        int offset,
        int limit,
        CancellationToken ct,
        Guid? sessionId = null,
        string? status = null,
        Guid? customerId = null,
        string? search = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        Guid? branchId = null)
    {
        if (offset < 0 || limit < 1 || limit > 100) throw new ArgumentException("Invalid pagination.");
        var query = db.SessionInvoices.AsNoTracking()
            .Include(x => x.Payments)
                .ThenInclude(p => p.RecordedByUser)
            .Include(x => x.Session)
                .ThenInclude(s => s!.Device)
            .AsQueryable();

        if (branchId.HasValue)
            query = query.Where(invoice => invoice.Session != null && invoice.Session.BranchId == branchId.Value);

        if (sessionId.HasValue)
            query = query.Where(x => x.SessionId == sessionId.Value);
        if (customerId.HasValue)
            query = query.Where(x => x.Session != null && x.Session.CustomerId == customerId.Value);
        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalizedStatuses = status
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => s.ToUpperInvariant())
                .Distinct()
                .ToList();
            if (normalizedStatuses.Count > 0)
                query = query.Where(x => normalizedStatuses.Contains(x.InvoiceStatus));
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(x =>
                x.InvoiceNumber.ToLower().Contains(term) ||
                (x.Session != null && (
                    x.Session.CustomerName.ToLower().Contains(term) ||
                    (x.Session.CustomerPhone != null && x.Session.CustomerPhone.ToLower().Contains(term)) ||
                    (x.Session.Device != null && x.Session.Device.DeviceCode.ToLower().Contains(term)))));
        }
        if (fromUtc.HasValue)
            query = query.Where(x => x.CreatedAtUtc >= EnsureUtc(fromUtc.Value));
        if (toUtc.HasValue)
            query = query.Where(x => x.CreatedAtUtc <= EnsureUtc(toUtc.Value));

        var totalCount = await query.CountAsync(ct);
        var items = await query.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id)
            .Skip(offset).Take(limit).ToListAsync(ct);
        return (items, totalCount);
    }

    public async Task<List<SessionInvoice>> ListInvoicesAsync(
        int offset, int limit, CancellationToken ct, Guid? sessionId = null, string? status = null,
        Guid? customerId = null, string? search = null, DateTime? fromUtc = null, DateTime? toUtc = null,
        Guid? branchId = null)
        => (await ListInvoicesPagedAsync(offset, limit, ct, sessionId, status, customerId, search, fromUtc, toUtc, branchId)).Items;

    public Task<SessionInvoice?> GetInvoiceAsync(Guid id, CancellationToken ct) =>
        db.SessionInvoices.AsNoTracking()
            .Include(x => x.Payments)
                .ThenInclude(p => p.RecordedByUser)
            .Include(x => x.Session)
                .ThenInclude(s => s!.Device)
            .FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task<(List<SessionPayment> Items, int TotalCount)> ListPaymentsPagedAsync(
        int offset,
        int limit,
        CancellationToken ct,
        Guid? invoiceId = null,
        Guid? sessionId = null,
        Guid? customerId = null,
        string? status = null,
        string? paymentMethod = null,
        string? search = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        Guid? branchId = null)
    {
        if (offset < 0 || limit < 1 || limit > 100) throw new ArgumentException("Invalid pagination.");
        var query = db.SessionPayments.AsNoTracking()
            .Include(p => p.Invoice)
            .Include(p => p.RecordedByUser)
            .Include(p => p.Session)
                .ThenInclude(s => s!.Device)
            .AsQueryable();

        if (branchId.HasValue)
            query = query.Where(payment => payment.Session != null && payment.Session.BranchId == branchId.Value);

        if (invoiceId.HasValue)
            query = query.Where(p => p.InvoiceId == invoiceId.Value);
        if (sessionId.HasValue)
            query = query.Where(p => p.SessionId == sessionId.Value);
        if (customerId.HasValue)
            query = query.Where(p => p.Session != null && p.Session.CustomerId == customerId.Value);
        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim().ToUpperInvariant();
            query = query.Where(p => p.PaymentStatus == normalized);
        }
        if (!string.IsNullOrWhiteSpace(paymentMethod))
        {
            var method = paymentMethod.Trim().ToUpperInvariant();
            query = query.Where(p => p.PaymentMethod == method);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(p =>
                (p.Invoice != null && p.Invoice.InvoiceNumber.ToLower().Contains(term)) ||
                (p.PaymentReference != null && p.PaymentReference.ToLower().Contains(term)) ||
                (p.Session != null && (
                    p.Session.CustomerName.ToLower().Contains(term) ||
                    (p.Session.Device != null && p.Session.Device.DeviceCode.ToLower().Contains(term)))));
        }
        if (fromUtc.HasValue)
            query = query.Where(p => p.PaidAt >= EnsureUtc(fromUtc.Value));
        if (toUtc.HasValue)
            query = query.Where(p => p.PaidAt <= EnsureUtc(toUtc.Value));

        var totalCount = await query.CountAsync(ct);
        var items = await query.OrderByDescending(p => p.PaidAt).ThenByDescending(p => p.Id)
            .Skip(offset).Take(limit).ToListAsync(ct);
        return (items, totalCount);
    }

    public async Task<List<SessionPayment>> ListPaymentsAsync(
        int offset,
        int limit,
        CancellationToken ct,
        Guid? invoiceId = null,
        Guid? sessionId = null,
        Guid? customerId = null,
        string? status = null,
        string? paymentMethod = null,
        string? search = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null)
        => (await ListPaymentsPagedAsync(offset, limit, ct, invoiceId, sessionId, customerId, status, paymentMethod, search, fromUtc, toUtc)).Items;

    /// <summary>Returns the payment already recorded under <paramref name="key"/> when it is the same operation (idempotent replay).</summary>
    private async Task<SessionPayment?> FindReplayAsync(string key, Func<SessionPayment, bool> sameOperation, CancellationToken ct)
    {
        var existing = await db.SessionPayments.AsNoTracking().FirstOrDefaultAsync(x => x.IdempotencyKey == key, ct);
        if (existing != null && !sameOperation(existing))
            throw new InvalidOperationException("The idempotency key is already used for a different payment.");
        return existing;
    }

    /// <summary>
    /// Records once per idempotency key. A request that loses a race to an identical request with the same key
    /// (unique key violation, concurrency token, or the invoice already settled by it) returns that request's payment
    /// instead of an error; any other failure is rethrown unchanged.
    /// </summary>
    private async Task<SessionPayment> RecordOnceAsync(string key, Func<SessionPayment, bool> sameOperation, Func<Task<SessionPayment>> record, CancellationToken ct)
    {
        if (await FindReplayAsync(key, sameOperation, ct) is { } replay) return replay;
        try { return await record(); }
        catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException)
        {
            var concurrent = await FindReplayAsync(key, sameOperation, ct);
            if (concurrent == null) throw;
            db.ChangeTracker.Clear(); // discard this request's failed, never-persisted changes
            return concurrent;
        }
    }

    public async Task<SessionPayment> ConfirmCashAsync(Guid invoiceId, decimal amount, string key, Guid staffId, CancellationToken ct, bool allowPartial = false, string? reference = null)
    {
        if (staffId == Guid.Empty || amount <= 0 || decimal.Round(amount, 2) != amount ||
            string.IsNullOrWhiteSpace(key) || key.Length > 128)
            throw new ArgumentException("A staff identity, positive amount with at most two decimals and idempotency key are required.");

        return await RecordOnceAsync(key,
            p => p.InvoiceId == invoiceId && p.Amount == amount && p.PaymentMethod == "CASH" && p.PaymentStatus == "PAID",
            () => RecordCashAsync(invoiceId, amount, key, staffId, allowPartial, reference, ct), ct);
    }

    private async Task<SessionPayment> RecordCashAsync(Guid invoiceId, decimal amount, string key, Guid staffId, bool allowPartial, string? reference, CancellationToken ct)
    {
        var cleanRef = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
        var boundedRef = cleanRef != null && cleanRef.Length > 100 ? cleanRef[..100] : cleanRef;

        await using var tx = db.Database.IsNpgsql()
            && db.Database.CurrentTransaction == null
            && System.Transactions.TransactionsDatabaseFacadeExtensions.GetEnlistedTransaction(db.Database) == null
            && System.Transactions.Transaction.Current == null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct)
            : null;

        var invoice = await db.SessionInvoices.Include(x => x.Payments).Include(x => x.Session)
            .FirstOrDefaultAsync(x => x.Id == invoiceId, ct) ?? throw new KeyNotFoundException("Invoice not found.");
        if (invoice.InvoiceStatus is not ("ISSUED" or "PARTIALLY_PAID") || invoice.Session == null || invoice.Session.SessionStatus == "CANCELLED")
            throw new InvalidOperationException("Invoice cannot be paid in its current state.");

        // Older discounts were stored as negative ADJUSTMENT rows: they reduce what is owed, they are not money received.
        var legacyDiscounts = LegacyDiscountTotal(invoice);
        var confirmed = CollectedTotal(invoice);
        var remaining = invoice.TotalAmount - legacyDiscounts - confirmed;
        if (amount > remaining)
            throw new InvalidOperationException("Cash confirmation cannot exceed the remaining invoice balance.");
        if (!allowPartial && amount != remaining)
            throw new InvalidOperationException("Cash confirmation must match the remaining invoice balance.");

        var now = DateTime.UtcNow;
        if (now <= invoice.UpdatedAtUtc) now = invoice.UpdatedAtUtc.AddTicks(10);
        bool isFullPayment = (confirmed + amount) >= invoice.TotalAmount - legacyDiscounts;
        var payment = new SessionPayment
        {
            Id = Guid.NewGuid(),
            InvoiceId = invoice.Id,
            SessionId = invoice.SessionId,
            PaymentType = "ADJUSTMENT",
            Amount = amount,
            Currency = invoice.Currency,
            PaymentMethod = "CASH",
            PaymentReference = boundedRef,
            PaymentStatus = "PAID",
            IdempotencyKey = key,
            RecordedByUserId = staffId,
            PaidAt = now,
            CreatedAt = now
        };

        invoice.InvoiceStatus = isFullPayment ? "PAID" : "PARTIALLY_PAID";
        invoice.UpdatedAtUtc = now;

        var hasOtherUnpaid = await db.SessionInvoices.AnyAsync(x => x.SessionId == invoice.SessionId && x.Id != invoice.Id &&
            (x.InvoiceStatus == "ISSUED" || x.InvoiceStatus == "PARTIALLY_PAID"), ct);
        invoice.Session.PaymentStatus = (isFullPayment && !hasOtherUnpaid) ? "PAID" : "PARTIALLY_PAID";
        invoice.Session.UpdatedAt = now;

        db.SessionPayments.Add(payment);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = staffId,
            Action = isFullPayment ? "CASH_PAYMENT_CONFIRMED" : "PARTIAL_CASH_PAYMENT_CONFIRMED",
            TargetType = "SessionInvoice",
            TargetId = invoice.Id,
            Details = JsonSerializer.Serialize(new { paymentId = payment.Id, amount, currency = invoice.Currency, invoiceStatus = invoice.InvoiceStatus, idempotencyKey = key, reference = boundedRef }),
            OccurredAt = now
        });
        db.NotificationOutbox.Add(new NotificationOutbox
        {
            EventType = "PAYMENT_CONFIRMED",
            TargetGroup = AdminRealtime.BranchGroup(invoice.Session.BranchId),
            MethodName = "PaymentConfirmed",
            PayloadJson = JsonSerializer.Serialize(new { invoiceId = invoice.Id, sessionId = invoice.SessionId, paymentId = payment.Id, amount, invoiceStatus = invoice.InvoiceStatus, timestamp = now }),
            CreatedAtUtc = now,
            NextAttemptAtUtc = now
        });

        try
        {
            await db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            if (tx != null) await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var raced = await db.SessionPayments.AsNoTracking().FirstOrDefaultAsync(x => x.IdempotencyKey == key, ct);
            if (raced != null)
            {
                if (raced.InvoiceId == invoiceId && raced.Amount == amount && raced.PaymentMethod == "CASH" && raced.PaymentStatus == "PAID")
                    return raced;
                throw new InvalidOperationException("The idempotency key is already used for a different payment.", ex);
            }
            throw new InvalidOperationException("Invoice or payment changed concurrently; refresh and retry with the same key.", ex);
        }
        return payment;
    }

    public async Task<SessionPayment> RecordPaymentFailureAsync(Guid invoiceId, decimal amount, string key, string reason, Guid staffId, CancellationToken ct)
    {
        if (staffId == Guid.Empty || amount <= 0 || decimal.Round(amount, 2) != amount ||
            string.IsNullOrWhiteSpace(key) || key.Length > 128 || string.IsNullOrWhiteSpace(reason) || reason.Length > 100)
            throw new ArgumentException("Staff identity, positive amount with at most two decimals, idempotency key, and a failure reason of at most 100 characters are required.");

        return await RecordOnceAsync(key,
            p => p.InvoiceId == invoiceId && p.Amount == amount && p.PaymentStatus == "FAILED" &&
                 p.PaymentMethod == "CASH" && p.PaymentType == "INITIAL_PAYMENT" &&
                 string.Equals(p.PaymentReference, reason.Trim(), StringComparison.Ordinal),
            () => RecordFailureAsync(invoiceId, amount, key, reason, staffId, ct), ct);
    }

    private async Task<SessionPayment> RecordFailureAsync(Guid invoiceId, decimal amount, string key, string reason, Guid staffId, CancellationToken ct)
    {
        var invoice = await db.SessionInvoices.Include(x => x.Session)
            .FirstOrDefaultAsync(x => x.Id == invoiceId, ct) ?? throw new KeyNotFoundException("Invoice not found.");
        if (invoice.InvoiceStatus is not ("ISSUED" or "PARTIALLY_PAID") || invoice.Session == null || invoice.Session.SessionStatus == "CANCELLED")
            throw new InvalidOperationException("Payment failure cannot be recorded for an invoice in its current state.");

        var now = DateTime.UtcNow;
        var trimmedReason = reason.Trim();
        var failedPayment = new SessionPayment
        {
            Id = Guid.NewGuid(),
            InvoiceId = invoice.Id,
            SessionId = invoice.SessionId,
            PaymentType = "INITIAL_PAYMENT",
            Amount = amount,
            Currency = invoice.Currency,
            PaymentMethod = "CASH",
            PaymentReference = trimmedReason.Length > 100 ? trimmedReason[..100] : trimmedReason,
            PaymentStatus = "FAILED",
            IdempotencyKey = key,
            RecordedByUserId = staffId,
            PaidAt = now,
            CreatedAt = now
        };

        db.SessionPayments.Add(failedPayment);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = staffId,
            Action = "PAYMENT_FAILED",
            TargetType = "SessionInvoice",
            TargetId = invoice.Id,
            Details = JsonSerializer.Serialize(new { paymentId = failedPayment.Id, amount, reason = trimmedReason }),
            OccurredAt = now
        });
        db.NotificationOutbox.Add(new NotificationOutbox
        {
            EventType = "PAYMENT_FAILED",
            TargetGroup = AdminRealtime.BranchGroup(invoice.Session.BranchId),
            MethodName = "PaymentFailed",
            PayloadJson = JsonSerializer.Serialize(new { invoiceId = invoice.Id, sessionId = invoice.SessionId, amount, reason = trimmedReason, timestamp = now }),
            CreatedAtUtc = now,
            NextAttemptAtUtc = now
        });

        await db.SaveChangesAsync(ct);
        return failedPayment;
    }

    public async Task<SessionPayment> ConfirmCashRefundAsync(
        Guid invoiceId,
        decimal amount,
        string key,
        Guid adminId,
        CancellationToken ct,
        string? reason = null,
        string? reference = null)
    {
        if (adminId == Guid.Empty || amount <= 0 || decimal.Round(amount, 2) != amount || string.IsNullOrWhiteSpace(key) || key.Length > 128)
            throw new ArgumentException("An administrator, positive amount with at most two decimals and idempotency key are required.");
        return await RecordOnceAsync(key,
            p => p.InvoiceId == invoiceId && p.Amount == -amount && p.PaymentType == "REFUND" && p.PaymentMethod == "CASH" && p.PaymentStatus == "REFUNDED",
            () => RecordCashRefundAsync(invoiceId, amount, key, adminId, reason, reference, ct), ct);
    }

    private async Task<SessionPayment> RecordCashRefundAsync(Guid invoiceId, decimal amount, string key, Guid adminId, string? reason, string? reference, CancellationToken ct)
    {
        await using var tx = db.Database.IsNpgsql()
            && db.Database.CurrentTransaction == null
            && System.Transactions.TransactionsDatabaseFacadeExtensions.GetEnlistedTransaction(db.Database) == null
            && System.Transactions.Transaction.Current == null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct)
            : null;

        var invoice = await db.SessionInvoices.Include(x => x.Payments).Include(x => x.Session)
            .FirstOrDefaultAsync(x => x.Id == invoiceId, ct) ?? throw new KeyNotFoundException("Invoice not found.");
        if (invoice.InvoiceStatus is not ("PAID" or "PARTIALLY_PAID") || invoice.Session == null)
            throw new InvalidOperationException("Only a paid or partially paid invoice can be refunded.");
        var confirmed = invoice.Payments.Where(x => x.PaymentStatus is "PAID" or "REFUNDED" && !IsLegacyDiscount(x)).ToList();
        if (confirmed.Any(x => x.PaymentMethod != "CASH") || amount != confirmed.Sum(x => x.Amount))
            throw new InvalidOperationException("Confirm the full recorded cash balance; non-cash and partial refunds are not supported.");

        var now = DateTime.UtcNow;
        if (now <= invoice.UpdatedAtUtc) now = invoice.UpdatedAtUtc.AddTicks(10);
        var cleanReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        var rawRef = string.IsNullOrWhiteSpace(reference) ? cleanReason : reference.Trim();
        var boundedRef = rawRef != null && rawRef.Length > 100 ? rawRef[..100] : rawRef;

        var refund = new SessionPayment
        {
            Id = Guid.NewGuid(),
            InvoiceId = invoice.Id,
            SessionId = invoice.SessionId,
            PaymentType = "REFUND",
            Amount = -amount,
            Currency = invoice.Currency,
            PaymentMethod = "CASH",
            PaymentReference = boundedRef,
            PaymentStatus = "REFUNDED",
            IdempotencyKey = key,
            RecordedByUserId = adminId,
            PaidAt = now,
            CreatedAt = now
        };
        invoice.InvoiceStatus = "REFUNDED";
        invoice.UpdatedAtUtc = now;
        var others = await db.SessionInvoices.Where(x => x.SessionId == invoice.SessionId && x.Id != invoice.Id).Select(x => x.InvoiceStatus).ToListAsync(ct);
        invoice.Session.PaymentStatus = others.Any(x => x is "PAID" or "PARTIALLY_PAID") ? "PARTIALLY_PAID" : others.Any(x => x == "ISSUED") ? "PENDING" : "REFUNDED";
        invoice.Session.UpdatedAt = now;
        db.SessionPayments.Add(refund);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = adminId,
            Action = "CASH_REFUND_CONFIRMED",
            TargetType = "SessionInvoice",
            TargetId = invoice.Id,
            Details = JsonSerializer.Serialize(new { paymentId = refund.Id, amount, currency = invoice.Currency, reason = cleanReason, reference = boundedRef }),
            OccurredAt = now
        });
        db.NotificationOutbox.Add(new NotificationOutbox
        {
            EventType = "REFUND_CONFIRMED",
            TargetGroup = AdminRealtime.BranchGroup(invoice.Session.BranchId),
            MethodName = "RefundConfirmed",
            PayloadJson = JsonSerializer.Serialize(new { invoiceId = invoice.Id, sessionId = invoice.SessionId, paymentId = refund.Id, amount, reason = cleanReason, timestamp = now }),
            CreatedAtUtc = now,
            NextAttemptAtUtc = now
        });

        try
        {
            await db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            if (tx != null) await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var raced = await db.SessionPayments.AsNoTracking().FirstOrDefaultAsync(x => x.IdempotencyKey == key, ct);
            if (raced != null)
            {
                if (raced.InvoiceId == invoiceId && raced.Amount == -amount && raced.PaymentType == "REFUND" && raced.PaymentMethod == "CASH" && raced.PaymentStatus == "REFUNDED")
                    return raced;
                throw new InvalidOperationException("The idempotency key is already used for a different payment.", ex);
            }
            throw new InvalidOperationException("Invoice or payment changed concurrently; refresh and retry with the same key.", ex);
        }
        return refund;
    }

    public async Task<SessionInvoice> VoidInvoiceAsync(Guid invoiceId, string reason, Guid adminId, CancellationToken ct)
    {
        if (adminId == Guid.Empty || string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("An administrator and void reason are required.");

        await using var tx = db.Database.IsNpgsql() && db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct)
            : null;

        var invoice = await db.SessionInvoices
            .Include(x => x.Payments)
            .Include(x => x.Session)
            .FirstOrDefaultAsync(x => x.Id == invoiceId, ct) ?? throw new KeyNotFoundException("Invoice not found.");

        if (invoice.InvoiceStatus == "CANCELLED")
            throw new InvalidOperationException("Invoice is already voided/cancelled.");
        if (invoice.InvoiceStatus != "ISSUED")
            throw new InvalidOperationException("Only unpaid ISSUED invoices can be voided. Confirm a refund for paid invoices instead.");

        var netPaid = invoice.Payments.Where(p => p.PaymentStatus is "PAID" or "REFUNDED").Sum(p => p.Amount);
        if (netPaid != 0)
            throw new InvalidOperationException("Cannot void an invoice with recorded net payments. Refund recorded cash first.");

        var now = DateTime.UtcNow;
        if (now <= invoice.UpdatedAtUtc) now = invoice.UpdatedAtUtc.AddTicks(10);
        var cleanReason = reason.Trim();
        var previousStatus = invoice.InvoiceStatus;

        invoice.InvoiceStatus = "CANCELLED";
        invoice.UpdatedAtUtc = now;

        if (invoice.Session != null)
        {
            var others = await db.SessionInvoices
                .Where(x => x.SessionId == invoice.SessionId && x.Id != invoice.Id)
                .Select(x => x.InvoiceStatus)
                .ToListAsync(ct);
            if (!others.Any(s => s is "PAID" or "PARTIALLY_PAID" or "ISSUED"))
            {
                invoice.Session.PaymentStatus = others.Any(s => s == "REFUNDED") ? "REFUNDED" : "PENDING";
                invoice.Session.UpdatedAt = now;
            }
        }

        db.AuditLogs.Add(new AuditLog
        {
            UserId = adminId,
            Action = "INVOICE_VOIDED",
            TargetType = "SessionInvoice",
            TargetId = invoice.Id,
            Details = JsonSerializer.Serialize(new { invoice.InvoiceNumber, previousStatus, reason = cleanReason }),
            OccurredAt = now
        });
        db.NotificationOutbox.Add(new NotificationOutbox
        {
            EventType = "INVOICE_VOIDED",
            TargetGroup = invoice.Session is null ? "AdminDashboard" : AdminRealtime.BranchGroup(invoice.Session.BranchId),
            MethodName = "PaymentFailed",
            PayloadJson = JsonSerializer.Serialize(new { invoiceId = invoice.Id, sessionId = invoice.SessionId, reason = cleanReason, timestamp = now }),
            CreatedAtUtc = now,
            NextAttemptAtUtc = now
        });

        try
        {
            await db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            if (tx != null) await tx.RollbackAsync(ct);
            throw new InvalidOperationException("Invoice changed concurrently; refresh and retry.", ex);
        }
        return invoice;
    }

    private static DateTime EnsureUtc(DateTime dt) =>
        dt.Kind == DateTimeKind.Utc ? dt : dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt.ToUniversalTime();

    public Task<SessionPayment> ConfirmWalletPaymentAsync(
        Guid invoiceId,
        decimal amount,
        string key,
        Guid staffId,
        CancellationToken ct,
        bool allowPartial = false)
    {
        return Task.FromException<SessionPayment>(
            new InvalidOperationException("Wallet payments are not available in the current release."));
    }
}
