using System.Data;
using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace GamingCafe.Api.Services;

/// <summary>The same idempotency key was sent again with a different payload. Never treated as a retry.</summary>
public sealed class IdempotencyKeyReusedException(string message) : InvalidOperationException(message);

/// <summary>Result of a payment operation. <see cref="Replayed"/> is true when the key was seen before and nothing new was written.</summary>
public sealed record PaymentOutcome(SessionPayment Payment, PaymentReceipt? Receipt, SessionInvoice Invoice, InvoiceBalance Balance, bool Replayed);

/// <summary>
/// Invoice payments (M02 payment recording, built on the A03 billing service).
/// Every operation runs in one database transaction that first locks the invoice row, so concurrent payments on an
/// invoice are serialized. A retry with the same idempotency key and payload returns the first result; the same key
/// with a different payload is rejected. Ledger rows are never updated or deleted: refunds, voids and corrections are
/// new rows that name the payment they act on, and every money-moving row gets exactly one receipt.
/// </summary>
public sealed class BillingService(GamingCafeDbContext db)
{
    private const string KeyReusedMessage = "The idempotency key is already used for a different payment.";
    private static long _inMemoryReceiptSequence;

    public static decimal LegacyDiscountTotal(SessionInvoice invoice) => PaymentLedger.Balance(invoice).LegacyDiscount;
    public static decimal CollectedTotal(SessionInvoice invoice) => PaymentLedger.Balance(invoice).NetReceived;

    public async Task<(List<SessionInvoice> Items, int TotalCount)> ListInvoicesPagedAsync(
        int offset,
        int limit,
        CancellationToken ct,
        Guid? sessionId = null,
        string? status = null,
        Guid? customerId = null,
        string? search = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null)
    {
        if (offset < 0 || limit < 1 || limit > 100) throw new ArgumentException("Invalid pagination.");
        var query = db.SessionInvoices.AsNoTracking()
            .Include(x => x.Payments)
                .ThenInclude(p => p.RecordedByUser)
            .Include(x => x.Payments)
                .ThenInclude(p => p.Receipt)
            .Include(x => x.Session)
                .ThenInclude(s => s!.Device)
            .AsQueryable();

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
        int offset,
        int limit,
        CancellationToken ct,
        Guid? sessionId = null,
        string? status = null,
        Guid? customerId = null,
        string? search = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null)
        => (await ListInvoicesPagedAsync(offset, limit, ct, sessionId, status, customerId, search, fromUtc, toUtc)).Items;

    public Task<SessionInvoice?> GetInvoiceAsync(Guid id, CancellationToken ct) =>
        db.SessionInvoices.AsNoTracking()
            .Include(x => x.Payments)
                .ThenInclude(p => p.RecordedByUser)
            .Include(x => x.Payments)
                .ThenInclude(p => p.Receipt)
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
        DateTime? toUtc = null)
    {
        if (offset < 0 || limit < 1 || limit > 100) throw new ArgumentException("Invalid pagination.");
        var query = db.SessionPayments.AsNoTracking()
            .Include(p => p.Invoice)
            .Include(p => p.RecordedByUser)
            .Include(p => p.Receipt)
            .Include(p => p.Session)
                .ThenInclude(s => s!.Device)
            .AsQueryable();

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

    public async Task<(SessionInvoice Invoice, InvoiceBalance Balance)> GetBalanceAsync(Guid invoiceId, CancellationToken ct)
    {
        var invoice = await GetInvoiceAsync(invoiceId, ct) ?? throw new KeyNotFoundException("Invoice not found.");
        return (invoice, PaymentLedger.Balance(invoice));
    }

    public Task<PaymentReceipt?> GetReceiptForPaymentAsync(Guid paymentId, CancellationToken ct) =>
        db.PaymentReceipts.AsNoTracking().Include(r => r.IssuedByUser).FirstOrDefaultAsync(r => r.PaymentId == paymentId, ct);

    public Task<PaymentReceipt?> GetReceiptByNumberAsync(string receiptNumber, CancellationToken ct) =>
        db.PaymentReceipts.AsNoTracking().Include(r => r.IssuedByUser).FirstOrDefaultAsync(r => r.ReceiptNumber == receiptNumber.Trim(), ct);

    public Task<List<PaymentReceipt>> ListReceiptsForInvoiceAsync(Guid invoiceId, CancellationToken ct) =>
        db.PaymentReceipts.AsNoTracking().Include(r => r.IssuedByUser)
            .Where(r => r.InvoiceId == invoiceId).OrderBy(r => r.IssuedAtUtc).ThenBy(r => r.ReceiptNumber).ToListAsync(ct);

    // ---------------------------------------------------------------- payments

    /// <summary>
    /// Records money received against an invoice. Partial payments need <paramref name="allowPartial"/>; a payment
    /// above the outstanding balance is always rejected (no overpayment policy is approved). UPI and CARD need the
    /// transaction reference from the terminal or app; nothing is sent to a payment gateway.
    /// </summary>
    public async Task<PaymentOutcome> RecordPaymentAsync(
        Guid invoiceId, decimal amount, string paymentMethod, string key, Guid actorId, CancellationToken ct,
        bool allowPartial = false, string? reference = null)
    {
        var method = (paymentMethod ?? string.Empty).Trim().ToUpperInvariant();
        var cleanRef = PaymentLedger.Clean(reference, 100);
        RequireActor(actorId);
        RequireAmount(amount);
        RequireKey(key);
        if (!PaymentLedgerTypes.RecordableMethods.Contains(method))
            throw new ArgumentException("Payment method must be CASH, UPI or CARD.");
        if (PaymentLedgerTypes.RequiresReference(method) && cleanRef == null)
            throw new ArgumentException($"A {method} payment needs the transaction reference.");

        var fingerprint = PaymentLedger.Fingerprint("PAYMENT", invoiceId, amount, method, cleanRef, null, allowPartial);
        return await ExecuteOnceAsync(key, fingerprint,
            // Rows from the earlier cash flow carry no fingerprint; compare their fields instead.
            p => p.InvoiceId == invoiceId && p.Amount == amount && p.PaymentMethod == method && p.PaymentStatus == PaymentLedger.StatusPaid && p.RelatedPaymentId == null,
            () => WriteAsync(invoiceId, actorId, async (invoice, balance, now) =>
            {
                if (invoice.InvoiceStatus is not ("ISSUED" or "PARTIALLY_PAID") || invoice.Session == null || invoice.Session.SessionStatus == "CANCELLED")
                    throw new InvalidOperationException("Invoice cannot be paid in its current state.");
                if (amount > balance.Outstanding)
                    throw new InvalidOperationException($"Payment of {amount:0.00} exceeds the outstanding balance of {balance.Outstanding:0.00}; overpayment is not permitted.");
                if (!allowPartial && amount != balance.Outstanding)
                    throw new InvalidOperationException($"Payment must equal the outstanding balance of {balance.Outstanding:0.00}; set allowPartial for an approved partial payment.");

                var isExtension = await db.SessionInvoices.AnyAsync(x => x.SessionId == invoice.SessionId && x.CreatedAtUtc < invoice.CreatedAtUtc, ct);
                return new LedgerEntry(new SessionPayment
                {
                    Id = Guid.NewGuid(),
                    InvoiceId = invoice.Id,
                    SessionId = invoice.SessionId,
                    PaymentType = isExtension ? PaymentLedgerTypes.ExtensionPayment : PaymentLedgerTypes.InitialPayment,
                    Amount = amount,
                    Currency = invoice.Currency,
                    PaymentMethod = method,
                    PaymentReference = cleanRef,
                    PaymentStatus = PaymentLedger.StatusPaid,
                    IdempotencyKey = key,
                    RequestFingerprint = fingerprint,
                    RecordedByUserId = actorId,
                    PaidAt = now,
                    CreatedAt = now
                }, PaymentReceipt.TypePayment, method == PaymentLedgerTypes.Cash
                    ? (amount == balance.Outstanding ? "CASH_PAYMENT_CONFIRMED" : "PARTIAL_CASH_PAYMENT_CONFIRMED")
                    : (amount == balance.Outstanding ? "PAYMENT_RECORDED" : "PARTIAL_PAYMENT_RECORDED"),
                    "PAYMENT_CONFIRMED", "PaymentConfirmed");
            }, ct), ct);
    }

    /// <summary>Cash settlement used by the A03 billing page and session screens. Same rules as <see cref="RecordPaymentAsync"/>.</summary>
    public async Task<SessionPayment> ConfirmCashAsync(Guid invoiceId, decimal amount, string key, Guid staffId, CancellationToken ct, bool allowPartial = false, string? reference = null)
    {
        if (staffId == Guid.Empty || amount <= 0 || decimal.Round(amount, 2) != amount ||
            string.IsNullOrWhiteSpace(key) || key.Length > 128)
            throw new ArgumentException("A staff identity, positive amount with at most two decimals and idempotency key are required.");
        return (await RecordPaymentAsync(invoiceId, amount, PaymentLedgerTypes.Cash, key, staffId, ct, allowPartial, reference)).Payment;
    }

    /// <summary>Returns part or all of one payment, by the payment's own method. The balance owed does not reopen.</summary>
    public async Task<PaymentOutcome> RefundPaymentAsync(Guid paymentId, decimal amount, string key, string reason, Guid adminId, CancellationToken ct, string? reference = null)
    {
        RequireActor(adminId);
        RequireAmount(amount);
        RequireKey(key);
        var cleanReason = PaymentLedger.Clean(reason, 500) ?? throw new ArgumentException("A refund reason is required.");
        var cleanRef = PaymentLedger.Clean(reference, 100);
        var fingerprint = PaymentLedger.Fingerprint("REFUND", paymentId, amount, null, cleanRef, cleanReason, false);
        return await ExecuteOnceAsync(key, fingerprint, _ => false,
            () => WriteOnPaymentAsync(paymentId, adminId, (invoice, balance, target, remaining, now) =>
            {
                if (invoice.InvoiceStatus == "CANCELLED")
                    throw new InvalidOperationException("A cancelled invoice cannot be refunded.");
                var refundable = Math.Min(remaining, balance.NetReceived);
                if (amount > refundable)
                    throw new InvalidOperationException($"Refund of {amount:0.00} exceeds the {refundable:0.00} that can still be refunded on this payment.");
                return Reversal(invoice, target, PaymentLedgerTypes.Refund, -amount, PaymentLedger.StatusRefunded, key, fingerprint,
                    cleanReason, cleanRef ?? target.PaymentReference, adminId, now, PaymentReceipt.TypeRefund, "PAYMENT_REFUNDED", "REFUND_CONFIRMED", "RefundConfirmed");
            }, ct), ct);
    }

    /// <summary>Reverses a payment recorded in error, in full. A payment that already has refunds or corrections cannot be voided.</summary>
    public async Task<PaymentOutcome> VoidPaymentAsync(Guid paymentId, string key, string reason, Guid adminId, CancellationToken ct)
    {
        RequireActor(adminId);
        RequireKey(key);
        var cleanReason = PaymentLedger.Clean(reason, 500) ?? throw new ArgumentException("A void reason is required.");
        var fingerprint = PaymentLedger.Fingerprint("VOID", paymentId, 0m, null, null, cleanReason, false);
        return await ExecuteOnceAsync(key, fingerprint, _ => false,
            () => WriteOnPaymentAsync(paymentId, adminId, (invoice, _, target, remaining, now) =>
            {
                if (invoice.InvoiceStatus == "CANCELLED")
                    throw new InvalidOperationException("A cancelled invoice cannot be changed.");
                if (invoice.Payments.Any(p => p.RelatedPaymentId == target.Id))
                    throw new InvalidOperationException("This payment already has a refund, void or correction; refund the remaining amount instead.");
                return Reversal(invoice, target, PaymentLedgerTypes.Void, -remaining, PaymentLedger.StatusPaid, key, fingerprint,
                    cleanReason, target.PaymentReference, adminId, now, PaymentReceipt.TypeVoid, "PAYMENT_VOIDED", "PAYMENT_VOIDED", "PaymentVoided");
            }, ct), ct);
    }

    /// <summary>Corrects the amount recorded for a payment up or down. Never takes the payment below zero or the invoice past what is due.</summary>
    public async Task<PaymentOutcome> AdjustPaymentAsync(Guid paymentId, decimal amount, string key, string reason, Guid adminId, CancellationToken ct)
    {
        RequireActor(adminId);
        RequireKey(key);
        if (amount == 0 || decimal.Round(amount, 2) != amount)
            throw new ArgumentException("An adjustment needs a non-zero amount with at most two decimals.");
        var cleanReason = PaymentLedger.Clean(reason, 500) ?? throw new ArgumentException("An adjustment reason is required.");
        var fingerprint = PaymentLedger.Fingerprint("ADJUSTMENT", paymentId, amount, null, null, cleanReason, false);
        return await ExecuteOnceAsync(key, fingerprint, _ => false,
            () => WriteOnPaymentAsync(paymentId, adminId, (invoice, balance, target, remaining, now) =>
            {
                if (invoice.InvoiceStatus == "CANCELLED")
                    throw new InvalidOperationException("A cancelled invoice cannot be changed.");
                if (amount > 0 && amount > balance.Outstanding)
                    throw new InvalidOperationException($"An increase of {amount:0.00} would overpay the invoice (outstanding {balance.Outstanding:0.00}).");
                if (amount < 0 && (remaining + amount < 0 || balance.NetReceived + amount < 0))
                    throw new InvalidOperationException($"A decrease of {-amount:0.00} exceeds the {Math.Min(remaining, balance.NetReceived):0.00} left on this payment.");
                return Reversal(invoice, target, PaymentLedgerTypes.Adjustment, amount, PaymentLedger.StatusPaid, key, fingerprint,
                    cleanReason, target.PaymentReference, adminId, now, PaymentReceipt.TypeAdjustment, "PAYMENT_ADJUSTED", "PAYMENT_ADJUSTED", "PaymentAdjusted");
            }, ct), ct);
    }

    public async Task<SessionPayment> RecordPaymentFailureAsync(Guid invoiceId, decimal amount, string key, string reason, Guid staffId, CancellationToken ct)
    {
        if (staffId == Guid.Empty || amount <= 0 || decimal.Round(amount, 2) != amount ||
            string.IsNullOrWhiteSpace(key) || key.Length > 128 || string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("Staff identity, positive amount, idempotency key, and failure reason are required.");
        var trimmedReason = reason.Trim();
        var fingerprint = PaymentLedger.Fingerprint("FAILURE", invoiceId, amount, PaymentLedgerTypes.Cash, null, trimmedReason, false);
        var outcome = await ExecuteOnceAsync(key, fingerprint,
            p => p.InvoiceId == invoiceId && p.PaymentStatus == PaymentLedger.StatusFailed,
            () => WriteAsync(invoiceId, staffId, (invoice, _, now) =>
            {
                if (invoice.InvoiceStatus is not ("ISSUED" or "PARTIALLY_PAID") || invoice.Session == null || invoice.Session.SessionStatus == "CANCELLED")
                    throw new InvalidOperationException("Payment failure cannot be recorded for an invoice in its current state.");
                return Task.FromResult(new LedgerEntry(new SessionPayment
                {
                    Id = Guid.NewGuid(),
                    InvoiceId = invoice.Id,
                    SessionId = invoice.SessionId,
                    PaymentType = PaymentLedgerTypes.InitialPayment,
                    Amount = amount,
                    Currency = invoice.Currency,
                    PaymentMethod = PaymentLedgerTypes.Cash,
                    PaymentReference = trimmedReason.Length > 100 ? trimmedReason[..100] : trimmedReason,
                    PaymentStatus = PaymentLedger.StatusFailed,
                    IdempotencyKey = key,
                    RequestFingerprint = fingerprint,
                    Reason = trimmedReason,
                    RecordedByUserId = staffId,
                    PaidAt = now,
                    CreatedAt = now
                }, null, "PAYMENT_FAILED", "PAYMENT_FAILED", "PaymentFailed"));
            }, ct), ct);
        return outcome.Payment;
    }

    /// <summary>A03 whole-invoice cash refund: hands back everything received for a cash-only invoice.</summary>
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
        var cleanReason = PaymentLedger.Clean(reason, 500);
        var boundedRef = PaymentLedger.Clean(string.IsNullOrWhiteSpace(reference) ? cleanReason : reference, 100);
        var fingerprint = PaymentLedger.Fingerprint("INVOICE_CASH_REFUND", invoiceId, amount, PaymentLedgerTypes.Cash, boundedRef, cleanReason, false);
        var outcome = await ExecuteOnceAsync(key, fingerprint,
            p => p.InvoiceId == invoiceId && p.Amount == -amount && p.PaymentType == PaymentLedgerTypes.Refund && p.PaymentMethod == PaymentLedgerTypes.Cash && p.PaymentStatus == PaymentLedger.StatusRefunded,
            () => WriteAsync(invoiceId, adminId, (invoice, balance, now) =>
            {
                if (invoice.InvoiceStatus is not ("PAID" or "PARTIALLY_PAID") || invoice.Session == null)
                    throw new InvalidOperationException("Only a paid or partially paid invoice can be refunded.");
                if (invoice.Payments.Where(PaymentLedger.MovesMoney).Any(x => x.PaymentMethod != PaymentLedgerTypes.Cash) || amount != balance.NetReceived)
                    throw new InvalidOperationException("Confirm the full recorded cash balance; non-cash and partial refunds are not supported.");
                return Task.FromResult(new LedgerEntry(new SessionPayment
                {
                    Id = Guid.NewGuid(),
                    InvoiceId = invoice.Id,
                    SessionId = invoice.SessionId,
                    PaymentType = PaymentLedgerTypes.Refund,
                    Amount = -amount,
                    Currency = invoice.Currency,
                    PaymentMethod = PaymentLedgerTypes.Cash,
                    PaymentReference = boundedRef,
                    PaymentStatus = PaymentLedger.StatusRefunded,
                    IdempotencyKey = key,
                    RequestFingerprint = fingerprint,
                    Reason = cleanReason,
                    RecordedByUserId = adminId,
                    PaidAt = now,
                    CreatedAt = now
                }, PaymentReceipt.TypeRefund, "CASH_REFUND_CONFIRMED", "REFUND_CONFIRMED", "RefundConfirmed"));
            }, ct), ct);
        return outcome.Payment;
    }

    public async Task<SessionInvoice> VoidInvoiceAsync(Guid invoiceId, string reason, Guid adminId, CancellationToken ct)
    {
        if (adminId == Guid.Empty || string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("An administrator and void reason are required.");

        await using var tx = db.Database.IsNpgsql() && db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct)
            : null;
        await LockInvoiceRowAsync(invoiceId, ct);

        var invoice = await db.SessionInvoices
            .Include(x => x.Payments)
            .Include(x => x.Session)
            .FirstOrDefaultAsync(x => x.Id == invoiceId, ct) ?? throw new KeyNotFoundException("Invoice not found.");

        if (invoice.InvoiceStatus == "CANCELLED")
            throw new InvalidOperationException("Invoice is already voided/cancelled.");
        if (invoice.InvoiceStatus != "ISSUED")
            throw new InvalidOperationException("Only unpaid ISSUED invoices can be voided. Confirm a refund for paid invoices instead.");

        if (PaymentLedger.Balance(invoice).NetReceived != 0)
            throw new InvalidOperationException("Cannot void an invoice with recorded net payments. Refund recorded cash first.");

        var now = NextTimestamp(invoice);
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
            TargetGroup = "AdminDashboard",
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
            throw new InvalidOperationException("Invoice changed concurrently; refresh and retry.", ex);
        }
        return invoice;
    }

    // ---------------------------------------------------------------- shared write path

    private sealed record LedgerEntry(SessionPayment Row, string? ReceiptType, string AuditAction, string EventType, string HubMethod);

    private LedgerEntry Reversal(SessionInvoice invoice, SessionPayment target, string type, decimal signedAmount, string status, string key,
        string fingerprint, string reason, string? reference, Guid adminId, DateTime now, string receiptType, string auditAction, string eventType, string hubMethod) =>
        new(new SessionPayment
        {
            Id = Guid.NewGuid(),
            InvoiceId = invoice.Id,
            SessionId = invoice.SessionId,
            PaymentType = type,
            Amount = signedAmount,
            Currency = target.Currency,
            PaymentMethod = target.PaymentMethod,
            PaymentReference = reference,
            PaymentStatus = status,
            IdempotencyKey = key,
            RequestFingerprint = fingerprint,
            RelatedPaymentId = target.Id,
            Reason = reason,
            RecordedByUserId = adminId,
            PaidAt = now,
            CreatedAt = now
        }, receiptType, auditAction, eventType, hubMethod);

    /// <summary>
    /// Runs <paramref name="write"/> once per idempotency key. A retry with the same payload returns the stored result.
    /// A request that loses a race to an identical request (unique key violation, or the invoice already settled by it)
    /// returns the winner's result instead of an error.
    /// </summary>
    private async Task<PaymentOutcome> ExecuteOnceAsync(string key, string fingerprint, Func<SessionPayment, bool> legacyMatch,
        Func<Task<SessionPayment>> write, CancellationToken ct)
    {
        if (await FindByKeyAsync(key, fingerprint, legacyMatch, ct) is { } replay)
            return await OutcomeAsync(replay, replayed: true, ct);
        try
        {
            return await OutcomeAsync(await write(), replayed: false, ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException or PostgresException && ex is not IdempotencyKeyReusedException)
        {
            db.ChangeTracker.Clear(); // this request's changes were rolled back with its transaction
            var winner = await FindByKeyAsync(key, fingerprint, legacyMatch, ct);
            if (winner != null) return await OutcomeAsync(winner, replayed: true, ct);
            if (Translate(ex) is { } translated && !ReferenceEquals(translated, ex)) throw translated;
            throw;
        }
    }

    private async Task<SessionPayment?> FindByKeyAsync(string key, string fingerprint, Func<SessionPayment, bool> legacyMatch, CancellationToken ct)
    {
        var existing = await db.SessionPayments.AsNoTracking().FirstOrDefaultAsync(x => x.IdempotencyKey == key, ct);
        if (existing == null) return null;
        var same = existing.RequestFingerprint != null ? existing.RequestFingerprint == fingerprint : legacyMatch(existing);
        return same ? existing : throw new IdempotencyKeyReusedException(KeyReusedMessage);
    }

    private async Task<PaymentOutcome> OutcomeAsync(SessionPayment payment, bool replayed, CancellationToken ct)
    {
        var invoice = await db.SessionInvoices.AsNoTracking().Include(x => x.Payments).Include(x => x.Session)
            .FirstAsync(x => x.Id == payment.InvoiceId, ct);
        var receipt = await GetReceiptForPaymentAsync(payment.Id, ct);
        var stored = invoice.Payments.FirstOrDefault(p => p.Id == payment.Id) ?? payment;
        return new PaymentOutcome(stored, receipt, invoice, PaymentLedger.Balance(invoice), replayed);
    }

    /// <summary>Write path for operations on one payment: the row is validated against what is left on that payment.</summary>
    private async Task<SessionPayment> WriteOnPaymentAsync(Guid paymentId, Guid actorId,
        Func<SessionInvoice, InvoiceBalance, SessionPayment, decimal, DateTime, LedgerEntry> build, CancellationToken ct)
    {
        var invoiceId = await db.SessionPayments.AsNoTracking().Where(p => p.Id == paymentId).Select(p => (Guid?)p.InvoiceId).FirstOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException("Payment not found.");
        return await WriteAsync(invoiceId, actorId, (invoice, balance, now) =>
        {
            var target = invoice.Payments.First(p => p.Id == paymentId);
            if (!PaymentLedger.IsSettlement(target))
                throw new InvalidOperationException("Only a received payment can be refunded, voided or corrected.");
            var remaining = PaymentLedger.RemainingOnPayment(target, invoice.Payments);
            if (remaining <= 0)
                throw new InvalidOperationException("Nothing is left on this payment.");
            return Task.FromResult(build(invoice, balance, target, remaining, now));
        }, ct);
    }

    /// <summary>
    /// Locks the invoice, lets <paramref name="build"/> validate against the current ledger and produce one row, then
    /// writes the row, its receipt, the invoice and session status, an audit entry and a dashboard notification in one
    /// transaction. Any failure rolls all of it back.
    /// </summary>
    private async Task<SessionPayment> WriteAsync(Guid invoiceId, Guid actorId,
        Func<SessionInvoice, InvoiceBalance, DateTime, Task<LedgerEntry>> build, CancellationToken ct)
    {
        // Join a caller's transaction (EF or ambient) instead of opening a second one; the caller commits it.
        await using var tx = db.Database.IsNpgsql()
            && db.Database.CurrentTransaction == null
            && System.Transactions.TransactionsDatabaseFacadeExtensions.GetEnlistedTransaction(db.Database) == null
            && System.Transactions.Transaction.Current == null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct)
            : null;
        await LockInvoiceRowAsync(invoiceId, ct);
        var invoice = await db.SessionInvoices.Include(x => x.Payments).Include(x => x.Session)
            .FirstOrDefaultAsync(x => x.Id == invoiceId, ct) ?? throw new KeyNotFoundException("Invoice not found.");

        var now = NextTimestamp(invoice);
        var entry = await build(invoice, PaymentLedger.Balance(invoice), now);
        var row = entry.Row;
        db.SessionPayments.Add(row);

        var rows = invoice.Payments.Where(p => p.Id != row.Id).Append(row).ToList();
        var balance = PaymentLedger.Balance(invoice, rows);
        var previousStatus = invoice.InvoiceStatus;
        if (row.PaymentStatus != PaymentLedger.StatusFailed)
        {
            invoice.InvoiceStatus = PaymentLedger.InvoiceStatusFor(invoice, balance);
            invoice.UpdatedAtUtc = now;
            if (invoice.Session != null)
            {
                var others = await db.SessionInvoices.Where(x => x.SessionId == invoice.SessionId && x.Id != invoice.Id)
                    .Select(x => x.InvoiceStatus).ToListAsync(ct);
                invoice.Session.PaymentStatus = PaymentLedger.SessionStatusFor(others.Append(invoice.InvoiceStatus));
                invoice.Session.UpdatedAt = now;
            }
        }

        PaymentReceipt? receipt = null;
        if (entry.ReceiptType != null)
        {
            receipt = new PaymentReceipt
            {
                Id = Guid.NewGuid(),
                ReceiptNumber = await NextReceiptNumberAsync(now, ct),
                PaymentId = row.Id,
                InvoiceId = invoice.Id,
                ReceiptType = entry.ReceiptType,
                Amount = row.Amount,
                Currency = row.Currency,
                PaymentMethod = row.PaymentMethod,
                PaymentReference = row.PaymentReference,
                PaidAtUtc = row.PaidAt,
                IssuedByUserId = actorId,
                InvoiceTotal = invoice.TotalAmount,
                AmountSettledAfter = balance.Settled,
                AmountRefundedAfter = balance.Refunded,
                OutstandingAfter = balance.Outstanding,
                IssuedAtUtc = now
            };
            db.PaymentReceipts.Add(receipt);
        }

        db.AuditLogs.Add(new AuditLog
        {
            UserId = actorId,
            Action = entry.AuditAction,
            TargetType = "SessionInvoice",
            TargetId = invoice.Id,
            Details = JsonSerializer.Serialize(new
            {
                paymentId = row.Id,
                paymentType = row.PaymentType,
                amount = row.Amount,
                currency = row.Currency,
                method = row.PaymentMethod,
                reference = row.PaymentReference,
                relatedPaymentId = row.RelatedPaymentId,
                reason = row.Reason,
                idempotencyKey = row.IdempotencyKey,
                receiptNumber = receipt?.ReceiptNumber,
                previousStatus,
                invoiceStatus = invoice.InvoiceStatus,
                outstanding = balance.Outstanding
            }),
            OccurredAt = now
        });
        db.NotificationOutbox.Add(new NotificationOutbox
        {
            EventType = entry.EventType,
            TargetGroup = "AdminDashboard",
            MethodName = entry.HubMethod,
            PayloadJson = JsonSerializer.Serialize(new
            {
                invoiceId = invoice.Id, sessionId = invoice.SessionId, paymentId = row.Id, amount = row.Amount,
                method = row.PaymentMethod, invoiceStatus = invoice.InvoiceStatus, outstanding = balance.Outstanding,
                receiptNumber = receipt?.ReceiptNumber, timestamp = now
            }),
            CreatedAtUtc = now,
            NextAttemptAtUtc = now
        });

        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return row;
    }

    /// <summary>
    /// Serializes writers of one invoice. Locks in the order the session lifecycle uses (session row, then invoice)
    /// and with FOR NO KEY UPDATE, which still excludes concurrent payments but not the foreign-key share locks that
    /// session completion takes when it writes the final invoice lines, so the two cannot deadlock.
    /// </summary>
    private async Task LockInvoiceRowAsync(Guid invoiceId, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM gaming_sessions WHERE id = (SELECT session_id FROM session_invoices WHERE id = {invoiceId}) FOR NO KEY UPDATE", ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM session_invoices WHERE id = {invoiceId} FOR NO KEY UPDATE", ct);
    }

    private async Task<string> NextReceiptNumberAsync(DateTime nowUtc, CancellationToken ct)
    {
        var sequence = db.Database.IsNpgsql()
            ? await db.Database.SqlQueryRaw<long>("SELECT nextval('payment_receipt_number_seq') AS \"Value\"").SingleAsync(ct)
            : Interlocked.Increment(ref _inMemoryReceiptSequence);
        var cafeDate = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, CafeClock.TimeZone);
        return $"RCPT-{cafeDate:yyyyMMdd}-{sequence:D6}";
    }

    private static DateTime NextTimestamp(SessionInvoice invoice)
    {
        var now = DateTime.UtcNow;
        return now <= invoice.UpdatedAtUtc ? invoice.UpdatedAtUtc.AddTicks(10) : now;
    }

    /// <summary>Known conflicts become 409s; any other database failure propagates unchanged (nothing was saved).</summary>
    private static Exception Translate(Exception ex)
    {
        if (ex is DbUpdateConcurrencyException)
            return new InvalidOperationException("Invoice or session changed concurrently; refresh and retry with the same key.", ex);
        var pg = ex as PostgresException ?? (ex as DbUpdateException)?.InnerException as PostgresException;
        if (pg?.MessageText.StartsWith("GCM02", StringComparison.Ordinal) == true)
            return new InvalidOperationException(pg.MessageText, ex);
        if (pg?.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.LockNotAvailable)
            return new InvalidOperationException("Invoice or payment changed concurrently; refresh and retry with the same key.", ex);
        return ex;
    }

    private static void RequireActor(Guid actorId)
    {
        if (actorId == Guid.Empty) throw new ArgumentException("A staff or administrator identity is required.");
    }

    private static void RequireAmount(decimal amount)
    {
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            throw new ArgumentException("Amount must be positive with at most two decimals.");
    }

    private static void RequireKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
            throw new ArgumentException("An idempotency key of at most 128 characters is required.");
    }

    private static DateTime EnsureUtc(DateTime dt) =>
        dt.Kind == DateTimeKind.Utc ? dt : dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt.ToUniversalTime();
}
