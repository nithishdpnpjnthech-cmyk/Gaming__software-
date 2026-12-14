using System.Text.Json;
using FluentAssertions;
using GamingCafe.Api.Controllers;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GamingCafe.Api.Tests;

/// <summary>
/// A03.02: the Billing screen, the customer page and the printed receipt all show an invoice's total, what was
/// paid and what is still owed. They must say the same thing for every state an invoice can be in, and a closed
/// invoice (voided or refunded) must never show money still owed.
/// </summary>
public class InvoiceReconciliationTests
{
    private static readonly Guid Staff = Guid.NewGuid();

    private sealed record Figures(string Status, decimal Total, decimal Paid, decimal Remaining);

    private static GamingCafeDbContext CreateDb() => new(
        new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static async Task<(SessionInvoice Invoice, BillingService Billing)> NewInvoiceAsync(GamingCafeDbContext db, decimal total)
    {
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-REC-" + Guid.NewGuid().ToString("N")[..6], DisplayName = "Reconcile", RegistrationStatus = "APPROVED" };
        var session = new GamingSession
        {
            Id = Guid.NewGuid(), DeviceId = device.Id, CustomerName = "Reconcile Player", PricingType = "HOURLY", AppliedRateName = "Standard",
            AllocatedDurationMinutes = 60, SessionStatus = "COMPLETED", PaymentStatus = "PENDING",
        };
        var invoice = new SessionInvoice
        {
            Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = "INV-REC-" + Guid.NewGuid().ToString("N")[..6], Subtotal = total,
            TotalAmount = total, InvoiceStatus = "ISSUED", Currency = "INR",
        };
        db.Devices.Add(device); db.GamingSessions.Add(session); db.SessionInvoices.Add(invoice);
        await db.SaveChangesAsync();
        return (invoice, new BillingService(db));
    }

    private static async Task<(Figures Detail, Figures Listed, Figures Receipt)> ReadAsync(GamingCafeDbContext db, BillingService billing, Guid invoiceId)
    {
        var controller = new BillingController(billing);
        static Figures FromApi(object value)
        {
            var row = JsonDocument.Parse(JsonSerializer.Serialize(value)).RootElement;
            return new Figures(row.GetProperty("InvoiceStatus").GetString()!, row.GetProperty("TotalAmount").GetDecimal(),
                row.GetProperty("PaidAmount").GetDecimal(), row.GetProperty("RemainingBalance").GetDecimal());
        }
        var detail = FromApi(((OkObjectResult)await controller.Detail(invoiceId, default)).Value!);
        var list = ((OkObjectResult)await controller.List(offset: 0, limit: 50, sessionId: (await db.SessionInvoices.AsNoTracking().SingleAsync(i => i.Id == invoiceId)).SessionId)).Value!;
        var listed = FromApi(((System.Collections.IEnumerable)list).Cast<object>().Single());
        var receipt = (await new ReceiptService(db).BuildSessionInvoiceReceiptAsync(invoiceId))!;
        return (detail, listed, new Figures(receipt.Status, receipt.TotalAmount, receipt.PaidAmount, receipt.BalanceDue));
    }

    private static void AllThreeAgree((Figures Detail, Figures Listed, Figures Receipt) all)
    {
        all.Listed.Should().Be(all.Detail, "the invoice list and the invoice screen read the same server figures");
        all.Receipt.Should().Be(all.Detail, "the receipt must show what the invoice screen shows");
    }

    [Fact]
    public async Task Unpaid_invoice_owes_its_whole_total()
    {
        using var db = CreateDb();
        var (invoice, billing) = await NewInvoiceAsync(db, 150m);
        var all = await ReadAsync(db, billing, invoice.Id);
        AllThreeAgree(all);
        all.Detail.Should().Be(new Figures("ISSUED", 150m, 0m, 150m));
    }

    [Fact]
    public async Task Partly_paid_invoice_owes_the_difference()
    {
        using var db = CreateDb();
        var (invoice, billing) = await NewInvoiceAsync(db, 150m);
        await billing.ConfirmCashAsync(invoice.Id, 60m, "rec-partial", Staff, default, allowPartial: true);
        var all = await ReadAsync(db, billing, invoice.Id);
        AllThreeAgree(all);
        all.Detail.Should().Be(new Figures("PARTIALLY_PAID", 150m, 60m, 90m));
    }

    [Fact]
    public async Task Paid_invoice_owes_nothing()
    {
        using var db = CreateDb();
        var (invoice, billing) = await NewInvoiceAsync(db, 150m);
        await billing.ConfirmCashAsync(invoice.Id, 60m, "rec-a", Staff, default, allowPartial: true);
        await billing.ConfirmCashAsync(invoice.Id, 90m, "rec-b", Staff, default, allowPartial: true);
        var all = await ReadAsync(db, billing, invoice.Id);
        AllThreeAgree(all);
        all.Detail.Should().Be(new Figures("PAID", 150m, 150m, 0m));
    }

    [Fact]
    public async Task Refunded_invoice_is_closed_and_owes_nothing()
    {
        using var db = CreateDb();
        var (invoice, billing) = await NewInvoiceAsync(db, 150m);
        await billing.ConfirmCashAsync(invoice.Id, 150m, "rec-full", Staff, default);
        await billing.ConfirmCashRefundAsync(invoice.Id, 150m, "rec-refund", Staff, default, "Customer left");
        var all = await ReadAsync(db, billing, invoice.Id);
        AllThreeAgree(all);
        // The 150 that came in and went out nets to 0 paid; the invoice is closed, so nothing is owed.
        all.Detail.Should().Be(new Figures("REFUNDED", 150m, 0m, 0m));
    }

    [Fact]
    public async Task Voided_invoice_is_closed_and_owes_nothing()
    {
        using var db = CreateDb();
        var (invoice, billing) = await NewInvoiceAsync(db, 150m);
        await billing.VoidInvoiceAsync(invoice.Id, "Entered by mistake", Staff, default);
        var all = await ReadAsync(db, billing, invoice.Id);
        AllThreeAgree(all);
        all.Detail.Should().Be(new Figures("CANCELLED", 150m, 0m, 0m));
    }

    // How tax relates to the total. Invoices can be INCLUSIVE (tax is inside the total) or EXCLUSIVE (tax is added on
    // top). The screens and the printed receipt used to say "included" for both.
    [Theory]
    [InlineData(null, "INCLUSIVE", 100.0, 118.0)]
    [InlineData("INCLUSIVE", "INCLUSIVE", 100.0, 118.0)]
    [InlineData("EXCLUSIVE", "EXCLUSIVE", 100.0, 118.0)]
    public async Task Tax_method_is_reported_the_same_way_by_the_invoice_screen_and_the_receipt(string? snapshot, string expected, double net, double total)
    {
        using var db = CreateDb();
        var (invoice, billing) = await NewInvoiceAsync(db, (decimal)total);
        invoice.Subtotal = (decimal)net; invoice.TaxPercentageSnapshot = 18m; invoice.TaxAmount = 18m; invoice.TaxMethodSnapshot = snapshot;
        await db.SaveChangesAsync();

        var api = JsonDocument.Parse(JsonSerializer.Serialize(((OkObjectResult)await new BillingController(billing).Detail(invoice.Id, default)).Value!)).RootElement;
        var receipt = (await new ReceiptService(db).BuildSessionInvoiceReceiptAsync(invoice.Id))!;
        var pdf = System.Text.Encoding.ASCII.GetString(ReceiptService.BuildPdf(receipt));

        api.GetProperty("TaxMethod").GetString().Should().Be(expected);
        receipt.TaxMethod.Should().Be(expected);
        pdf.Contains("18.00% added").Should().Be(expected == "EXCLUSIVE");
        pdf.Contains("18.00% incl.").Should().Be(expected == "INCLUSIVE");
    }

    // Older invoices recorded a discount as a negative ADJUSTMENT payment row. It is a discount, not money collected:
    // it lowers what is owed, and it must not lower "paid".
    [Fact]
    public async Task A_legacy_discount_row_lowers_what_is_owed_and_is_not_counted_as_paid()
    {
        using var db = CreateDb();
        var (invoice, billing) = await NewInvoiceAsync(db, 100m);
        db.SessionPayments.Add(new SessionPayment
        {
            Id = Guid.NewGuid(), InvoiceId = invoice.Id, SessionId = invoice.SessionId, PaymentType = "ADJUSTMENT", Amount = -20m, Currency = "INR",
            PaymentMethod = "CASH", PaymentStatus = "PAID", IdempotencyKey = "legacy-discount", PaidAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
        await billing.ConfirmCashAsync(invoice.Id, 80m, "rec-legacy", Staff, default);

        var all = await ReadAsync(db, billing, invoice.Id);

        AllThreeAgree(all);
        all.Detail.Should().Be(new Figures("PAID", 100m, 80m, 0m));
    }

    [Fact]
    public async Task The_outstanding_report_agrees_with_the_invoice_screens_for_every_state()
    {
        using var db = CreateDb();
        var states = new List<(Guid Id, decimal Owed)>();
        async Task<Guid> Make(Func<SessionInvoice, BillingService, Task> setup)
        {
            var (invoice, billing) = await NewInvoiceAsync(db, 150m);
            await setup(invoice, billing);
            return invoice.Id;
        }
        states.Add((await Make((_, _) => Task.CompletedTask), 150m));                                                    // unpaid
        states.Add((await Make((i, b) => b.ConfirmCashAsync(i.Id, 60m, "o-part", Staff, default, allowPartial: true)), 90m));   // partial
        states.Add((await Make((i, b) => b.ConfirmCashAsync(i.Id, 150m, "o-paid", Staff, default)), 0m));                      // paid
        states.Add((await Make(async (i, b) =>
        {
            await b.ConfirmCashAsync(i.Id, 150m, "o-ref", Staff, default);
            await b.ConfirmCashRefundAsync(i.Id, 150m, "o-ref-r", Staff, default, "returned");
        }), 0m));                                                                                                         // refunded
        states.Add((await Make((i, b) => b.VoidInvoiceAsync(i.Id, "mistake", Staff, default)), 0m));                            // voided

        var report = (OkObjectResult)await new ReportsController(db).GetSummary("week");
        var summary = JsonDocument.Parse(JsonSerializer.Serialize(report.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web))).RootElement;

        var owedOnScreens = 0m;
        foreach (var (id, owed) in states)
        {
            var screen = (await ReadAsync(db, new BillingService(db), id)).Detail.Remaining;
            screen.Should().Be(owed);
            owedOnScreens += screen;
        }
        summary.GetProperty("outstandingBalanceTotal").GetDecimal().Should().Be(owedOnScreens);
    }
}
