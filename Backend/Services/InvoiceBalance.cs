using GamingCafe.Api.Models;

namespace GamingCafe.Api.Services;

/// <summary>
/// What has been paid on an invoice and what is still owed. The invoice screens, the receipt and the outstanding
/// report all use this rule (the report through <see cref="Remaining(string, decimal, IEnumerable{(string Type, decimal Amount, string Status)})"/>),
/// and it is the same rule <see cref="BillingService"/> applies when it accepts a payment.
/// </summary>
internal static class InvoiceBalance
{
    /// <summary>
    /// Money actually collected, net of refunds (refunds are negative rows). A legacy discount (a negative paid
    /// ADJUSTMENT row from before discounts had their own field) is a discount, not money collected.
    /// </summary>
    public static decimal Paid(SessionInvoice invoice) => decimal.Round(BillingService.CollectedTotal(invoice), 2);

    /// <summary>What is still owed. A voided or refunded invoice is closed: its total stays on the record, but nothing is left to collect.</summary>
    public static decimal Remaining(SessionInvoice invoice) =>
        Remaining(invoice.InvoiceStatus, invoice.TotalAmount, invoice.Payments.Select(p => (p.PaymentType, p.Amount, p.PaymentStatus)));

    public static decimal Remaining(string invoiceStatus, decimal totalAmount, IEnumerable<(string Type, decimal Amount, string Status)> payments)
    {
        if (invoiceStatus is "CANCELLED" or "REFUNDED") return 0m;
        var rows = payments.ToList();
        static bool IsLegacyDiscount((string Type, decimal Amount, string Status) p) => p.Type == "ADJUSTMENT" && p.Amount < 0 && p.Status == "PAID";
        var legacyDiscounts = -rows.Where(IsLegacyDiscount).Sum(p => p.Amount);
        var collected = rows.Where(p => p.Status is "PAID" or "REFUNDED" && !IsLegacyDiscount(p)).Sum(p => p.Amount);
        return Math.Max(0m, decimal.Round(totalAmount - legacyDiscounts - collected, 2));
    }
}
