using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GamingCafe.Api.Services;

/// <summary>
/// Day-end reconciliation (M02). For one local business day it checks that
/// payments − refunds − voids ± corrections = receipts total = cash + UPI + card,
/// that every money-moving payment has its receipt, and that the counted drawer cash equals
/// opening cash + net cash payments + additions − withdrawals across the day's cash drawer shifts.
/// Invoice totals for invoices issued that day are reported as settled + outstanding.
/// A recorded reconciliation is immutable; there is at most one per business day.
/// </summary>
public sealed class PaymentReconciliationService(GamingCafeDbContext db)
{
    public async Task<PaymentReconciliation> PreviewAsync(DateOnly businessDate, CancellationToken ct = default) =>
        (await ComputeAsync(businessDate, ct)).Result;

    public Task<PaymentReconciliation?> GetRecordedAsync(DateOnly businessDate, CancellationToken ct = default) =>
        db.PaymentReconciliations.AsNoTracking().Include(r => r.ReconciledByUser).FirstOrDefaultAsync(r => r.BusinessDate == businessDate, ct);

    /// <summary>Records the day's reconciliation. Every cash drawer shift opened that day must be closed first.</summary>
    public async Task<PaymentReconciliation> RecordAsync(DateOnly businessDate, string? notes, Guid actorId, CancellationToken ct = default)
    {
        if (actorId == Guid.Empty) throw new ArgumentException("An administrator identity is required.");
        var now = DateTime.UtcNow;
        if (businessDate > CafeClock.Today(now))
            throw new ArgumentException("A future business day cannot be reconciled.");
        if (await db.PaymentReconciliations.AnyAsync(r => r.BusinessDate == businessDate, ct))
            throw new InvalidOperationException($"The reconciliation for {businessDate:yyyy-MM-dd} is already recorded.");

        var (result, openShifts) = await ComputeAsync(businessDate, ct);
        if (openShifts > 0)
            throw new InvalidOperationException("Close every cash drawer shift opened on this day and count its cash before reconciling.");

        result.Notes = PaymentLedger.Clean(notes, 1000);
        result.ReconciledByUserId = actorId;
        result.ReconciledAtUtc = now;
        db.PaymentReconciliations.Add(result);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = actorId,
            Action = "DAY_END_RECONCILED",
            TargetType = "PaymentReconciliation",
            TargetId = result.Id,
            Details = JsonSerializer.Serialize(new
            {
                businessDate = result.BusinessDate.ToString("yyyy-MM-dd"), result.Status, result.NetCollected, result.ReceiptsTotal,
                result.CashNet, result.UpiNet, result.CardNet, result.ExpectedClosingCash, result.CountedCash, result.CashDifference,
                result.PaymentsWithoutReceipt
            }),
            OccurredAt = now
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new InvalidOperationException($"The reconciliation for {businessDate:yyyy-MM-dd} is already recorded.", ex);
        }
        return result;
    }

    private async Task<(PaymentReconciliation Result, int OpenShifts)> ComputeAsync(DateOnly businessDate, CancellationToken ct)
    {
        var (start, end) = CafeClock.DayWindowUtc(businessDate);

        var invoices = await db.SessionInvoices.AsNoTracking().Include(i => i.Payments)
            .Where(i => i.CreatedAtUtc >= start && i.CreatedAtUtc < end && i.InvoiceStatus != "CANCELLED")
            .ToListAsync(ct);
        var balances = invoices.Select(PaymentLedger.Balance).ToList();

        var rows = (await db.SessionPayments.AsNoTracking().Include(p => p.Receipt)
                .Where(p => p.PaidAt >= start && p.PaidAt < end && (p.PaymentStatus == "PAID" || p.PaymentStatus == "REFUNDED"))
                .ToListAsync(ct))
            .Where(PaymentLedger.MovesMoney).ToList();

        decimal Sum(Func<SessionPayment, bool> filter) => R(rows.Where(filter).Sum(p => p.Amount));
        var payments = Sum(p => p.RelatedPaymentId == null && p.PaymentType != PaymentLedgerTypes.Refund);
        var refunds = -Sum(p => p.PaymentType == PaymentLedgerTypes.Refund);
        var voids = -Sum(p => p.PaymentType == PaymentLedgerTypes.Void);
        var adjustments = Sum(p => p.PaymentType == PaymentLedgerTypes.Adjustment && p.RelatedPaymentId != null);
        var net = Sum(_ => true);
        var cash = Sum(p => p.PaymentMethod == PaymentLedgerTypes.Cash);
        var upi = Sum(p => p.PaymentMethod == PaymentLedgerTypes.Upi);
        var card = Sum(p => p.PaymentMethod == PaymentLedgerTypes.Card);

        var shifts = await db.CashDrawerShifts.AsNoTracking().Include(s => s.Movements)
            .Where(s => s.OpenedAtUtc >= start && s.OpenedAtUtc < end).ToListAsync(ct);
        var opening = R(shifts.Sum(s => s.OpeningBalance));
        var additions = R(shifts.SelectMany(s => s.Movements).Where(m => m.MovementType is "ADDITION" or "PAYMENT").Sum(m => m.Amount));
        var withdrawals = R(shifts.SelectMany(s => s.Movements).Where(m => m.MovementType == "WITHDRAWAL").Sum(m => m.Amount));
        var expectedCash = R(opening + cash + additions - withdrawals);
        var counted = R(shifts.Where(s => s.ActualClosingCash.HasValue).Sum(s => s.ActualClosingCash!.Value));

        var result = new PaymentReconciliation
        {
            Id = Guid.NewGuid(),
            BusinessDate = businessDate,
            TimeZone = CafeClock.TimeZoneId,
            WindowStartUtc = start,
            WindowEndUtc = end,
            InvoiceCount = invoices.Count,
            InvoiceTotal = R(balances.Sum(b => b.AmountDue)),
            InvoiceSettledTotal = R(balances.Sum(b => b.Settled)),
            InvoiceOutstandingTotal = R(balances.Sum(b => b.Outstanding)),
            PaymentCount = rows.Count,
            PaymentsTotal = payments,
            RefundsTotal = refunds,
            VoidsTotal = voids,
            AdjustmentsTotal = adjustments,
            NetCollected = net,
            ReceiptCount = rows.Count(p => p.Receipt != null),
            ReceiptsTotal = R(rows.Where(p => p.Receipt != null).Sum(p => p.Receipt!.Amount)),
            PaymentsWithoutReceipt = rows.Count(p => p.Receipt == null),
            CashNet = cash,
            UpiNet = upi,
            CardNet = card,
            OtherNet = R(net - cash - upi - card),
            ShiftCount = shifts.Count,
            OpeningCash = opening,
            CashAdditions = additions,
            CashWithdrawals = withdrawals,
            ExpectedClosingCash = expectedCash,
            CountedCash = counted,
            CashDifference = R(counted - expectedCash)
        };
        result.Status = result.CashDifference == 0 && result.ReceiptsTotal == result.NetCollected && result.PaymentsWithoutReceipt == 0
            && result.CashNet + result.UpiNet + result.CardNet + result.OtherNet == result.NetCollected
                ? PaymentReconciliation.StatusBalanced
                : PaymentReconciliation.StatusDiscrepancy;
        return (result, shifts.Count(s => s.Status == "OPEN"));
    }

    private static decimal R(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
