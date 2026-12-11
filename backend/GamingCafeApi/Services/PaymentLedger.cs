using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GamingCafe.Api.Models;

namespace GamingCafe.Api.Services;

/// <summary>The café's local clock. Pricing uses the same zone for peak and weekend rates.</summary>
public static class CafeClock
{
    public const string TimeZoneId = "Asia/Kolkata";
    public static readonly TimeZoneInfo TimeZone = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);

    /// <summary>UTC bounds [start, end) of one local business day.</summary>
    public static (DateTime StartUtc, DateTime EndUtc) DayWindowUtc(DateOnly businessDate)
    {
        var start = TimeZoneInfo.ConvertTimeToUtc(businessDate.ToDateTime(TimeOnly.MinValue), TimeZone);
        var end = TimeZoneInfo.ConvertTimeToUtc(businessDate.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeZone);
        return (start, end);
    }

    public static DateOnly Today(DateTime utcNow) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utcNow, TimeZone));
}

/// <summary>Balance of one invoice derived from its immutable ledger rows.</summary>
/// <param name="AmountDue">Invoice total less legacy discount rows.</param>
/// <param name="Settled">Money accepted against the invoice: payments, less voids, plus or minus corrections. Refunds are not subtracted.</param>
/// <param name="Refunded">Money handed back (positive number).</param>
/// <param name="Outstanding">What the customer still owes; never negative.</param>
/// <param name="NetReceived">Settled less refunded: the money the café keeps.</param>
public sealed record InvoiceBalance(decimal InvoiceTotal, decimal LegacyDiscount, decimal AmountDue, decimal Settled, decimal Refunded, decimal Outstanding, decimal NetReceived);

/// <summary>
/// M02 payment ledger rules. session_payments is append-only (a database trigger rejects updates and deletes),
/// so every state is derived from the rows:
/// payments (INITIAL_PAYMENT / EXTENSION_PAYMENT, and positive ADJUSTMENT rows written by the earlier cash flow) add to
/// what was settled; a VOID reverses one payment in full; an ADJUSTMENT that names a payment corrects it up or down;
/// a REFUND hands money back without reopening the balance. Negative ADJUSTMENT rows that name no payment are
/// discounts written by older code: they reduce what is owed and are not money.
/// </summary>
public static class PaymentLedger
{
    public const string StatusPaid = "PAID";
    public const string StatusRefunded = "REFUNDED";
    public const string StatusFailed = "FAILED";

    public static bool IsLegacyDiscount(SessionPayment p) =>
        p.PaymentType == PaymentLedgerTypes.Adjustment && p.RelatedPaymentId == null && p.Amount < 0 && p.PaymentStatus == StatusPaid;

    /// <summary>Rows that moved money (in or out) and so belong in collection, receipt and cash totals.</summary>
    public static bool MovesMoney(SessionPayment p) => p.PaymentStatus is StatusPaid or StatusRefunded && !IsLegacyDiscount(p);

    public static bool IsRefund(SessionPayment p) => p.PaymentType == PaymentLedgerTypes.Refund && p.PaymentStatus == StatusRefunded;

    /// <summary>A row a refund, void or correction can act on: money received for the invoice.</summary>
    public static bool IsSettlement(SessionPayment p) =>
        p.PaymentStatus == StatusPaid && p.Amount > 0 && p.RelatedPaymentId == null &&
        p.PaymentType is PaymentLedgerTypes.InitialPayment or PaymentLedgerTypes.ExtensionPayment or PaymentLedgerTypes.Adjustment;

    public static InvoiceBalance Balance(SessionInvoice invoice) => Balance(invoice, invoice.Payments);

    public static InvoiceBalance Balance(SessionInvoice invoice, IEnumerable<SessionPayment> rows)
    {
        var list = rows.ToList();
        var legacyDiscount = -list.Where(IsLegacyDiscount).Sum(p => p.Amount);
        var settled = list.Where(p => MovesMoney(p) && !IsRefund(p)).Sum(p => p.Amount);
        var refunded = -list.Where(IsRefund).Sum(p => p.Amount);
        var due = invoice.TotalAmount - legacyDiscount;
        var outstanding = invoice.InvoiceStatus == "CANCELLED" ? 0m : Math.Max(0m, due - settled);
        return new InvoiceBalance(
            R(invoice.TotalAmount), R(legacyDiscount), R(due), R(settled), R(refunded), R(outstanding), R(settled - refunded));
    }

    /// <summary>What is left of one payment after the refunds, voids and corrections that name it.</summary>
    public static decimal RemainingOnPayment(SessionPayment payment, IEnumerable<SessionPayment> invoiceRows) =>
        R(payment.Amount + invoiceRows.Where(p => p.RelatedPaymentId == payment.Id && MovesMoney(p)).Sum(p => p.Amount));

    /// <summary>Invoice status implied by the ledger. CANCELLED invoices keep their status.</summary>
    public static string InvoiceStatusFor(SessionInvoice invoice, InvoiceBalance balance)
    {
        if (invoice.InvoiceStatus == "CANCELLED") return invoice.InvoiceStatus;
        if (balance.Settled <= 0 && balance.Refunded == 0) return "ISSUED";
        if (balance.Refunded > 0 && balance.NetReceived <= 0) return "REFUNDED";
        if (balance.Settled >= balance.AmountDue) return "PAID";
        return "PARTIALLY_PAID";
    }

    /// <summary>
    /// Session payment status from the statuses of its invoices (cancelled invoices ignored). A refunded invoice
    /// counts as closed: it is neither owed nor paid.
    /// </summary>
    public static string SessionStatusFor(IEnumerable<string> invoiceStatuses)
    {
        var live = invoiceStatuses.Where(s => s != "CANCELLED").ToList();
        if (live.Count == 0) return "PENDING";
        if (live.All(s => s == "REFUNDED")) return "REFUNDED";
        if (live.Any(s => s == "PARTIALLY_PAID")) return "PARTIALLY_PAID";
        var paid = live.Any(s => s == "PAID");
        var owed = live.Any(s => s == "ISSUED");
        return paid && owed ? "PARTIALLY_PAID" : paid ? "PAID" : "PENDING";
    }

    /// <summary>
    /// Fingerprint of an operation's payload. A retry must send the same key and the same payload; the same key with
    /// any different field is rejected instead of being treated as a retry.
    /// </summary>
    public static string Fingerprint(string operation, Guid target, decimal amount, string? method, string? reference, string? reason, bool allowPartial)
    {
        var canonical = string.Join('\u001f',
            operation,
            target.ToString("D"),
            R(amount).ToString("0.00", CultureInfo.InvariantCulture),
            method ?? string.Empty,
            reference ?? string.Empty,
            reason ?? string.Empty,
            allowPartial ? "1" : "0");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    public static string? Clean(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length > max ? trimmed[..max] : trimmed;
    }

    private static decimal R(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
