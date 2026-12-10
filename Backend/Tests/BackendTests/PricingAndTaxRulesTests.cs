using FluentAssertions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Tests;

/// <summary>
/// Pricing and tax rules. All rates, tax percentages and minimum charges below are TEST FIXTURE values,
/// not approved business values. Expected amounts follow arithmetically from those fixtures.
/// </summary>
public class PricingAndTaxRulesTests
{
    private sealed class Ctx
    {
        public required GamingCafeDbContext Db { get; init; }
        public required SessionRepository Sessions { get; init; }
        public required PricingEngine Engine { get; init; }
        public required GamingSessionService Service { get; init; }
        public required TaxConfigurationProvider Tax { get; init; }
        public required SessionRate Rate { get; init; }
        public required Guid DeviceId { get; init; }
        public Guid AdminId { get; } = Guid.NewGuid();

        public async Task SetAsync(string key, string? json)
        {
            var existing = await Db.SystemSettings.FindAsync(key);
            if (json == null) { if (existing != null) Db.SystemSettings.Remove(existing); }
            else if (existing == null) Db.SystemSettings.Add(new SystemSetting { SettingKey = key, SettingValue = json });
            else existing.SettingValue = json;
            await Db.SaveChangesAsync();
        }
    }

    private static async Task<Ctx> CreateAsync(string? taxPercent = "18", string? taxMethod = "\"INCLUSIVE\"", decimal hourly = 60m, decimal? minimumCharge = null)
    {
        var db = new GamingCafeDbContext(new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        if (taxPercent != null) db.SystemSettings.Add(new SystemSetting { SettingKey = BillingSettingKeys.TaxPercent, SettingValue = taxPercent });
        if (taxMethod != null) db.SystemSettings.Add(new SystemSetting { SettingKey = BillingSettingKeys.TaxMethod, SettingValue = taxMethod });
        var rate = new SessionRate { Id = Guid.NewGuid(), Name = "Fixture rate", HourlyRate = hourly, MinimumCharge = minimumCharge, IsActive = true, IsDefault = true };
        db.SessionRates.Add(rate);
        var deviceId = Guid.NewGuid();
        db.Devices.Add(new Device { Id = deviceId, DeviceCode = "PC-T1", DisplayName = "Test PC", RegistrationStatus = "APPROVED" });
        await db.SaveChangesAsync();

        var sessions = new SessionRepository(db);
        var devices = new DeviceRepository(db);
        var logs = new LogRepository(db);
        var tax = new TaxConfigurationProvider(new SystemSettingsRepository(db));
        var engine = new PricingEngine(sessions, tax);
        var service = new GamingSessionService(sessions, devices, engine, logs,
            new DeviceCommandService(new CommandRepository(db), devices, logs), null, null, tax);
        return new Ctx { Db = db, Sessions = sessions, Engine = engine, Service = service, Tax = tax, Rate = rate, DeviceId = deviceId };
    }

    private static Task<GamingSessionDto> StartAsync(Ctx c, int minutes = 60, decimal discount = 0, Guid? quoteId = null, Guid? customerId = null) =>
        c.Service.StartSessionAsync(new StartSessionRequestDto
        {
            DeviceId = c.DeviceId, CustomerName = "Walk-in", CustomerId = customerId, PricingType = "HOURLY",
            DurationMinutes = minutes, DiscountAmount = discount, QuoteId = quoteId
        }, c.AdminId);

    // 1. Valid tax configuration
    [Fact]
    public async Task ValidTaxConfiguration_IsReadFromPersistedSettings()
    {
        var c = await CreateAsync("12.5", "\"EXCLUSIVE\"");
        var tax = await c.Tax.GetRequiredAsync();
        tax.TaxPercent.Should().Be(12.5m);
        tax.TaxMethod.Should().Be(TaxMethods.Exclusive);
        (await c.Tax.GetStatusAsync()).IsValid.Should().BeTrue();
    }

    // 2. Missing tax configuration
    [Theory]
    [InlineData(null, "\"INCLUSIVE\"", BillingSettingKeys.TaxPercent)]
    [InlineData("18", null, BillingSettingKeys.TaxMethod)]
    public async Task MissingTaxConfiguration_FailsWithActionableError_AndNoFallback(string? percent, string? method, string missingKey)
    {
        var c = await CreateAsync(percent, method);
        var ex = await FluentActions.Invoking(() => c.Engine.CalculateSessionPriceAsync("HOURLY", 60))
            .Should().ThrowAsync<PricingConfigurationException>();
        ex.Which.Errors.Should().Contain(e => e.SettingKey == missingKey);
        ex.Which.Message.Should().Contain(missingKey);
        var status = await c.Tax.GetStatusAsync();
        status.IsValid.Should().BeFalse();
        status.Errors.Select(e => e.SettingKey).Should().Contain(missingKey);
    }

    // 3. Invalid and negative tax configuration
    [Theory]
    [InlineData("-5")]
    [InlineData("100.01")]
    [InlineData("12.345")]
    [InlineData("\"18\"")]
    [InlineData("abc")]
    [InlineData("true")]
    public async Task InvalidTaxPercent_IsRejectedOnReadAndWrite(string value)
    {
        var c = await CreateAsync(value);
        await FluentActions.Invoking(() => c.Engine.CalculateSessionPriceAsync("HOURLY", 60))
            .Should().ThrowAsync<PricingConfigurationException>();
        BillingSettingsValidator.ValidateForWrite(BillingSettingKeys.TaxPercent, value, false).Should().NotBeNull();
    }

    [Theory]
    [InlineData("\"inclusive\"")]
    [InlineData("\"GROSS\"")]
    [InlineData("INCLUSIVE")]
    [InlineData("1")]
    public async Task InvalidTaxMethod_IsRejected(string value)
    {
        var c = await CreateAsync("18", value);
        await FluentActions.Invoking(() => c.Engine.CalculateSessionPriceAsync("HOURLY", 60))
            .Should().ThrowAsync<PricingConfigurationException>();
        BillingSettingsValidator.ValidateForWrite(BillingSettingKeys.TaxMethod, value, false).Should().NotBeNull();
    }

    [Fact]
    public void UpperBoundary_IsTheStoredTechnicalLimit()
    {
        BillingSettingsValidator.ValidateForWrite(BillingSettingKeys.TaxPercent, "100", false).Should().BeNull();
        BillingSettingsValidator.ValidateForWrite(BillingSettingKeys.TaxPercent, "100.01", false).Should().NotBeNull();
    }

    // 4. Zero tax only when explicitly approved
    [Fact]
    public async Task ZeroTax_IsRejectedUntilExplicitlyApproved()
    {
        var c = await CreateAsync("0");
        await FluentActions.Invoking(() => c.Engine.CalculateSessionPriceAsync("HOURLY", 60))
            .Should().ThrowAsync<PricingConfigurationException>().WithMessage($"*{BillingSettingKeys.ZeroTaxApproved}*");
        BillingSettingsValidator.ValidateForWrite(BillingSettingKeys.TaxPercent, "0", currentZeroApproved: false).Should().NotBeNull();

        await c.SetAsync(BillingSettingKeys.ZeroTaxApproved, "true");
        var price = await c.Engine.CalculateSessionPriceAsync("HOURLY", 60);
        price.TaxAmount.Should().Be(0m);
        price.TotalAmount.Should().Be(60m);
        BillingSettingsValidator.ValidateForWrite(BillingSettingKeys.TaxPercent, "0", currentZeroApproved: true).Should().BeNull();
    }

    // 5. Hourly pricing
    [Fact]
    public async Task HourlyPricing_UsesServerRateForWholeHours()
    {
        var c = await CreateAsync();
        var price = await c.Engine.CalculateSessionPriceAsync("HOURLY", 120);
        price.BaseAmount.Should().Be(120m);
        price.AppliedHourlyRate.Should().Be(60m);
        price.RateTypeApplied.Should().Be("STANDARD");
        price.ExtensionHourlyRate.Should().Be(60m);
    }

    // 6. Per-minute pricing (pro-rata of the hourly rate, current behaviour)
    [Theory]
    [InlineData(1, 1.00)]
    [InlineData(61, 61.00)]
    [InlineData(7, 7.00)]
    public async Task PerMinutePricing_IsProRataOfHourlyRate(int minutes, double expectedBase)
    {
        var c = await CreateAsync();
        (await c.Engine.CalculateSessionPriceAsync("HOURLY", minutes)).BaseAmount.Should().Be((decimal)expectedBase);
    }

    // 7. Package pricing
    [Fact]
    public async Task PackagePricing_UsesPackagePriceAndDuration_AndRecordsExtensionRate()
    {
        var c = await CreateAsync();
        var pkg = new SessionPackage { Id = Guid.NewGuid(), Name = "Fixture pass", DurationMinutes = 180, Price = 150m, IsActive = true };
        c.Db.SessionPackages.Add(pkg);
        await c.Db.SaveChangesAsync();
        var price = await c.Engine.CalculateSessionPriceAsync("PACKAGE", 60, pkg.Id);
        price.BaseAmount.Should().Be(150m);
        price.DurationMinutes.Should().Be(180);
        price.RateTypeApplied.Should().Be("PACKAGE");
        price.ExtensionHourlyRate.Should().Be(60m);
    }

    // 8. Minimum charge
    [Fact]
    public async Task MinimumCharge_AppliesOnlyWhenConfiguredAndOnlyBelowTheMinimum()
    {
        var c = await CreateAsync(minimumCharge: 30m);
        var shortSession = await c.Engine.CalculateSessionPriceAsync("HOURLY", 10);
        shortSession.BaseAmount.Should().Be(30m);
        shortSession.MinimumChargeApplied.Should().BeTrue();
        shortSession.MinimumCharge.Should().Be(30m);

        var longSession = await c.Engine.CalculateSessionPriceAsync("HOURLY", 60);
        longSession.BaseAmount.Should().Be(60m);
        longSession.MinimumChargeApplied.Should().BeFalse();

        var noMinimum = await CreateAsync();
        (await noMinimum.Engine.CalculateSessionPriceAsync("HOURLY", 10)).BaseAmount.Should().Be(10m);
    }

    // 9. Rounding
    [Fact]
    public void Rounding_IsTwoDecimalsMidpointToEven_AndRecorded()
    {
        PricingCalculator.Round(0.025m).Should().Be(0.02m);
        PricingCalculator.Round(0.035m).Should().Be(0.04m);
        PricingCalculator.HourlyBase(7, 61m).Should().Be(7.12m); // 7.1166...
        PricingCalculator.ApplyTax(0.50m, 5m, TaxMethods.Exclusive).Should().Be((0.02m, 0.52m));
        PricingCalculator.RoundingRule.Should().Be("MIDPOINT_TO_EVEN_2DP");
    }

    // 10. Discounts
    [Fact]
    public async Task Discounts_AreValidated_AndTaxIsCalculatedAfterDiscount()
    {
        var c = await CreateAsync("18", "\"EXCLUSIVE\"");
        var price = await c.Engine.CalculateSessionPriceAsync("HOURLY", 60, null, 10m);
        price.DiscountAmount.Should().Be(10m);
        price.TaxAmount.Should().Be(9.00m);   // 18% of 50
        price.TotalAmount.Should().Be(59.00m);

        await FluentActions.Invoking(() => c.Engine.CalculateSessionPriceAsync("HOURLY", 60, null, 60.01m)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => c.Engine.CalculateSessionPriceAsync("HOURLY", 60, null, -1m)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => c.Engine.CalculateSessionPriceAsync("HOURLY", 60, null, 1.005m)).Should().ThrowAsync<ArgumentException>();
        (await c.Engine.CalculateSessionPriceAsync("HOURLY", 60, null, 60m)).TotalAmount.Should().Be(0m);
    }

    [Fact]
    public async Task DiscountAfterStart_ReducesInvoice_AndCashMustMatchReducedAmount()
    {
        var c = await CreateAsync();
        var session = await StartAsync(c);
        var discounted = await c.Service.ApplyDiscountAsync(session.Id, new ApplyDiscountRequestDto { DiscountAmount = 10m, Reason = "test" }, c.AdminId);

        var invoice = await c.Db.SessionInvoices.SingleAsync(i => i.SessionId == session.Id);
        invoice.DiscountAmount.Should().Be(10m);
        invoice.TotalAmount.Should().Be(50m);
        invoice.TaxAmount.Should().Be(7.63m); // 50 * 18 / 118
        discounted.TotalAmount.Should().Be(50m);
        (await c.Db.SessionPayments.CountAsync()).Should().Be(0, "a discount is not a payment");

        var billing = new BillingService(c.Db);
        await FluentActions.Invoking(() => billing.ConfirmCashAsync(invoice.Id, 60m, "k1", c.AdminId, default)).Should().ThrowAsync<InvalidOperationException>();
        (await billing.ConfirmCashAsync(invoice.Id, 50m, "k2", c.AdminId, default)).Amount.Should().Be(50m);

        await FluentActions.Invoking(() => c.Service.ApplyDiscountAsync(session.Id, new ApplyDiscountRequestDto { DiscountAmount = 1m }, c.AdminId))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*refund*");
    }

    [Fact]
    public async Task LegacyNegativeAdjustment_ReducesAmountOwedInsteadOfIncreasingIt()
    {
        var c = await CreateAsync();
        var session = await StartAsync(c);
        var invoice = await c.Db.SessionInvoices.SingleAsync(i => i.SessionId == session.Id);
        c.Db.SessionPayments.Add(new SessionPayment
        {
            InvoiceId = invoice.Id, SessionId = session.Id, PaymentType = "ADJUSTMENT", Amount = -10m,
            PaymentMethod = "CASH", PaymentStatus = "PAID", IdempotencyKey = "legacy-discount"
        });
        await c.Db.SaveChangesAsync();
        var billing = new BillingService(c.Db);
        await FluentActions.Invoking(() => billing.ConfirmCashAsync(invoice.Id, 70m, "k1", c.AdminId, default)).Should().ThrowAsync<InvalidOperationException>();
        (await billing.ConfirmCashAsync(invoice.Id, 50m, "k2", c.AdminId, default)).Amount.Should().Be(50m);
        (await c.Db.SessionInvoices.FindAsync(invoice.Id))!.InvoiceStatus.Should().Be("PAID");
    }

    // 11. Inclusive and exclusive tax
    [Theory]
    [InlineData("\"INCLUSIVE\"", 9.15, 60.00)]
    [InlineData("\"EXCLUSIVE\"", 10.80, 70.80)]
    public async Task InclusiveAndExclusiveTax(string method, double expectedTax, double expectedTotal)
    {
        var c = await CreateAsync("18", method);
        var price = await c.Engine.CalculateSessionPriceAsync("HOURLY", 60);
        price.BaseAmount.Should().Be(60m);
        price.TaxAmount.Should().Be((decimal)expectedTax);
        price.TotalAmount.Should().Be((decimal)expectedTotal);
        price.TaxMethod.Should().Be(method.Trim('"'));
    }

    // 12. Guest and registered customers
    [Fact]
    public async Task GuestAndRegisteredCustomers_ArePricedTheSame_AndTypeIsSnapshotted()
    {
        var c = await CreateAsync();
        var customer = new Customer { Id = Guid.NewGuid(), CustomerCode = "C1", Name = "Member", IsActive = true };
        c.Db.Customers.Add(customer);
        var device2 = Guid.NewGuid();
        c.Db.Devices.Add(new Device { Id = device2, DeviceCode = "PC-T2", DisplayName = "Test PC 2", RegistrationStatus = "APPROVED" });
        await c.Db.SaveChangesAsync();

        var guest = await StartAsync(c);
        var registered = await c.Service.StartSessionAsync(new StartSessionRequestDto
        {
            DeviceId = device2, CustomerId = customer.Id, CustomerName = "Member", PricingType = "HOURLY", DurationMinutes = 60
        }, c.AdminId);

        registered.TotalAmount.Should().Be(guest.TotalAmount);
        (await c.Db.GamingSessions.FindAsync(guest.Id))!.CustomerTypeSnapshot.Should().Be(CustomerTypes.Guest);
        (await c.Db.GamingSessions.FindAsync(registered.Id))!.CustomerTypeSnapshot.Should().Be(CustomerTypes.Registered);
    }

    // 13. Quote and session-start consistency
    [Fact]
    public async Task Quote_IsBinding_EvenAfterRateAndTaxChange_AndCanBeUsedOnce()
    {
        var c = await CreateAsync();
        await FluentActions.Invoking(() => c.Service.CreateQuoteAsync(new CreateQuoteRequestDto { PricingType = "HOURLY", DurationMinutes = 60 }, c.AdminId))
            .Should().ThrowAsync<PricingConfigurationException>().WithMessage($"*{BillingSettingKeys.QuoteValidityMinutes}*");
        await c.SetAsync(BillingSettingKeys.QuoteValidityMinutes, "15");

        var quote = await c.Service.CreateQuoteAsync(new CreateQuoteRequestDto { PricingType = "HOURLY", DurationMinutes = 60, DiscountAmount = 5m }, c.AdminId);
        quote.QuoteId.Should().NotBeNull();
        quote.QuoteExpiresAtUtc.Should().BeCloseTo(DateTime.UtcNow.AddMinutes(15), TimeSpan.FromMinutes(1));

        c.Rate.HourlyRate = 100m;
        await c.SetAsync(BillingSettingKeys.TaxPercent, "5");

        await FluentActions.Invoking(() => StartAsync(c, 90, 5m, quote.QuoteId)).Should().ThrowAsync<ArgumentException>();
        var session = await StartAsync(c, 60, 5m, quote.QuoteId);
        session.BaseAmount.Should().Be(quote.BaseAmount);
        session.TotalAmount.Should().Be(quote.TotalAmount);
        session.TaxAmount.Should().Be(quote.TaxAmount);
        session.GstPercentage.Should().Be(18m);
        session.QuoteId.Should().Be(quote.QuoteId);
        (await c.Db.PricingQuotes.FindAsync(quote.QuoteId))!.QuoteStatus.Should().Be(QuoteStatuses.Consumed);

        await c.Service.CancelSessionAsync(session.Id, c.AdminId);
        await FluentActions.Invoking(() => StartAsync(c, 60, 5m, quote.QuoteId))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*already been used*");
    }

    [Fact]
    public async Task ExpiredQuote_IsRejected()
    {
        var c = await CreateAsync();
        await c.SetAsync(BillingSettingKeys.QuoteValidityMinutes, "15");
        var quote = await c.Service.CreateQuoteAsync(new CreateQuoteRequestDto { PricingType = "HOURLY", DurationMinutes = 60 }, c.AdminId);
        var stored = await c.Db.PricingQuotes.FindAsync(quote.QuoteId);
        stored!.ExpiresAtUtc = DateTime.UtcNow.AddSeconds(-1);
        await c.Db.SaveChangesAsync();
        await FluentActions.Invoking(() => StartAsync(c, 60, 0, quote.QuoteId)).Should().ThrowAsync<InvalidOperationException>().WithMessage("*expired*");
    }

    // 14. Immutable snapshot behaviour
    [Fact]
    public async Task Extension_UsesSessionSnapshot_NotChangedRatesOrTax()
    {
        var c = await CreateAsync();
        var session = await StartAsync(c);
        c.Rate.HourlyRate = 100m;
        await c.SetAsync(BillingSettingKeys.TaxPercent, "5");
        await c.SetAsync(BillingSettingKeys.TaxMethod, "\"EXCLUSIVE\"");

        var request = await c.Service.RequestExtensionAsync(session.Id, 30);
        request.CalculatedAmount.Should().Be(30m);
        await c.Service.ExtendSessionAsync(session.Id, new ExtendSessionRequestDto { AdditionalMinutes = 30 }, c.AdminId);

        var ext = await c.Db.SessionInvoices.Where(i => i.SessionId == session.Id).OrderBy(i => i.CreatedAtUtc).LastAsync();
        ext.Subtotal.Should().Be(30m);
        ext.TaxPercentageSnapshot.Should().Be(18m);
        ext.TaxMethodSnapshot.Should().Be(TaxMethods.Inclusive);
        ext.TaxAmount.Should().Be(4.58m); // 30 * 18 / 118
        ext.TotalAmount.Should().Be(30m);

        var stored = await c.Db.GamingSessions.FindAsync(session.Id);
        stored!.GstPercentageSnapshot.Should().Be(18m);
        stored.TaxMethodSnapshot.Should().Be(TaxMethods.Inclusive);
        stored.AppliedHourlyRate.Should().Be(60m);
        stored.RoundingRuleSnapshot.Should().Be(PricingCalculator.RoundingRule);
        stored.PricingCalculatedAtUtc.Should().NotBeNull();
    }

    // 15. Invoice and quote reconciliation
    [Fact]
    public async Task SessionTotals_AlwaysEqualTheSumOfItsInvoices()
    {
        var c = await CreateAsync("18", "\"EXCLUSIVE\"");
        var session = await StartAsync(c, 60, 10m);
        await c.Service.ExtendSessionAsync(session.Id, new ExtendSessionRequestDto { AdditionalMinutes = 30 }, c.AdminId);
        await c.Service.ApplyDiscountAsync(session.Id, new ApplyDiscountRequestDto { DiscountAmount = 5m }, c.AdminId);

        var stored = await c.Db.GamingSessions.FindAsync(session.Id);
        var invoices = await c.Db.SessionInvoices.Where(i => i.SessionId == session.Id).ToListAsync();
        invoices.Should().HaveCount(2);
        stored!.BaseAmount.Should().Be(invoices.Sum(i => i.Subtotal));
        stored.DiscountAmount.Should().Be(invoices.Sum(i => i.DiscountAmount));
        stored.TaxAmount.Should().Be(invoices.Sum(i => i.TaxAmount));
        stored.TotalAmount.Should().Be(invoices.Sum(i => i.TotalAmount));
        foreach (var i in invoices)
            i.TotalAmount.Should().Be(i.Subtotal - i.DiscountAmount + i.TaxAmount, "exclusive tax is added on top");
    }

    // 16. Invalid pricing inputs
    [Fact]
    public async Task InvalidInputs_AreRejected()
    {
        var c = await CreateAsync();
        await FluentActions.Invoking(() => c.Engine.CalculateSessionPriceAsync("HOURLY", 0)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => c.Engine.CalculateSessionPriceAsync("MINUTE", 60)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => c.Engine.CalculateSessionPriceAsync("", 60)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => c.Engine.CalculateSessionPriceAsync("PACKAGE", 60)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => c.Engine.CalculateSessionPriceAsync("PACKAGE", 60, Guid.NewGuid())).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Invoking(() => c.Engine.CalculateSessionPriceAsync("HOURLY", int.MaxValue)).Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task RateConfiguration_HasNoFallbacks()
    {
        var c = await CreateAsync();
        c.Rate.PeakRate = 90m; // peak rate without peak hours
        await c.Db.SaveChangesAsync();
        await FluentActions.Invoking(() => c.Engine.CalculateSessionPriceAsync("HOURLY", 60)).Should().ThrowAsync<PricingConfigurationException>();

        c.Rate.PeakRate = null;
        c.Rate.IsDefault = false; // an active rate exists but none is marked default
        await c.Db.SaveChangesAsync();
        await FluentActions.Invoking(() => c.Engine.CalculateSessionPriceAsync("HOURLY", 60))
            .Should().ThrowAsync<PricingConfigurationException>().WithMessage("*default*");
    }

    [Fact]
    public async Task RateAndPackageManagement_ValidatesInput_AndKeepsOneDefault()
    {
        var c = await CreateAsync();
        var admin = new PricingAdminService(c.Db);
        FluentActions.Invoking(() => PricingAdminService.ValidateRate(new SaveSessionRateRequest("Bad", null, 60m, null, 90m, 18, null, null)))
            .Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => PricingAdminService.ValidateRate(new SaveSessionRateRequest("Bad", null, 0m, null, null, null, null, null)))
            .Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => PricingAdminService.ValidatePackage(new SaveSessionPackageRequest("Bad", null, 0, 10m)))
            .Should().Throw<ArgumentException>();

        var created = await admin.CreateRateAsync(new SaveSessionRateRequest("New default", null, 70m, null, null, null, null, 20m, true, true), c.AdminId, default);
        (await c.Db.SessionRates.CountAsync(r => r.IsDefault)).Should().Be(1);
        (await c.Db.SessionRates.FindAsync(created.Id))!.IsDefault.Should().BeTrue();
        (await c.Engine.CalculateSessionPriceAsync("HOURLY", 60)).AppliedHourlyRate.Should().Be(70m);
        (await c.Db.AuditLogs.CountAsync(a => a.Action == "SESSION_RATE_CREATED")).Should().Be(1);
    }

    [Theory]
    [InlineData("cafe_name", "Elite Gaming Lounge")]
    [InlineData("cafe_name", "")]
    [InlineData("heartbeat_interval_seconds", "5 seconds")]
    public void SettingValue_ThatIsNotJson_IsRejectedBeforeSaving(string key, string value)
    {
        GamingCafe.Api.Controllers.SettingValueValidator.Validate(key, value).Should().NotBeNull();
    }

    [Theory]
    [InlineData("cafe_name", "\"Elite Gaming Lounge\"")]
    [InlineData("heartbeat_interval_seconds", "5")]
    [InlineData("billing.tax_method", "\"INCLUSIVE\"")]
    [InlineData("billing.tax_zero_rate_approved", "true")]
    public void SettingValue_ThatIsJson_IsAccepted(string key, string value)
    {
        GamingCafe.Api.Controllers.SettingValueValidator.Validate(key, value).Should().BeNull();
    }
}
