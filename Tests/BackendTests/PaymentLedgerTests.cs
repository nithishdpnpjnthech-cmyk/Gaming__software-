using FluentAssertions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Tests;

/// <summary>M02 payment ledger rules: balance math, statuses, fingerprints, and the service's validation and replay rules.</summary>
public class PaymentLedgerTests
{
    private static SessionPayment Row(string type, decimal amount, string status = "PAID", Guid? related = null, string method = "CASH") =>
        new() { Id = Guid.NewGuid(), PaymentType = type, Amount = amount, PaymentStatus = status, RelatedPaymentId = related, PaymentMethod = method };

    [Fact]
    public void Balance_CountsPaymentsVoidsAndCorrections_RefundsDoNotReopenTheBalance_LegacyDiscountsReduceWhatIsDue()
    {
        var invoice = new SessionInvoice { TotalAmount = 100m, InvoiceStatus = "PAID" };
        var paid = Row("INITIAL_PAYMENT", 60m);
        var legacyCash = Row("ADJUSTMENT", 30m); // A03 cash rows were positive ADJUSTMENT rows: still money received
        var rows = new List<SessionPayment>
        {
            paid, legacyCash,
            Row("ADJUSTMENT", -10m),                        // legacy discount: reduces what is owed
            Row("REFUND", -15m, "REFUNDED", paid.Id),       // money back; settled stays
            Row("ADJUSTMENT", -5m, "PAID", legacyCash.Id),  // correction of a keyed-in amount
            Row("INITIAL_PAYMENT", 999m, "FAILED")          // failed attempts never count
        };

        var balance = PaymentLedger.Balance(invoice, rows);

        balance.LegacyDiscount.Should().Be(10m);
        balance.AmountDue.Should().Be(90m);
        balance.Settled.Should().Be(85m);
        balance.Refunded.Should().Be(15m);
        balance.Outstanding.Should().Be(5m);
        balance.NetReceived.Should().Be(70m);
        PaymentLedger.RemainingOnPayment(paid, rows).Should().Be(45m);
        PaymentLedger.RemainingOnPayment(legacyCash, rows).Should().Be(25m);
        PaymentLedger.IsSettlement(legacyCash).Should().BeTrue();
        PaymentLedger.IsSettlement(rows[2]).Should().BeFalse();
    }

    [Theory]
    [InlineData(0, 0, "ISSUED")]
    [InlineData(40, 0, "PARTIALLY_PAID")]
    [InlineData(100, 0, "PAID")]
    [InlineData(100, 30, "PAID")]
    [InlineData(100, 100, "REFUNDED")]
    public void InvoiceStatus_FollowsTheLedger(decimal settled, decimal refunded, string expected)
    {
        var invoice = new SessionInvoice { TotalAmount = 100m, InvoiceStatus = "ISSUED" };
        var rows = new List<SessionPayment>();
        if (settled > 0) rows.Add(Row("INITIAL_PAYMENT", settled));
        if (refunded > 0) rows.Add(Row("REFUND", -refunded, "REFUNDED", rows[0].Id));
        PaymentLedger.InvoiceStatusFor(invoice, PaymentLedger.Balance(invoice, rows)).Should().Be(expected);
        PaymentLedger.InvoiceStatusFor(new SessionInvoice { InvoiceStatus = "CANCELLED" }, PaymentLedger.Balance(invoice, rows)).Should().Be("CANCELLED");
    }

    [Theory]
    [InlineData(new[] { "PAID" }, "PAID")]
    [InlineData(new[] { "PAID", "ISSUED" }, "PARTIALLY_PAID")]
    [InlineData(new[] { "PARTIALLY_PAID", "PAID" }, "PARTIALLY_PAID")]
    [InlineData(new[] { "REFUNDED" }, "REFUNDED")]
    [InlineData(new[] { "REFUNDED", "PAID" }, "PAID")]
    [InlineData(new[] { "REFUNDED", "ISSUED" }, "PENDING")]
    [InlineData(new[] { "CANCELLED", "ISSUED" }, "PENDING")]
    public void SessionStatus_CombinesItsInvoices(string[] invoices, string expected) =>
        PaymentLedger.SessionStatusFor(invoices).Should().Be(expected);

    [Fact]
    public void Fingerprint_IsStable_AndChangesWithEveryPayloadField()
    {
        var invoice = Guid.NewGuid();
        var baseline = PaymentLedger.Fingerprint("PAYMENT", invoice, 10m, "UPI", "R1", null, false);
        baseline.Should().MatchRegex("^[0-9a-f]{64}$").And.Be(PaymentLedger.Fingerprint("PAYMENT", invoice, 10.00m, "UPI", "R1", null, false));
        new[]
        {
            PaymentLedger.Fingerprint("REFUND", invoice, 10m, "UPI", "R1", null, false),
            PaymentLedger.Fingerprint("PAYMENT", Guid.NewGuid(), 10m, "UPI", "R1", null, false),
            PaymentLedger.Fingerprint("PAYMENT", invoice, 10.01m, "UPI", "R1", null, false),
            PaymentLedger.Fingerprint("PAYMENT", invoice, 10m, "CARD", "R1", null, false),
            PaymentLedger.Fingerprint("PAYMENT", invoice, 10m, "UPI", "R2", null, false),
            PaymentLedger.Fingerprint("PAYMENT", invoice, 10m, "UPI", "R1", "x", false),
            PaymentLedger.Fingerprint("PAYMENT", invoice, 10m, "UPI", "R1", null, true)
        }.Should().NotContain(baseline).And.OnlyHaveUniqueItems();
    }

    [Fact]
    public void CafeDay_IsTheLocalDayInIndia()
    {
        var (start, end) = CafeClock.DayWindowUtc(new DateOnly(2026, 12, 9));
        start.Should().Be(new DateTime(2026, 12, 8, 18, 30, 0, DateTimeKind.Utc));
        end.Should().Be(new DateTime(2026, 12, 9, 18, 30, 0, DateTimeKind.Utc));
        CafeClock.Today(new DateTime(2026, 12, 8, 19, 0, 0, DateTimeKind.Utc)).Should().Be(new DateOnly(2026, 12, 9));
    }

    [Fact]
    public async Task Service_RecordsUpiAndCardOnlyWithAReference_ReplaysRetries_AndRejectsAReusedKey()
    {
        var (db, invoice) = await SeedAsync(90m);
        await using var _ = db;
        var billing = new BillingService(db);
        var staff = Guid.NewGuid();

        await FluentActions.Invoking(() => billing.RecordPaymentAsync(invoice.Id, 90m, "UPI", "k-upi", staff, default)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => billing.RecordPaymentAsync(invoice.Id, 90m, "WALLET", "k-w", staff, default)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => billing.RecordPaymentAsync(invoice.Id, 90.001m, "CASH", "k-r", staff, default)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => billing.RecordPaymentAsync(invoice.Id, 90m, "CASH", new string('k', 129), staff, default)).Should().ThrowAsync<ArgumentException>();

        var first = await billing.RecordPaymentAsync(invoice.Id, 30m, "upi", "k-1", staff, default, allowPartial: true, reference: " UPI-77 ");
        first.Replayed.Should().BeFalse();
        first.Payment.PaymentMethod.Should().Be("UPI");
        first.Payment.PaymentReference.Should().Be("UPI-77");
        first.Receipt!.ReceiptNumber.Should().MatchRegex("^RCPT-[0-9]{8}-[0-9]{6}$");
        first.Receipt.OutstandingAfter.Should().Be(60m);
        first.Balance.Outstanding.Should().Be(60m);
        first.Invoice.InvoiceStatus.Should().Be("PARTIALLY_PAID");

        var replay = await billing.RecordPaymentAsync(invoice.Id, 30m, "UPI", "k-1", staff, default, allowPartial: true, reference: "UPI-77");
        replay.Replayed.Should().BeTrue();
        replay.Payment.Id.Should().Be(first.Payment.Id);
        replay.Receipt!.ReceiptNumber.Should().Be(first.Receipt.ReceiptNumber);

        await FluentActions.Invoking(() => billing.RecordPaymentAsync(invoice.Id, 30m, "UPI", "k-1", staff, default, allowPartial: true, reference: "UPI-78"))
            .Should().ThrowAsync<IdempotencyKeyReusedException>();
        await FluentActions.Invoking(() => billing.RecordPaymentAsync(invoice.Id, 60.01m, "CASH", "k-2", staff, default, allowPartial: true))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*overpayment is not permitted*");

        (await db.SessionPayments.CountAsync()).Should().Be(1);
        (await db.PaymentReceipts.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Service_RefundVoidAndAdjust_ActOnOnePayment_AndRespectWhatIsLeft()
    {
        var (db, invoice) = await SeedAsync(100m);
        await using var _ = db;
        var billing = new BillingService(db);
        var staff = Guid.NewGuid();
        var admin = Guid.NewGuid();

        var cash = await billing.RecordPaymentAsync(invoice.Id, 100m, "CASH", "p-1", staff, default);
        var refund = await billing.RefundPaymentAsync(cash.Payment.Id, 40m, "r-1", "Left early", admin, default);
        refund.Payment.Amount.Should().Be(-40m);
        refund.Payment.RelatedPaymentId.Should().Be(cash.Payment.Id);
        refund.Receipt!.ReceiptType.Should().Be(PaymentReceipt.TypeRefund);
        refund.Invoice.InvoiceStatus.Should().Be("PAID");
        refund.Balance.NetReceived.Should().Be(60m);

        await FluentActions.Invoking(() => billing.RefundPaymentAsync(cash.Payment.Id, 60.01m, "r-2", "too much", admin, default)).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Invoking(() => billing.VoidPaymentAsync(cash.Payment.Id, "v-1", "has a refund", admin, default)).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Invoking(() => billing.RefundPaymentAsync(refund.Payment.Id, 1m, "r-3", "refund a refund", admin, default)).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Invoking(() => billing.RefundPaymentAsync(cash.Payment.Id, 1m, "r-4", "  ", admin, default)).Should().ThrowAsync<ArgumentException>();

        var rest = await billing.RefundPaymentAsync(cash.Payment.Id, 60m, "r-5", "Station fault", admin, default);
        rest.Invoice.InvoiceStatus.Should().Be("REFUNDED");
        rest.Balance.Outstanding.Should().Be(0m);

        var (db2, second) = await SeedAsync(50m);
        await using var __ = db2;
        var billing2 = new BillingService(db2);
        var wrong = await billing2.RecordPaymentAsync(second.Id, 20m, "CARD", "p-2", staff, default, allowPartial: true, reference: "AUTH-1");
        var corrected = await billing2.AdjustPaymentAsync(wrong.Payment.Id, -5m, "a-1", "Keyed 20, card slip says 15", admin, default);
        corrected.Payment.PaymentMethod.Should().Be("CARD");
        corrected.Balance.Outstanding.Should().Be(35m);
        await FluentActions.Invoking(() => billing2.AdjustPaymentAsync(wrong.Payment.Id, 35.01m, "a-2", "over", admin, default)).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Invoking(() => billing2.AdjustPaymentAsync(wrong.Payment.Id, -15.01m, "a-3", "below zero", admin, default)).Should().ThrowAsync<InvalidOperationException>();

        var (db3, third) = await SeedAsync(50m);
        await using var ___ = db3;
        var billing3 = new BillingService(db3);
        var mistaken = await billing3.RecordPaymentAsync(third.Id, 50m, "CASH", "p-3", staff, default);
        var voided = await billing3.VoidPaymentAsync(mistaken.Payment.Id, "v-2", "Wrong invoice", admin, default);
        voided.Payment.PaymentType.Should().Be(PaymentLedgerTypes.Void);
        voided.Payment.Amount.Should().Be(-50m);
        voided.Invoice.InvoiceStatus.Should().Be("ISSUED");
        voided.Balance.Outstanding.Should().Be(50m);
        (await billing3.VoidPaymentAsync(mistaken.Payment.Id, "v-2", "Wrong invoice", admin, default)).Replayed.Should().BeTrue();
        await FluentActions.Invoking(() => billing3.VoidPaymentAsync(mistaken.Payment.Id, "v-2", "Different reason", admin, default)).Should().ThrowAsync<IdempotencyKeyReusedException>();
        (await db3.SessionPayments.CountAsync()).Should().Be(2);
        (await db3.PaymentReceipts.Select(r => r.ReceiptNumber).Distinct().CountAsync()).Should().Be(2);
    }

    private static async Task<(GamingCafeDbContext Db, SessionInvoice Invoice)> SeedAsync(decimal total)
    {
        var db = new GamingCafeDbContext(new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), SessionStatus = "ACTIVE", PaymentStatus = "PENDING" };
        var invoice = new SessionInvoice { Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = $"T-{Guid.NewGuid():N}", TotalAmount = total, InvoiceStatus = "ISSUED" };
        db.GamingSessions.Add(session);
        db.SessionInvoices.Add(invoice);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (db, invoice);
    }
}
