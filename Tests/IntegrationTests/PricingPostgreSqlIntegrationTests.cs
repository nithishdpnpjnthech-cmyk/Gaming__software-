using System;
using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.IntegrationTests;

[CollectionDefinition("Global billing settings", DisableParallelization = true)]
public sealed class GlobalBillingSettingsCollection { }

/// <summary>Pricing snapshot and quote persistence on real PostgreSQL. Tax values are test fixtures, rolled back.</summary>
/// <remarks>These tests remove or change the shared billing.* settings, so they run alone, after the parallel tests.</remarks>
[Collection("Global billing settings")]
public class PricingPostgreSqlIntegrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    public PricingPostgreSqlIntegrationTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public async Task PostgreSql_QuoteSnapshotDiscountAndExtension_PersistAndReconcile()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        db.Database.IsNpgsql().Should().BeTrue();
        await using var tx = await db.Database.BeginTransactionAsync();

        var settings = new SystemSettingsRepository(db);
        await settings.SetSettingValueAsync(BillingSettingKeys.TaxPercent, "18");
        await settings.SetSettingValueAsync(BillingSettingKeys.TaxMethod, "\"EXCLUSIVE\"");
        await settings.SetSettingValueAsync(BillingSettingKeys.QuoteValidityMinutes, "10");

        var rate = new SessionRate { Name = $"PG fixture {Guid.NewGuid():N}"[..30], HourlyRate = 60m, MinimumCharge = 20m, IsActive = true, IsDefault = true };
        foreach (var r in await db.SessionRates.Where(r => r.IsDefault).ToListAsync()) r.IsDefault = false;
        await db.SaveChangesAsync();
        db.SessionRates.Add(rate);
        var device = new Device { DeviceCode = $"PGP-{Guid.NewGuid().ToString()[..8]}", DisplayName = "Pricing rig", RegistrationStatus = "APPROVED" };
        db.Devices.Add(device);
        await db.SaveChangesAsync();

        var sessions = new SessionRepository(db);
        var devices = new DeviceRepository(db);
        var logs = new LogRepository(db);
        var tax = new TaxConfigurationProvider(settings);
        var service = new GamingSessionService(sessions, devices, new PricingEngine(sessions, tax), logs,
            new DeviceCommandService(new CommandRepository(db), devices, logs), null, null, tax);
        var adminId = Guid.Parse("00000000-0000-0000-0000-000000000100");

        var quote = await service.CreateQuoteAsync(new CreateQuoteRequestDto { PricingType = "HOURLY", DurationMinutes = 60, DiscountAmount = 10m }, adminId);
        quote.TotalAmount.Should().Be(59.00m);

        await settings.SetSettingValueAsync(BillingSettingKeys.TaxPercent, "5");
        rate.HourlyRate = 100m;
        await db.SaveChangesAsync();

        var session = await service.StartSessionAsync(new StartSessionRequestDto
        {
            DeviceId = device.Id, CustomerName = "Walk-in", PricingType = "HOURLY", DurationMinutes = 60, DiscountAmount = 10m, QuoteId = quote.QuoteId
        }, adminId);
        await service.ExtendSessionAsync(session.Id, new ExtendSessionRequestDto { AdditionalMinutes = 30 }, adminId);
        await service.ApplyDiscountAsync(session.Id, new ApplyDiscountRequestDto { DiscountAmount = 5m, Reason = "integration" }, adminId);

        db.ChangeTracker.Clear();
        var stored = await db.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
        stored.QuoteId.Should().Be(quote.QuoteId);
        stored.TaxMethodSnapshot.Should().Be("EXCLUSIVE");
        stored.GstPercentageSnapshot.Should().Be(18m);
        stored.ExtensionHourlyRateSnapshot.Should().Be(quote.ExtensionHourlyRate);
        stored.MinimumChargeSnapshot.Should().Be(20m);
        stored.CustomerTypeSnapshot.Should().Be("GUEST");
        stored.RoundingRuleSnapshot.Should().Be(PricingCalculator.RoundingRule);

        var invoices = await db.SessionInvoices.AsNoTracking().Where(i => i.SessionId == session.Id).ToListAsync();
        invoices.Should().HaveCount(2).And.OnlyContain(i => i.TaxPercentageSnapshot == 18m && i.TaxMethodSnapshot == "EXCLUSIVE");
        stored.TotalAmount.Should().Be(invoices.Sum(i => i.TotalAmount));
        stored.TaxAmount.Should().Be(invoices.Sum(i => i.TaxAmount));
        (await db.SessionPayments.AsNoTracking().CountAsync(p => p.SessionId == session.Id)).Should().Be(0);

        var storedQuote = await db.PricingQuotes.AsNoTracking().SingleAsync(q => q.Id == quote.QuoteId);
        storedQuote.QuoteStatus.Should().Be("CONSUMED");
        storedQuote.ConsumedBySessionId.Should().Be(session.Id);

        await tx.RollbackAsync();
    }

    [Fact]
    public async Task Api_MissingTaxConfiguration_Returns409WithActionableBody_AndValidationEndpointReportsIt()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var keys = new[] { BillingSettingKeys.TaxPercent, BillingSettingKeys.TaxMethod };
        var saved = await db.SystemSettings.AsNoTracking().Where(s => keys.Contains(s.SettingKey)).ToListAsync();
        db.SystemSettings.RemoveRange(await db.SystemSettings.Where(s => keys.Contains(s.SettingKey)).ToListAsync());
        await db.SaveChangesAsync();
        try
        {
            var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
            var admin = await db.Users.Include(u => u.UserRoles).ThenInclude(r => r.Role).FirstAsync(u => u.Username == "admin");
            var token = jwt.GenerateUserToken(admin, new[] { "SUPER_ADMIN" }, Array.Empty<string>());
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var quote = await client.GetAsync("/api/sessions/calculate-price?pricingType=HOURLY&durationMinutes=60");
            quote.StatusCode.Should().Be(HttpStatusCode.Conflict);
            var body = await quote.Content.ReadFromJsonAsync<JsonElement>();
            body.GetProperty("code").GetString().Should().Be(PricingConfigurationException.ErrorCode);
            body.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("settingKey").GetString())
                .Should().Contain(new[] { BillingSettingKeys.TaxPercent, BillingSettingKeys.TaxMethod });

            var status = await client.GetFromJsonAsync<JsonElement>("/api/settings/billing/validation");
            status.GetProperty("isValid").GetBoolean().Should().BeFalse();

            var bad = await client.PutAsJsonAsync($"/api/settings/{BillingSettingKeys.TaxPercent}", "-1");
            bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
        finally
        {
            db.ChangeTracker.Clear();
            db.SystemSettings.RemoveRange(await db.SystemSettings.Where(s => keys.Contains(s.SettingKey)).ToListAsync());
            db.SystemSettings.AddRange(saved);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Api_TaxSettingsUpdateBySuperAdmin_PersistsAndUpdatesCalculatePriceQuote()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var keys = new[] { BillingSettingKeys.TaxPercent, BillingSettingKeys.TaxMethod, BillingSettingKeys.ZeroTaxApproved, BillingSettingKeys.QuoteValidityMinutes };
        var saved = await db.SystemSettings.AsNoTracking().Where(s => keys.Contains(s.SettingKey)).ToListAsync();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var actor = await IntegrationTestUser.CreateAsync(db);
        var client = _factory.CreateClient();

        try
        {
            if (!await db.SessionRates.AnyAsync(r => r.IsActive && r.IsDefault))
            {
                db.SessionRates.Add(new SessionRate { Name = $"TaxTest-{Guid.NewGuid():N}"[..20], HourlyRate = 100m, IsActive = true, IsDefault = true });
                await db.SaveChangesAsync();
            }

            // STAFF & ADMIN cannot mutate tax settings
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateUserToken(actor, ["ADMIN"], []));
            (await client.PutAsJsonAsync($"/api/settings/{BillingSettingKeys.TaxPercent}", "12.5")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            // SUPER_ADMIN updates tax settings and quote updates live
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateUserToken(actor, ["SUPER_ADMIN"], []));
            (await client.PutAsJsonAsync($"/api/settings/{BillingSettingKeys.TaxPercent}", "12.5")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await client.PutAsJsonAsync($"/api/settings/{BillingSettingKeys.TaxMethod}", "\"EXCLUSIVE\"")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await client.PutAsJsonAsync($"/api/settings/{BillingSettingKeys.QuoteValidityMinutes}", "20")).StatusCode.Should().Be(HttpStatusCode.OK);

            var quoteResp = await client.GetAsync("/api/sessions/calculate-price?pricingType=HOURLY&durationMinutes=60");
            quoteResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var quote = await quoteResp.Content.ReadFromJsonAsync<JsonElement>();
            quote.GetProperty("gstPercentage").GetDecimal().Should().Be(12.5m);
            quote.GetProperty("taxMethod").GetString().Should().Be("EXCLUSIVE");
            var baseAmount = quote.GetProperty("baseAmount").GetDecimal();
            var taxAmount = quote.GetProperty("taxAmount").GetDecimal();
            taxAmount.Should().Be(Math.Round(baseAmount * 0.125m, 2, MidpointRounding.AwayFromZero));
            quote.GetProperty("totalAmount").GetDecimal().Should().Be(baseAmount + taxAmount);
        }
        finally
        {
            db.ChangeTracker.Clear();
            db.SystemSettings.RemoveRange(await db.SystemSettings.Where(s => keys.Contains(s.SettingKey)).ToListAsync());
            db.SystemSettings.AddRange(saved);
            await db.SaveChangesAsync();
        }
    }
}
