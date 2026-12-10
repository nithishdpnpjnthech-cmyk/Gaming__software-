using System.Globalization;
using System.Text;
using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

public sealed record ReceiptLineDto(string Label, int Quantity, decimal UnitPrice, decimal LineTotal);

public sealed record ReceiptPaymentDto(DateTime PaidAtUtc, string Method, string Status, decimal Amount);

public sealed record ReceiptDto(
    string ReceiptNumber,
    string SourceType,
    Guid ReferenceId,
    string BusinessName,
    string BranchName,
    string BranchCode,
    string TimeZone,
    string CustomerName,
    string? StationCode,
    DateTime IssuedAtUtc,
    string Status,
    string Currency,
    decimal Subtotal,
    decimal DiscountAmount,
    decimal TaxAmount,
    decimal? TaxPercentage,
    decimal TotalAmount,
    decimal PaidAmount,
    decimal BalanceDue,
    List<ReceiptLineDto> Lines,
    List<ReceiptPaymentDto> Payments);

public sealed class ReceiptService(GamingCafeDbContext db)
{
    private async Task<string> GetBusinessNameAsync(CancellationToken ct)
    {
        var raw = await db.SystemSettings.AsNoTracking()
            .Where(s => s.SettingKey == "cafe_name")
            .Select(s => s.SettingValue)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(raw)) return "Gaming Cafe Management System";
        try { return JsonSerializer.Deserialize<string>(raw) ?? raw.Trim('"'); }
        catch { return raw.Trim('"'); }
    }

    public async Task<ReceiptDto?> BuildSessionInvoiceReceiptAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var invoice = await db.SessionInvoices.AsNoTracking()
            .Include(i => i.Payments)
            .Include(i => i.Session)!.ThenInclude(s => s!.Device)
            .FirstOrDefaultAsync(i => i.Id == invoiceId, ct);
        if (invoice == null) return null;

        var branchId = invoice.Session?.BranchId ?? BranchDefaults.DefaultBranchId;
        var branch = await db.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == branchId, ct);
        var business = await GetBusinessNameAsync(ct);

        var session = invoice.Session;
        var lines = new List<ReceiptLineDto>();
        if (session != null)
        {
            string desc = session.PricingType == "PACKAGE" && !string.IsNullOrWhiteSpace(session.PackageNameSnapshot)
                ? $"Package: {session.PackageNameSnapshot} ({session.AllocatedDurationMinutes} min)"
                : $"Gaming session ({session.AllocatedDurationMinutes} min · {session.AppliedRateName})";
            lines.Add(new ReceiptLineDto(desc, 1, invoice.Subtotal, invoice.Subtotal));
        }

        var payments = invoice.Payments
            .OrderBy(p => p.PaidAt)
            .Select(p => new ReceiptPaymentDto(p.PaidAt, p.PaymentMethod, p.PaymentStatus, p.Amount))
            .ToList();

        var confirmed = invoice.Payments
            .Where(p => p.PaymentStatus is "PAID" or "REFUNDED")
            .Sum(p => p.Amount);
        // A cancelled or refunded invoice is closed; the original total is
        // retained for the audit trail but is no longer an amount to collect.
        var balance = invoice.InvoiceStatus is "CANCELLED" or "REFUNDED"
            ? 0m : Math.Max(0m, decimal.Round(invoice.TotalAmount - confirmed, 2));

        return new ReceiptDto(
            invoice.InvoiceNumber,
            "SESSION_INVOICE",
            invoice.Id,
            business,
            branch?.Name ?? "Default",
            branch?.Code ?? "DEFAULT",
            branch?.TimeZone ?? "Asia/Kolkata",
            session?.CustomerName ?? "Walk-in Player",
            session?.Device?.DeviceCode,
            invoice.CreatedAtUtc,
            invoice.InvoiceStatus,
            invoice.Currency,
            invoice.Subtotal,
            invoice.DiscountAmount,
            invoice.TaxAmount,
            invoice.TaxPercentageSnapshot,
            invoice.TotalAmount,
            decimal.Round(confirmed, 2),
            balance,
            lines,
            payments);
    }

    public async Task<ReceiptDto?> BuildPosOrderReceiptAsync(Guid orderId, CancellationToken ct = default)
    {
        var order = await db.PosOrders.AsNoTracking()
            .Include(o => o.Items)
            .Include(o => o.Customer)
            .FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order == null) return null;

        var branch = await db.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == order.BranchId, ct);
        var business = await GetBusinessNameAsync(ct);

        var lines = order.Items
            .Select(i => new ReceiptLineDto(i.ProductNameSnapshot, i.Quantity, i.UnitPriceSnapshot, i.LineTotal))
            .ToList();

        var paid = order.PaymentStatus == "PAID" ? order.TotalAmount : 0m;
        return new ReceiptDto(
            order.OrderNumber,
            "POS_ORDER",
            order.Id,
            business,
            branch?.Name ?? "Default",
            branch?.Code ?? "DEFAULT",
            branch?.TimeZone ?? "Asia/Kolkata",
            order.Customer?.Name ?? "Walk-in Player",
            null,
            order.CreatedAtUtc,
            order.PaymentStatus,
            "INR",
            order.TotalAmount,
            0m,
            0m,
            null,
            order.TotalAmount,
            paid,
            0m,
            lines,
            [new ReceiptPaymentDto(order.CreatedAtUtc, order.PaymentMethod, order.PaymentStatus, paid)]);
    }

    /// <summary>Generates a deterministic valid PDF 1.4 document with Helvetica typography.</summary>
    public static byte[] BuildPdf(ReceiptDto receipt)
    {
        var money = (decimal val) => $"{receipt.Currency} {val.ToString("F2", CultureInfo.InvariantCulture)}";
        var lines = new List<string>
        {
            receipt.BusinessName,
            $"Branch: {receipt.BranchName} ({receipt.BranchCode})",
            $"Receipt: {receipt.ReceiptNumber}   [{receipt.Status}]",
            $"Issued UTC: {receipt.IssuedAtUtc:yyyy-MM-dd HH:mm:ss}",
            $"Customer: {receipt.CustomerName}"
        };
        if (!string.IsNullOrWhiteSpace(receipt.StationCode))
            lines.Add($"Station: {receipt.StationCode}");

        lines.Add("------------------------------------------------------------------------");
        foreach (var item in receipt.Lines)
        {
            var qtyLabel = item.Quantity > 1 ? $" x{item.Quantity}" : "";
            lines.Add($"{item.Label}{qtyLabel}   {money(item.LineTotal)}");
        }
        lines.Add("------------------------------------------------------------------------");
        lines.Add($"Subtotal: {money(receipt.Subtotal)}");
        lines.Add($"Discount: -{money(receipt.DiscountAmount)}");
        lines.Add(receipt.TaxPercentage.HasValue
            ? $"Tax ({receipt.TaxPercentage.Value.ToString("F2", CultureInfo.InvariantCulture)}% incl.): {money(receipt.TaxAmount)}"
            : $"Tax: {money(receipt.TaxAmount)}");
        lines.Add($"TOTAL: {money(receipt.TotalAmount)}");
        lines.Add($"Paid: {money(receipt.PaidAmount)}   Balance Due: {money(receipt.BalanceDue)}");

        if (receipt.Payments.Count > 0)
        {
            lines.Add("");
            lines.Add("Payments:");
            foreach (var p in receipt.Payments)
                lines.Add($"  {p.PaidAtUtc:yyyy-MM-dd HH:mm}  {p.Method}  {p.Status}  {money(p.Amount)}");
        }

        static string EscapePdfText(string input)
        {
            var sb = new StringBuilder(input.Length);
            foreach (var ch in input)
            {
                if (ch is < ' ' or > '~') continue;
                if (ch is '(' or ')' or '\\') sb.Append('\\');
                sb.Append(ch);
            }
            return sb.ToString();
        }

        var pages = lines
            .Select((line, index) => (line, index))
            .GroupBy(x => x.index / 40)
            .Select(g => g.Select(x => x.line).ToList())
            .ToList();
        if (pages.Count == 0) pages.Add(["Receipt"]);

        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [{string.Join(' ', pages.Select((_, i) => $"{4 + i * 2} 0 R"))}] /Count {pages.Count} >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"
        };

        for (int i = 0; i < pages.Count; i++)
        {
            var contentSb = new StringBuilder();
            contentSb.Append("BT /F1 11 Tf 40 755 Td 16 TL ");
            foreach (var line in pages[i])
            {
                var truncated = line.Length > 88 ? line[..88] : line;
                contentSb.Append('(').Append(EscapePdfText(truncated)).Append(") Tj T* ");
            }
            contentSb.Append("ET\n");
            var stream = contentSb.ToString();

            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + i * 2} 0 R >>");
            objects.Add($"<< /Length {Encoding.ASCII.GetByteCount(stream)} >>\nstream\n{stream}endstream");
        }

        var pdf = new StringBuilder();
        pdf.Append("%PDF-1.4\n");
        var offsets = new List<int>(objects.Count);
        for (int i = 0; i < objects.Count; i++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(pdf.ToString()));
            pdf.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }

        int xrefOffset = Encoding.ASCII.GetByteCount(pdf.ToString());
        pdf.Append("xref\n0 ").Append(objects.Count + 1).Append('\n');
        pdf.Append("0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            pdf.Append(offset.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        }
        pdf.Append("trailer\n<< /Size ").Append(objects.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n")
            .Append(xrefOffset).Append("\n%%EOF\n");

        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
