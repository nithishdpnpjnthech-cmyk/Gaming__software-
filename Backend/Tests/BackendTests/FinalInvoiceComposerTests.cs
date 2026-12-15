using FluentAssertions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace GamingCafe.Api.Tests;

/// <summary>
/// M02 – composition rules of the single final invoice. The tax rates below are test fixtures carried on
/// the invoices' own snapshots, exactly as issued invoices carry them; the composer has no rate of its own.
/// </summary>
public class FinalInvoiceComposerTests
{
    private static readonly DateTime Start = new(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);

    private static GamingSession CompletedSession() => new()
    {
        Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), SessionStatus = SessionStatuses.Completed, PaymentStatus = "PENDING",
        PricingType = PricingTypes.Hourly, AppliedRateName = "Standard", AppliedHourlyRate = 100m, PackageDurationMinutesSnapshot = 60,
        StartTimeUtc = Start, ActualEndTimeUtc = Start.AddMinutes(90)
    };

    /// <summary>An issued invoice priced the way the pricing engine prices it, with its rate and method snapshot.</summary>
    private static SessionInvoice Invoice(GamingSession session, string number, decimal subtotal, decimal discount, decimal? rate, int minute,
        string status = "ISSUED", string? method = TaxMethods.Inclusive)
    {
        var (tax, total) = rate is { } r ? PricingCalculator.ApplyTax(subtotal - discount, r, method ?? TaxMethods.Inclusive) : (0m, subtotal - discount);
        return new()
        {
            Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = number, Subtotal = subtotal, DiscountAmount = discount,
            TotalAmount = total, TaxPercentageSnapshot = rate, TaxMethodSnapshot = method, TaxAmount = tax,
            Currency = "INR", InvoiceStatus = status, CreatedAtUtc = Start.AddMinutes(minute)
        };
    }

    private static SessionInvoiceFinalization Finalization(GamingSession session, IEnumerable<SessionInvoice> invoices, string status = SessionStatuses.Completed) => new()
    {
        SessionId = session.Id, TerminalStatus = status, Reason = "ADMIN_ENDED", CompletedAtUtc = Start.AddMinutes(90),
        FinalizedAtUtc = Start.AddMinutes(90), InvoiceIds = invoices.Select(i => i.Id).ToArray(), CorrelationId = Guid.NewGuid()
    };

    private static FinalInvoiceComposition Compose(GamingSession session, SessionInvoiceFinalization? finalization, params SessionInvoice[] invoices) =>
        FinalInvoiceComposer.Compose(session, finalization, invoices, Start.AddHours(2), Guid.NewGuid(), SessionFinalInvoice.SourceApi);

    [Fact]
    public void SessionAndExtension_BecomeOrderedSnapshotLines_WithInclusiveTax()
    {
        var session = CompletedSession();
        var extension = Invoice(session, "INV-2", 50m, 0m, 18m, minute: 60);
        var first = Invoice(session, "INV-1", 100m, 10m, 18m, minute: 0);
        var result = Compose(session, Finalization(session, [first, extension]), extension, first);

        result.IsEligible.Should().BeTrue();
        var invoice = result.Invoice!;
        invoice.Lines.Select(l => (l.LineNumber, l.LineType, l.SourceInvoiceId)).Should().Equal(
            (1, SessionFinalInvoiceLine.TypeSession, first.Id), (2, SessionFinalInvoiceLine.TypeExtension, extension.Id));
        var line1 = invoice.Lines[0];
        (line1.Quantity, line1.UnitPrice, line1.LineSubtotal, line1.DiscountAmount, line1.LineTotal, line1.TaxPercentage, line1.TaxAmount)
            .Should().Be((1m, 100m, 100m, 10m, 90m, 18m, 13.73m)); // 90 × 18 / 118 = 13.7288
        invoice.Lines[1].TaxAmount.Should().Be(7.63m);            // 50 × 18 / 118 = 7.6271
        line1.Description.Should().Be("Gaming session - Standard, 60 min at 100.00/h");
        invoice.Lines[1].Description.Should().Be("Session extension 1");
        (invoice.Subtotal, invoice.DiscountAmount, invoice.TotalAmount, invoice.TaxAmount, invoice.LineCount)
            .Should().Be((150m, 10m, 140m, 21.36m, 2));
        invoice.Lines.Should().OnlyContain(l => l.FinalInvoiceId == invoice.Id);
        invoice.Currency.Should().Be("INR");
        invoice.TaxMethod.Should().Be(TaxMethods.Inclusive);
        invoice.Lines.Should().OnlyContain(l => l.TaxMethod == TaxMethods.Inclusive);
        invoice.FinalInvoiceNumber.Should().Be(FinalInvoiceComposer.NumberFor(session.Id, session.ActualEndTimeUtc!.Value));
    }

    [Fact]
    public void LineTax_UsesEachInvoicesOwnRateSnapshot()
    {
        var session = CompletedSession();
        var first = Invoice(session, "INV-1", 118m, 0m, 18m, 0);
        var extension = Invoice(session, "INV-2", 112m, 0m, 12m, 30);
        var invoice = Compose(session, Finalization(session, [first, extension]), first, extension).Invoice!;
        invoice.Lines.Select(l => (l.TaxPercentage, l.TaxAmount)).Should().Equal((18m, 18m), (12m, 12m));
        invoice.TaxAmount.Should().Be(30m);
    }

    [Fact]
    public void CancelledInvoices_AreNotBilled()
    {
        var session = CompletedSession();
        var first = Invoice(session, "INV-1", 100m, 0m, 18m, 0);
        var cancelled = Invoice(session, "INV-2", 50m, 0m, 18m, 30, status: "CANCELLED");
        var invoice = Compose(session, Finalization(session, [first, cancelled]), first, cancelled).Invoice!;
        invoice.Lines.Should().ContainSingle().Which.SourceInvoiceId.Should().Be(first.Id);
        invoice.TotalAmount.Should().Be(100m);
    }

    [Fact]
    public void NumberFor_IsDeterministicPerSession()
    {
        var id = Guid.Parse("0123456789ab4cdef0123456789abcde");
        FinalInvoiceComposer.NumberFor(id, Start).Should().Be("FIN-20261208-0123456789AB");
        FinalInvoiceComposer.NumberFor(id, Start).Should().Be(FinalInvoiceComposer.NumberFor(id, Start));
    }

    public static TheoryData<string, string> IneligibleCases => new()
    {
        { "active", "only a completed session" },
        { "cancelled", "only a completed session" },
        { "no-finalization", "no completion record" },
        { "no-end-time", "no recorded end time" },
        { "no-tax-snapshot", "no tax rate snapshot" },
        { "bad-tax-snapshot", "invalid tax rate snapshot" },
        { "bad-arithmetic", "does not equal subtotal" },
        { "exclusive-without-tax", "plus tax" },
        { "unknown-tax-method", "unknown tax method" },
        { "excess-discount", "discount larger than its subtotal" },
        { "fractional-amount", "more than two decimals" },
        { "invoice-set-changed", "differ from those recorded" },
        { "no-billable-invoice", "no billable invoice" },
        { "mixed-currency", "more than one currency" }
    };

    [Theory]
    [MemberData(nameof(IneligibleCases))]
    public void IneligibleSessions_ProduceNoInvoiceAndExplainWhy(string scenario, string reason)
    {
        var session = CompletedSession();
        var invoice = Invoice(session, "INV-1", 100m, 0m, 18m, 0);
        var invoices = new List<SessionInvoice> { invoice };
        SessionInvoiceFinalization? finalization = Finalization(session, invoices);
        switch (scenario)
        {
            case "active": session.SessionStatus = SessionStatuses.Active; session.ActualEndTimeUtc = null; break;
            case "cancelled": session.SessionStatus = SessionStatuses.Cancelled; finalization = Finalization(session, invoices, SessionStatuses.Cancelled); break;
            case "no-finalization": finalization = null; break;
            case "no-end-time": session.ActualEndTimeUtc = null; break;
            case "no-tax-snapshot": invoice.TaxPercentageSnapshot = null; break;
            case "bad-tax-snapshot": invoice.TaxPercentageSnapshot = 120m; break;
            case "bad-arithmetic": invoice.TotalAmount = 99m; break;
            case "exclusive-without-tax": invoice.TaxMethodSnapshot = TaxMethods.Exclusive; break; // total still lacks the 18.00 tax
            case "unknown-tax-method": invoice.TaxMethodSnapshot = "GROSS"; break;
            case "excess-discount": invoice.DiscountAmount = 150m; invoice.TotalAmount = -50m; break;
            case "fractional-amount": invoice.Subtotal = 100.005m; invoice.TotalAmount = 100.005m; break;
            case "invoice-set-changed": invoices.Add(Invoice(session, "INV-2", 50m, 0m, 18m, 30)); break;
            case "no-billable-invoice": invoice.InvoiceStatus = "CANCELLED"; break;
            case "mixed-currency":
                var usd = Invoice(session, "INV-2", 50m, 0m, 18m, 30);
                usd.Currency = "USD";
                invoices.Add(usd);
                finalization = Finalization(session, invoices);
                break;
        }

        var result = Compose(session, finalization, [.. invoices]);

        result.IsEligible.Should().BeFalse();
        result.Invoice.Should().BeNull();
        result.Errors.Should().Contain(e => e.Contains(reason, StringComparison.Ordinal));
    }

    [Fact]
    public void ExclusiveTax_IsAddedOnTopOfEachLine()
    {
        var session = CompletedSession();
        var first = Invoice(session, "INV-1", 100m, 10m, 18m, 0, method: TaxMethods.Exclusive);     // 90 + 16.20
        var extension = Invoice(session, "INV-2", 50m, 0m, 18m, 60, method: TaxMethods.Exclusive);  // 50 + 9.00
        var invoice = Compose(session, Finalization(session, [first, extension]), first, extension).Invoice!;

        invoice.Lines.Select(l => (l.TaxMethod, l.LineSubtotal, l.DiscountAmount, l.TaxAmount, l.LineTotal)).Should().Equal(
            (TaxMethods.Exclusive, 100m, 10m, 16.20m, 106.20m), (TaxMethods.Exclusive, 50m, 0m, 9.00m, 59.00m));
        (invoice.TaxMethod, invoice.Subtotal, invoice.DiscountAmount, invoice.TaxAmount, invoice.TotalAmount)
            .Should().Be((TaxMethods.Exclusive, 150m, 10m, 25.20m, 165.20m));
    }

    [Fact]
    public void InvoicesWithoutAMethodSnapshot_AreInclusive_AndDifferentMethodsMakeAMixedHeader()
    {
        var session = CompletedSession();
        var legacy = Invoice(session, "INV-1", 118m, 0m, 18m, 0, method: null);                     // tax 18 inside 118
        var extension = Invoice(session, "INV-2", 100m, 0m, 18m, 60, method: TaxMethods.Exclusive); // 100 + 18
        var invoice = Compose(session, Finalization(session, [legacy, extension]), legacy, extension).Invoice!;

        invoice.Lines.Select(l => (l.TaxMethod, l.TaxAmount, l.LineTotal)).Should().Equal(
            (TaxMethods.Inclusive, 18m, 118m), (TaxMethods.Exclusive, 18m, 118m));
        (invoice.TaxMethod, invoice.Subtotal, invoice.TaxAmount, invoice.TotalAmount)
            .Should().Be((SessionFinalInvoice.TaxMethodMixed, 218m, 36m, 236m));
    }

    private static GamingCafeDbContext NewDb() =>
        new(new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static async Task<(GamingSession Session, SessionInvoice Invoice)> SeedCompletedAsync(GamingCafeDbContext db)
    {
        var session = CompletedSession();
        var invoice = Invoice(session, $"INV-{Guid.NewGuid():N}"[..12], 100m, 0m, 18m, 0);
        db.GamingSessions.Add(session);
        db.SessionInvoices.Add(invoice);
        db.Set<SessionInvoiceFinalization>().Add(Finalization(session, [invoice]));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (session, invoice);
    }

    [Fact]
    public async Task Service_CreatesOnce_ThenReturnsTheSameInvoice()
    {
        await using var db = NewDb();
        var (session, _) = await SeedCompletedAsync(db);
        var service = new InvoiceFinalizationService(db, NullLogger<InvoiceFinalizationService>.Instance);
        var actor = Guid.NewGuid();

        var first = await service.FinalizeAsync(session.Id, actor, default);
        var second = await service.FinalizeAsync(session.Id, actor, default);

        first.Created.Should().BeTrue();
        second.Created.Should().BeFalse();
        second.Invoice.Id.Should().Be(first.Invoice.Id);
        second.Invoice.Lines.Should().ContainSingle();
        (await db.SessionFinalInvoices.CountAsync()).Should().Be(1);
        (await db.AuditLogs.CountAsync(a => a.Action == "FINAL_INVOICE_CREATED" && a.UserId == actor)).Should().Be(1);
        (await service.GetAsync(session.Id, default))!.Id.Should().Be(first.Invoice.Id);
    }

    [Fact]
    public async Task Service_RejectsUnknownAndIneligibleSessions_WithoutWriting()
    {
        await using var db = NewDb();
        var service = new InvoiceFinalizationService(db, NullLogger<InvoiceFinalizationService>.Instance);
        await FluentActions.Invoking(() => service.FinalizeAsync(Guid.NewGuid(), Guid.NewGuid(), default)).Should().ThrowAsync<KeyNotFoundException>();
        await FluentActions.Invoking(() => service.FinalizeAsync(Guid.NewGuid(), Guid.Empty, default)).Should().ThrowAsync<ArgumentException>();

        var active = CompletedSession();
        active.SessionStatus = SessionStatuses.Active;
        active.ActualEndTimeUtc = null;
        db.GamingSessions.Add(active);
        db.SessionInvoices.Add(Invoice(active, "INV-A", 100m, 0m, 18m, 0));
        await db.SaveChangesAsync();

        var ex = await FluentActions.Invoking(() => service.FinalizeAsync(active.Id, Guid.NewGuid(), default)).Should().ThrowAsync<FinalInvoiceNotEligibleException>();
        ex.Which.Reasons.Should().Contain(r => r.Contains("only a completed session"));
        (await db.SessionFinalInvoices.CountAsync()).Should().Be(0);
        (await db.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task DbContext_RefusesToModifyOrDeleteAFinalizedInvoice()
    {
        await using var db = NewDb();
        var (session, _) = await SeedCompletedAsync(db);
        await new InvoiceFinalizationService(db, NullLogger<InvoiceFinalizationService>.Instance).FinalizeAsync(session.Id, Guid.NewGuid(), default);
        db.ChangeTracker.Clear();

        var line = await db.SessionFinalInvoiceLines.SingleAsync();
        db.Entry(line).Property(l => l.LineTotal).CurrentValue = 1m;
        await FluentActions.Invoking(() => db.SaveChangesAsync()).Should().ThrowAsync<InvalidOperationException>().WithMessage("*immutable*");
        db.ChangeTracker.Clear();

        db.SessionFinalInvoiceLines.Remove(await db.SessionFinalInvoiceLines.SingleAsync());
        FluentActions.Invoking(() => db.SaveChanges()).Should().Throw<InvalidOperationException>().WithMessage("*immutable*");
        db.ChangeTracker.Clear();

        var header = await db.SessionFinalInvoices.SingleAsync();
        db.Entry(header).Property(f => f.TotalAmount).CurrentValue = 0m;
        await FluentActions.Invoking(() => db.SaveChangesAsync()).Should().ThrowAsync<InvalidOperationException>();
        db.ChangeTracker.Clear();
        (await db.SessionFinalInvoiceLines.SingleAsync()).LineTotal.Should().Be(100m);
    }
}
