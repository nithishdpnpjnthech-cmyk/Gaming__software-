using System;
using System.Collections.Generic;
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
        var keys = new[] { BillingSettingKeys.TaxPercent, BillingSettingKeys.TaxMethod, BillingSettingKeys.QuoteValidityMinutes };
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

            // Quote validity is checked first; configure it so the missing tax settings are what is reported.
            (await client.PutAsJsonAsync($"/api/settings/{BillingSettingKeys.QuoteValidityMinutes}", "10")).StatusCode.Should().Be(HttpStatusCode.OK);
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
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await IntegrationTestUser.TokenAsync(db, jwt, actor, "ADMIN"));
            (await client.PutAsJsonAsync($"/api/settings/{BillingSettingKeys.TaxPercent}", "12.5")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            // SUPER_ADMIN updates tax settings and quote updates live
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await IntegrationTestUser.TokenAsync(db, jwt, actor, "SUPER_ADMIN"));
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

    [Fact]
    public async Task Tasks8To14_PricingAdminPoliciesAuditReportsAndK04Rbac_PersistAndVerifyOverHttp()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var actor = await IntegrationTestUser.CreateAsync(db);
        var client = _factory.CreateClient();

        var keys = new[] { "max_pending_devices", BillingSettingKeys.TaxPercent, BillingSettingKeys.TaxMethod, BillingSettingKeys.QuoteValidityMinutes };
        var savedSettings = await db.SystemSettings.AsNoTracking().Where(s => keys.Contains(s.SettingKey)).ToListAsync();
        try
        {
            // STAFF blocked by K04 RBAC on Pricing, Audit, Reports Summary/CSV, and Settings PUT
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await IntegrationTestUser.TokenAsync(db, jwt, actor, "STAFF"));
            (await client.GetAsync("/api/pricing/rates")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await client.GetAsync("/api/devices/logs/audit")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await client.GetAsync("/api/reports/summary?range=week")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await client.GetAsync("/api/reports/export/sessions.csv")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await client.PutAsJsonAsync("/api/settings/max_pending_devices", "30")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            // ADMIN blocked on global settings PUT, permitted on Pricing, Audit, and Reports
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await IntegrationTestUser.TokenAsync(db, jwt, actor, "ADMIN"));
            (await client.PutAsJsonAsync("/api/settings/max_pending_devices", "30")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            var rateName = $"VIP-{Guid.NewGuid():N}"[..16];
            var createRateResp = await client.PostAsJsonAsync("/api/pricing/rates", new SaveSessionRateRequest(
                rateName, "Integration tier", 180m, 200m, null, null, null, 50m, true, false));
            createRateResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var createdRate = (await createRateResp.Content.ReadFromJsonAsync<SessionRateDto>())!;
            createdRate.HourlyRate.Should().Be(180m);

            // SUPER_ADMIN updates persisted policy + tax rules, then live calculate-price uses selected rateId + persisted tax
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await IntegrationTestUser.TokenAsync(db, jwt, actor, "SUPER_ADMIN"));
            (await client.PutAsJsonAsync("/api/settings/max_pending_devices", "35")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await client.PutAsJsonAsync($"/api/settings/{BillingSettingKeys.TaxPercent}", "10")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await client.PutAsJsonAsync($"/api/settings/{BillingSettingKeys.TaxMethod}", "\"EXCLUSIVE\"")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await client.PutAsJsonAsync($"/api/settings/{BillingSettingKeys.QuoteValidityMinutes}", "10")).StatusCode.Should().Be(HttpStatusCode.OK);

            var quoteResp = await client.GetAsync($"/api/sessions/calculate-price?pricingType=HOURLY&durationMinutes=60&rateId={createdRate.Id}");
            quoteResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var quote = await quoteResp.Content.ReadFromJsonAsync<PriceCalculationResultDto>();
            quote!.RateId.Should().Be(createdRate.Id);
            quote.AppliedRateName.Should().Be(rateName);
            quote.TaxMethod.Should().Be("EXCLUSIVE");

            // Disable rate -> PricingEngine rejects unavailable rate
            var disableResp = await client.PutAsJsonAsync($"/api/pricing/rates/{createdRate.Id}", new SaveSessionRateRequest(
                rateName, "Integration tier", 180m, 200m, null, null, null, 50m, false, false));
            disableResp.StatusCode.Should().Be(HttpStatusCode.OK);
            (await client.GetAsync($"/api/sessions/calculate-price?pricingType=HOURLY&durationMinutes=60&rateId={createdRate.Id}"))
                .StatusCode.Should().Be(HttpStatusCode.Conflict);

            // Audit log filtering returns persisted pricing & setting audit entries
            var auditRows = await client.GetFromJsonAsync<List<JsonElement>>($"/api/devices/logs/audit?targetType=SessionRate&search={Uri.EscapeDataString(rateName)}&limit=20");
            auditRows.Should().NotBeEmpty();

            var settingAudit = await client.GetFromJsonAsync<List<JsonElement>>("/api/devices/logs/audit?targetType=SystemSetting&search=max_pending_devices&limit=20");
            settingAudit.Should().NotBeEmpty();

            // M04 reports summary, notifications, and CSV export
            var summaryResp = await client.GetAsync("/api/reports/summary?range=week");
            summaryResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var summary = await summaryResp.Content.ReadFromJsonAsync<JsonElement>();
            summary.GetProperty("invoicedTotal").GetDecimal().Should().BeGreaterThanOrEqualTo(0m);
            summary.GetProperty("activeStaffCount").GetInt32().Should().BeGreaterThanOrEqualTo(1);

            (await client.GetAsync("/api/reports/notifications?limit=20")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await client.GetAsync("/api/reports/export/sessions.csv?days=7")).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            db.ChangeTracker.Clear();
            db.SystemSettings.RemoveRange(await db.SystemSettings.Where(s => keys.Contains(s.SettingKey)).ToListAsync());
            db.SystemSettings.AddRange(savedSettings);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task A04_Phase1_TaxPricingAndPolicies_ReflectInGeneratedInvoicesAndPresence_OverHttp()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();

        var superRole = await db.Roles.FirstAsync(r => r.Code == "SUPER_ADMIN");
        var staffRole = await db.Roles.FirstAsync(r => r.Code == "STAFF");
        var owner = await IntegrationTestUser.CreateAsync(db);
        var staff = await IntegrationTestUser.CreateAsync(db);
        db.UserRoles.AddRange(
            new UserRole { UserId = owner.Id, RoleId = superRole.Id },
            new UserRole { UserId = staff.Id, RoleId = staffRole.Id });

        var device = new Device
        {
            Id = Guid.NewGuid(),
            DeviceCode = $"P1PC-{Guid.NewGuid():N}"[..12],
            DisplayName = "Phase1 Station",
            RegistrationStatus = "APPROVED"
        };
        var heartbeatTime = DateTime.UtcNow.AddSeconds(-25);
        db.Devices.Add(device);
        db.DeviceStatuses.Add(new DeviceStatus
        {
            DeviceId = device.Id,
            LastSeenAt = heartbeatTime,
            ReportedPowerState = "ON",
            LastStatusChangeAt = heartbeatTime
        });
        await db.SaveChangesAsync();

        var ownerClient = _factory.CreateClient();
        ownerClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await IntegrationTestUser.TokenAsync(db, jwt, owner, "SUPER_ADMIN"));
        var staffClient = _factory.CreateClient();
        staffClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await IntegrationTestUser.TokenAsync(db, jwt, staff, "STAFF"));

        var keys = new[]
        {
            BillingSettingKeys.TaxPercent,
            BillingSettingKeys.TaxMethod,
            BillingSettingKeys.QuoteValidityMinutes,
            "heartbeat_timeout_seconds"
        };
        var savedSettings = await db.SystemSettings.AsNoTracking().Where(s => keys.Contains(s.SettingKey)).ToListAsync();

        try
        {
            // Reject invalid policy bounds (< 10s timeout -> 400)
            (await ownerClient.PutAsJsonAsync("/api/settings/heartbeat_timeout_seconds", "5")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await staffClient.PutAsJsonAsync("/api/settings/heartbeat_timeout_seconds", "60")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            // Set 60s timeout -> device seen 25s ago is online; then set 10s -> same device is offline
            (await ownerClient.PutAsJsonAsync("/api/settings/heartbeat_timeout_seconds", "60")).StatusCode.Should().Be(HttpStatusCode.OK);
            var devWhen60 = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/devices/{device.Id}");
            devWhen60.GetProperty("isOnline").GetBoolean().Should().BeTrue();

            (await ownerClient.PutAsJsonAsync("/api/settings/heartbeat_timeout_seconds", "10")).StatusCode.Should().Be(HttpStatusCode.OK);
            var devWhen10 = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/devices/{device.Id}");
            devWhen10.GetProperty("isOnline").GetBoolean().Should().BeFalse();

            // Update tax config (15% EXCLUSIVE) & create active rate (200/hr) -> quote & generated session invoice reflect exact saved tax/rate
            (await ownerClient.PutAsJsonAsync($"/api/settings/{BillingSettingKeys.TaxPercent}", "15")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await ownerClient.PutAsJsonAsync($"/api/settings/{BillingSettingKeys.TaxMethod}", "\"EXCLUSIVE\"")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await ownerClient.PutAsJsonAsync($"/api/settings/{BillingSettingKeys.QuoteValidityMinutes}", "15")).StatusCode.Should().Be(HttpStatusCode.OK);

            var rateName = $"Phase1-Rate-{Guid.NewGuid():N}"[..18];
            var rateResp = await ownerClient.PostAsJsonAsync("/api/pricing/rates", new SaveSessionRateRequest(
                rateName, "Phase1 rate", 200m, null, null, null, null, 0m, true, false));
            rateResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var createdRate = (await rateResp.Content.ReadFromJsonAsync<SessionRateDto>())!;

            // STAFF cannot read/mutate admin pricing catalog
            (await staffClient.GetAsync("/api/pricing/rates")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            var quoteResp = await ownerClient.PostAsJsonAsync("/api/sessions/quotes", new CreateQuoteRequestDto
            {
                PricingType = "HOURLY",
                DurationMinutes = 60,
                RateId = createdRate.Id
            });
            quoteResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var quote = (await quoteResp.Content.ReadFromJsonAsync<PriceCalculationResultDto>())!;
            quote.TaxAmount.Should().Be(30m);
            quote.TotalAmount.Should().Be(230m);

            var startResp = await ownerClient.PostAsJsonAsync("/api/sessions/start", new StartSessionRequestDto
            {
                DeviceId = device.Id,
                CustomerName = "Phase1 Player",
                PricingType = "HOURLY",
                DurationMinutes = 60,
                RateId = createdRate.Id,
                QuoteId = quote.QuoteId
            });
            startResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var startedSession = await startResp.Content.ReadFromJsonAsync<JsonElement>();
            var sessionId = startedSession.GetProperty("id").GetGuid();

            var invoices = await staffClient.GetFromJsonAsync<List<JsonElement>>($"/api/billing/invoices?sessionId={sessionId}");
            invoices.Should().ContainSingle();
            var inv = invoices![0];
            inv.GetProperty("taxPercentageSnapshot").GetDecimal().Should().Be(15m);
            inv.GetProperty("subtotal").GetDecimal().Should().Be(200m);
            inv.GetProperty("taxAmount").GetDecimal().Should().Be(30m);
            inv.GetProperty("totalAmount").GetDecimal().Should().Be(230m);
        }
        finally
        {
            db.ChangeTracker.Clear();
            db.SystemSettings.RemoveRange(await db.SystemSettings.Where(s => keys.Contains(s.SettingKey)).ToListAsync());
            db.SystemSettings.AddRange(savedSettings);
            await db.SaveChangesAsync();
        }
    }
}
