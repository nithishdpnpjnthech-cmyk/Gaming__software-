using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GamingCafe.IntegrationTests;

public sealed class SessionManagerHttpTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Theory]
    [InlineData("SUPER_ADMIN")]
    [InlineData("ADMIN")]
    [InlineData("STAFF")]
    public async Task SessionManager_ReadsAndPersistsPermittedLifecycleOverHttp(string role)
    {
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var user = await IntegrationTestUser.CreateAsync(db);
        var device = new Device
        {
            DeviceCode = $"A02-{Guid.NewGuid():N}",
            DisplayName = "A02 session station",
            RegistrationStatus = RegistrationStatuses.Approved
        };
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        await new SystemSettingsRepository(db).SetSettingValueAsync("billing.tax_percent", "18");
        await new SystemSettingsRepository(db).SetSettingValueAsync("billing.tax_method", "\"INCLUSIVE\"");

        var tokens = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var request = new StartSessionRequestDto
        {
            DeviceId = device.Id, CustomerName = "A02 test player", DurationMinutes = 30
        };
        const string sessions = "/api/sessions";
        var restricted = role == "STAFF";
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            tokens.GenerateUserToken(user, [role], []));
        if (restricted)
        {
            using var forbidden = await client.PostAsJsonAsync(sessions + "/start", request);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            var manager = await IntegrationTestUser.CreateAsync(db);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                tokens.GenerateUserToken(manager, ["ADMIN"], []));
        }

        using var startResponse = await client.PostAsJsonAsync(sessions + "/start", request);
        startResponse.EnsureSuccessStatusCode();
        var started = Assert.IsType<GamingSessionDto>(await startResponse.Content.ReadFromJsonAsync<GamingSessionDto>());
        var target = $"{sessions}/{started.Id}";
        Assert.Equal(SessionStatuses.Active, started.SessionStatus);
        Assert.Equal(device.Id, started.DeviceId);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            tokens.GenerateUserToken(user, [role], []));
        var active = Assert.Single((await client.GetFromJsonAsync<GamingSessionDto[]>(sessions + "/active"))!,
            row => row.Id == started.Id);
        Assert.Equal(request.CustomerName, active.CustomerName);
        Assert.Equal(device.DeviceCode, active.DeviceCode);
        Assert.NotNull(active.StartTimeUtc);
        Assert.True(active.EndTimeUtc > active.StartTimeUtc);

        using var anonymous = factory.CreateClient();
        foreach (var action in new[] { "resume", "extend", "end" })
        {
            using var denied = await anonymous.PostAsync($"{target}/{action}", null);
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        }
        using var invalidResume = await client.PostAsync(target + "/resume", null);
        Assert.Equal(HttpStatusCode.Conflict, invalidResume.StatusCode);

        var paused = await PostSessionAsync(client, target + "/pause");
        Assert.Equal(SessionStatuses.Paused, paused.SessionStatus);
        var persistedPause = Assert.IsType<GamingSessionDto>(await client.GetFromJsonAsync<GamingSessionDto>(target));
        Assert.Equal(paused.RemainingSeconds, persistedPause.RemainingSeconds);
        var resumed = await PostSessionAsync(client, target + "/resume");
        Assert.Equal(SessionStatuses.Active, resumed.SessionStatus);
        Assert.Null(resumed.PausedAtUtc);

        using var extensionResponse = await client.PostAsJsonAsync(target + "/extend",
            new ExtendSessionRequestDto { AdditionalMinutes = 15 });
        extensionResponse.EnsureSuccessStatusCode();
        var extended = Assert.IsType<GamingSessionDto>(await extensionResponse.Content.ReadFromJsonAsync<GamingSessionDto>());
        Assert.Equal(45, extended.AllocatedDurationMinutes);
        Assert.True(extended.EndTimeUtc > resumed.EndTimeUtc);
        var persistedExtension = Assert.IsType<GamingSessionDto>(await client.GetFromJsonAsync<GamingSessionDto>(target));
        Assert.Equal(extended.AllocatedDurationMinutes, persistedExtension.AllocatedDurationMinutes);
        Assert.True(persistedExtension.EndTimeUtc > resumed.EndTimeUtc);

        var ended = await PostSessionAsync(client, target + "/end");
        Assert.Equal(SessionStatuses.Completed, ended.SessionStatus);
        Assert.NotNull(ended.ActualEndTimeUtc);
        Assert.DoesNotContain((await client.GetFromJsonAsync<GamingSessionDto[]>(sessions + "/active"))!,
            row => row.Id == started.Id);
        var history = await client.GetFromJsonAsync<GamingSessionDto[]>(sessions + "?status=COMPLETED&limit=100");
        var historical = Assert.Single(history!, row => row.Id == started.Id);
        Assert.All(history!, row => Assert.Equal(SessionStatuses.Completed, row.SessionStatus));
        Assert.NotNull(historical.ActualEndTimeUtc);
        Assert.Equal(extended.TotalAmount, historical.TotalAmount);
        Assert.Equal("CASH", historical.PaymentMethod);

        using var afterEnd = await client.PostAsJsonAsync(target + "/extend", new ExtendSessionRequestDto { AdditionalMinutes = 15 });
        Assert.Equal(HttpStatusCode.Conflict, afterEnd.StatusCode);
        var persisted = await db.GamingSessions.AsNoTracking().SingleAsync(row => row.Id == started.Id);
        Assert.Equal(SessionStatuses.Completed, persisted.SessionStatus);
        Assert.Equal(45, persisted.AllocatedDurationMinutes);
        Assert.NotNull(persisted.ActualEndTimeUtc);
    }

    [Fact]
    public async Task SessionManager_EnforcesRoleRestrictionsValidationNotFoundExpiredAndCancelledHistory()
    {
        using var adminClient = factory.CreateClient();
        using var staffClient = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var admin = await IntegrationTestUser.CreateAsync(db);
        var staff = await IntegrationTestUser.CreateAsync(db);
        var device = new Device
        {
            DeviceCode = $"A02-EDGE-{Guid.NewGuid():N}"[..20],
            DisplayName = "A02 edge station",
            RegistrationStatus = RegistrationStatuses.Approved
        };
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        await new SystemSettingsRepository(db).SetSettingValueAsync("billing.tax_percent", "18");
        await new SystemSettingsRepository(db).SetSettingValueAsync("billing.tax_method", "\"INCLUSIVE\"");

        var tokens = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            tokens.GenerateUserToken(admin, ["ADMIN"], []));
        staffClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            tokens.GenerateUserToken(staff, ["STAFF"], []));

        // 404 Not Found on missing session
        var missing = $"/api/sessions/{Guid.NewGuid()}";
        Assert.Equal(HttpStatusCode.NotFound, (await staffClient.GetAsync(missing)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await staffClient.PostAsync(missing + "/resume", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await staffClient.PostAsJsonAsync(missing + "/extend", new ExtendSessionRequestDto { AdditionalMinutes = 15 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await staffClient.PostAsync(missing + "/end", null)).StatusCode);

        // Start a session as ADMIN
        using var startRes = await adminClient.PostAsJsonAsync("/api/sessions/start", new StartSessionRequestDto
        {
            DeviceId = device.Id, CustomerName = "Edge player", DurationMinutes = 30
        });
        startRes.EnsureSuccessStatusCode();
        var session = Assert.IsType<GamingSessionDto>(await startRes.Content.ReadFromJsonAsync<GamingSessionDto>());
        var target = $"/api/sessions/{session.Id}";

        // Extension request + STAFF forbidden from review/cancel/discount
        using var extReqRes = await staffClient.PostAsJsonAsync(target + "/extension-requests", new ClientExtensionRequestDto { AdditionalMinutes = 15 });
        extReqRes.EnsureSuccessStatusCode();
        var extReq = Assert.IsType<SessionExtensionRequestDto>(await extReqRes.Content.ReadFromJsonAsync<SessionExtensionRequestDto>());

        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.PostAsJsonAsync(
            $"/api/sessions/extension-requests/{extReq.Id}/review",
            new ReviewExtensionRequestDto { Approved = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.PostAsync(target + "/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.PostAsJsonAsync(target + "/discount",
            new ApplyDiscountRequestDto { DiscountAmount = 5 })).StatusCode);

        // 400 Bad Request on invalid Extend inputs
        Assert.Equal(HttpStatusCode.BadRequest, (await staffClient.PostAsJsonAsync(target + "/extend",
            new ExtendSessionRequestDto { AdditionalMinutes = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await staffClient.PostAsJsonAsync(target + "/extend",
            new ExtendSessionRequestDto { AdditionalMinutes = 15, CustomPrice = 10 })).StatusCode);

        // Expired ACTIVE session: extend/pause -> 409 Conflict, end -> 200 OK (COMPLETED)
        var expiredStart = DateTime.UtcNow.AddMinutes(-62);
        var expiredDeadline = DateTime.UtcNow.AddMinutes(-2);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE gaming_sessions SET start_time_utc = {expiredStart}, end_time_utc = {expiredDeadline} WHERE id = {session.Id}");

        Assert.Equal(HttpStatusCode.Conflict, (await staffClient.PostAsJsonAsync(target + "/extend",
            new ExtendSessionRequestDto { AdditionalMinutes = 15 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await staffClient.PostAsync(target + "/pause", null)).StatusCode);
        var endedExpired = await PostSessionAsync(staffClient, target + "/end");
        Assert.Equal(SessionStatuses.Completed, endedExpired.SessionStatus);

        // Expired PAUSED session: resume/extend -> 409 Conflict, end -> 200 OK
        using var startPausedRes = await adminClient.PostAsJsonAsync("/api/sessions/start", new StartSessionRequestDto
        {
            DeviceId = device.Id, CustomerName = "Expired pause player", DurationMinutes = 30
        });
        startPausedRes.EnsureSuccessStatusCode();
        var pausedSession = Assert.IsType<GamingSessionDto>(await startPausedRes.Content.ReadFromJsonAsync<GamingSessionDto>());
        var pausedTarget = $"/api/sessions/{pausedSession.Id}";
        await PostSessionAsync(staffClient, pausedTarget + "/pause");
        var pastPauseStart = DateTime.UtcNow.AddMinutes(-65);
        var pastPauseEnd = DateTime.UtcNow.AddMinutes(-5);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE gaming_sessions SET start_time_utc = {pastPauseStart}, end_time_utc = {pastPauseEnd} WHERE id = {pausedSession.Id}");

        Assert.Equal(HttpStatusCode.Conflict, (await staffClient.PostAsync(pausedTarget + "/resume", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await staffClient.PostAsJsonAsync(pausedTarget + "/extend",
            new ExtendSessionRequestDto { AdditionalMinutes = 15 })).StatusCode);
        var endedPaused = await PostSessionAsync(staffClient, pausedTarget + "/end");
        Assert.Equal(SessionStatuses.Completed, endedPaused.SessionStatus);

        // Cancelled session + history status filter + limit
        using var startCancelRes = await adminClient.PostAsJsonAsync("/api/sessions/start", new StartSessionRequestDto
        {
            DeviceId = device.Id, CustomerName = "Cancelled player", DurationMinutes = 30
        });
        startCancelRes.EnsureSuccessStatusCode();
        var toCancel = Assert.IsType<GamingSessionDto>(await startCancelRes.Content.ReadFromJsonAsync<GamingSessionDto>());
        var cancelled = await PostSessionAsync(adminClient, $"/api/sessions/{toCancel.Id}/cancel");
        Assert.Equal(SessionStatuses.Cancelled, cancelled.SessionStatus);

        var cancelledHistory = await staffClient.GetFromJsonAsync<GamingSessionDto[]>("/api/sessions?status=CANCELLED&limit=1");
        Assert.NotNull(cancelledHistory);
        Assert.Single(cancelledHistory!);
        Assert.Equal(SessionStatuses.Cancelled, cancelledHistory![0].SessionStatus);
    }

    [Fact]
    public async Task PricingQuoteToSessionStartAndPartialThenFullCashInvoiceWorkflow_PersistsAndValidatesOverHttp()
    {
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var admin = await IntegrationTestUser.CreateAsync(db);
        var settingsRepo = new SystemSettingsRepository(db);
        await settingsRepo.SetSettingValueAsync("billing.tax_percent", "18");
        await settingsRepo.SetSettingValueAsync("billing.tax_method", "\"INCLUSIVE\"");
        await settingsRepo.SetSettingValueAsync("billing.quote_validity_minutes", "15");

        var customer = new Customer
        {
            Id = Guid.NewGuid(),
            CustomerCode = $"GC-{Guid.NewGuid():N}"[..12],
            Name = "E2E Quote Player",
            Phone = $"98{Random.Shared.Next(10000000, 99999999)}",
            IsActive = true
        };
        foreach (var existingDefault in await db.SessionRates.Where(r => r.IsDefault).ToListAsync())
            existingDefault.IsDefault = false;
        var vipRate = new SessionRate
        {
            Id = Guid.NewGuid(),
            Name = "Arena Gold",
            Description = "E2E HTTP test tier",
            HourlyRate = 200m,
            IsActive = true,
            IsDefault = true
        };
        var device = new Device
        {
            Id = Guid.NewGuid(),
            DeviceCode = $"E2E-{Guid.NewGuid():N}"[..12],
            DisplayName = "E2E Arena PC",
            RegistrationStatus = RegistrationStatuses.Approved
        };
        db.Customers.Add(customer);
        db.SessionRates.Add(vipRate);
        db.Devices.Add(device);
        await db.SaveChangesAsync();

        var tokens = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            tokens.GenerateUserToken(admin, ["ADMIN"], []));

        var rates = await client.GetFromJsonAsync<SessionRateDto[]>("/api/sessions/rates");
        Assert.Contains(rates!, r => r.Id == vipRate.Id && r.HourlyRate == 200m);

        var preview = await client.GetFromJsonAsync<PriceCalculationResultDto>(
            $"/api/sessions/calculate-price?pricingType=HOURLY&durationMinutes=60&rateId={vipRate.Id}&discount=20");
        Assert.NotNull(preview);
        Assert.Equal(180m, preview!.TotalAmount);

        using var quoteRes = await client.PostAsJsonAsync("/api/sessions/quotes", new CreateQuoteRequestDto
        {
            CustomerId = customer.Id,
            PricingType = "HOURLY",
            DurationMinutes = 60,
            DiscountAmount = 20m
        });
        quoteRes.EnsureSuccessStatusCode();
        var quote = await quoteRes.Content.ReadFromJsonAsync<PriceCalculationResultDto>();
        Assert.NotNull(quote);
        Assert.NotNull(quote!.QuoteId);
        Assert.True(quote.QuoteExpiresAtUtc > quote.CalculatedAtUtc);

        // Unknown quote ID must fail cleanly with 404 NotFound and leave no session
        using var badStart = await client.PostAsJsonAsync("/api/sessions/start", new StartSessionRequestDto
        {
            DeviceId = device.Id,
            CustomerId = customer.Id,
            CustomerName = customer.Name,
            PricingType = "HOURLY",
            RateId = vipRate.Id,
            DurationMinutes = 60,
            DiscountAmount = 20m,
            QuoteId = Guid.NewGuid()
        });
        Assert.Equal(HttpStatusCode.NotFound, badStart.StatusCode);

        // Mismatched duration against persisted quote must fail cleanly with 400 BadRequest
        using var mismatchStart = await client.PostAsJsonAsync("/api/sessions/start", new StartSessionRequestDto
        {
            DeviceId = device.Id,
            CustomerId = customer.Id,
            CustomerName = customer.Name,
            PricingType = "HOURLY",
            RateId = vipRate.Id,
            DurationMinutes = 120,
            DiscountAmount = 20m,
            QuoteId = quote.QuoteId
        });
        Assert.Equal(HttpStatusCode.BadRequest, mismatchStart.StatusCode);

        // Valid quote succeeds and persists invoice
        using var startRes = await client.PostAsJsonAsync("/api/sessions/start", new StartSessionRequestDto
        {
            DeviceId = device.Id,
            CustomerId = customer.Id,
            CustomerName = customer.Name,
            CustomerPhone = customer.Phone,
            PricingType = "HOURLY",
            RateId = vipRate.Id,
            DurationMinutes = 60,
            DiscountAmount = 20m,
            QuoteId = quote.QuoteId
        });
        startRes.EnsureSuccessStatusCode();
        var started = Assert.IsType<GamingSessionDto>(await startRes.Content.ReadFromJsonAsync<GamingSessionDto>());
        Assert.Equal(180m, started.TotalAmount);
        Assert.Equal("PENDING", started.PaymentStatus);

        var invoices = await client.GetFromJsonAsync<System.Text.Json.JsonElement[]>($"/api/billing/invoices?sessionId={started.Id}");
        Assert.NotNull(invoices);
        var inv = Assert.Single(invoices!);
        var invoiceId = inv.GetProperty("id").GetGuid();
        Assert.Equal("ISSUED", inv.GetProperty("invoiceStatus").GetString());
        Assert.Equal(180m, inv.GetProperty("totalAmount").GetDecimal());
        Assert.Equal(0m, inv.GetProperty("paidAmount").GetDecimal());
        Assert.Equal(180m, inv.GetProperty("remainingBalance").GetDecimal());
        Assert.Equal(customer.Name, inv.GetProperty("customerName").GetString());

        // Partial cash confirmation with idempotency protection and receipt reference persistence
        var partialKey = Guid.NewGuid().ToString("N");
        using var partialRes = await client.PostAsJsonAsync($"/api/billing/invoices/{invoiceId}/cash-confirmations",
            new { amount = 80m, idempotencyKey = partialKey, allowPartial = true, reference = "CASH-PART-01" });
        partialRes.EnsureSuccessStatusCode();
        var partialJson = await partialRes.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("CASH-PART-01", partialJson.GetProperty("paymentReference").GetString());

        // Duplicate idempotency key does not double-credit
        using var dupPartialRes = await client.PostAsJsonAsync($"/api/billing/invoices/{invoiceId}/cash-confirmations",
            new { amount = 80m, idempotencyKey = partialKey, allowPartial = true, reference = "CASH-PART-01" });
        dupPartialRes.EnsureSuccessStatusCode();
        var dupJson = await dupPartialRes.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal(partialJson.GetProperty("id").GetGuid(), dupJson.GetProperty("id").GetGuid());

        var afterPartial = await client.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/billing/invoices/{invoiceId}");
        Assert.Equal("PARTIALLY_PAID", afterPartial.GetProperty("invoiceStatus").GetString());
        Assert.Equal(80m, afterPartial.GetProperty("paidAmount").GetDecimal());
        Assert.Equal(100m, afterPartial.GetProperty("remainingBalance").GetDecimal());
        Assert.Equal(1, (await db.SessionPayments.AsNoTracking().CountAsync(p => p.InvoiceId == invoiceId && p.PaymentStatus == "PAID")));

        // Final remaining payment marks invoice and session PAID
        using var finalRes = await client.PostAsJsonAsync($"/api/billing/invoices/{invoiceId}/cash-confirmations",
            new { amount = 100m, idempotencyKey = Guid.NewGuid().ToString("N"), allowPartial = false, reference = "CASH-FINAL-02" });
        finalRes.EnsureSuccessStatusCode();

        var afterFinal = await client.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/billing/invoices/{invoiceId}");
        Assert.Equal("PAID", afterFinal.GetProperty("invoiceStatus").GetString());
        Assert.Equal(180m, afterFinal.GetProperty("paidAmount").GetDecimal());
        Assert.Equal(0m, afterFinal.GetProperty("remainingBalance").GetDecimal());
        Assert.Equal(18m, afterFinal.GetProperty("taxPercentageSnapshot").GetDecimal());

        // Payment history endpoint returns persisted records with filters, reference & actor metadata
        var payments = await client.GetFromJsonAsync<System.Text.Json.JsonElement[]>($"/api/billing/invoices/payments?sessionId={started.Id}&status=PAID");
        Assert.NotNull(payments);
        Assert.Equal(2, payments!.Length);
        Assert.Contains(payments, p => p.GetProperty("amount").GetDecimal() == 80m && p.GetProperty("paymentReference").GetString() == "CASH-PART-01" && p.GetProperty("invoiceNumber").GetString() != null);
        Assert.Contains(payments, p => p.GetProperty("amount").GetDecimal() == 100m && p.GetProperty("paymentReference").GetString() == "CASH-FINAL-02");
        var persistedPayments = await db.SessionPayments.AsNoTracking().Where(p => p.InvoiceId == invoiceId).ToListAsync();
        Assert.Equal(2, persistedPayments.Count);
        Assert.Equal(180m, persistedPayments.Sum(p => p.Amount));
    }

    [Fact]
    public async Task BillingWorkflow_ConcurrentPayments_RbacVoidAndRefund_AndCashDrawerReconciliationOverHttp()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var admin = await IntegrationTestUser.CreateAsync(db);
        var staff = await IntegrationTestUser.CreateAsync(db);
        await new SystemSettingsRepository(db).SetSettingValueAsync("billing.tax_percent", "18");

        var customer = new Customer { Id = Guid.NewGuid(), CustomerCode = $"C-{Guid.NewGuid():N}"[..10], Name = "Concurrency Player", IsActive = true };
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = $"CONC-{Guid.NewGuid():N}"[..10], DisplayName = "Conc Rig", RegistrationStatus = RegistrationStatuses.Approved };
        db.Customers.Add(customer);
        db.Devices.Add(device);
        await db.SaveChangesAsync();

        var tokens = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        using var adminClient = factory.CreateClient();
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GenerateUserToken(admin, ["ADMIN"], []));
        using var staffClient = factory.CreateClient();
        staffClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GenerateUserToken(staff, ["STAFF"], []));

        // Ensure open shift exists (Ok(null) returns 204 NoContent when no shift is open)
        Guid shiftId;
        using var currentShiftRes = await adminClient.GetAsync("/api/cash-drawer/current");
        currentShiftRes.EnsureSuccessStatusCode();
        var shiftBody = (await currentShiftRes.Content.ReadAsStringAsync()).Trim();
        if (currentShiftRes.StatusCode == HttpStatusCode.NoContent || string.IsNullOrEmpty(shiftBody) || shiftBody == "null")
        {
            using var openRes = await adminClient.PostAsJsonAsync("/api/cash-drawer/shifts/open", new { openingBalance = 500m, notes = "HTTP reconciliation test" });
            openRes.EnsureSuccessStatusCode();
            var opened = await openRes.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            shiftId = opened.GetProperty("id").GetGuid();
        }
        else
        {
            using var existingDoc = System.Text.Json.JsonDocument.Parse(shiftBody);
            shiftId = existingDoc.RootElement.GetProperty("id").GetGuid();
        }

        // Start session 1 -> void unpaid invoice (STAFF forbidden -> ADMIN allowed)
        using var s1Res = await adminClient.PostAsJsonAsync("/api/sessions/start", new StartSessionRequestDto { DeviceId = device.Id, CustomerId = customer.Id, CustomerName = customer.Name, DurationMinutes = 30 });
        s1Res.EnsureSuccessStatusCode();
        var s1 = Assert.IsType<GamingSessionDto>(await s1Res.Content.ReadFromJsonAsync<GamingSessionDto>());
        var inv1List = await adminClient.GetFromJsonAsync<System.Text.Json.JsonElement[]>($"/api/billing/invoices?sessionId={s1.Id}");
        var inv1Id = inv1List![0].GetProperty("id").GetGuid();

        using var staffVoid = await staffClient.PostAsJsonAsync($"/api/billing/invoices/{inv1Id}/void", new { reason = "Unauthorized" });
        Assert.Equal(HttpStatusCode.Forbidden, staffVoid.StatusCode);

        using var adminVoid = await adminClient.PostAsJsonAsync($"/api/billing/invoices/{inv1Id}/void", new { reason = "Created on wrong station" });
        adminVoid.EnsureSuccessStatusCode();
        var voidedJson = await adminVoid.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("CANCELLED", voidedJson.GetProperty("invoiceStatus").GetString());

        using var dupVoid = await adminClient.PostAsJsonAsync($"/api/billing/invoices/{inv1Id}/void", new { reason = "Duplicate" });
        Assert.Equal(HttpStatusCode.Conflict, dupVoid.StatusCode);

        // End session 1 & start session 2 for concurrent cash confirmation + refund checks
        await PostSessionAsync(adminClient, $"/api/sessions/{s1.Id}/end");
        using var s2Res = await adminClient.PostAsJsonAsync("/api/sessions/start", new StartSessionRequestDto { DeviceId = device.Id, CustomerId = customer.Id, CustomerName = customer.Name, DurationMinutes = 60 });
        s2Res.EnsureSuccessStatusCode();
        var s2 = Assert.IsType<GamingSessionDto>(await s2Res.Content.ReadFromJsonAsync<GamingSessionDto>());
        var inv2List = await adminClient.GetFromJsonAsync<System.Text.Json.JsonElement[]>($"/api/billing/invoices?sessionId={s2.Id}");
        var inv2Id = inv2List![0].GetProperty("id").GetGuid();
        var inv2Total = inv2List[0].GetProperty("totalAmount").GetDecimal();

        // Concurrent full payments with DIFFERENT keys: exactly one must win and invoice balance stays >= 0
        using var c1 = factory.CreateClient();
        using var c2 = factory.CreateClient();
        c1.DefaultRequestHeaders.Authorization = adminClient.DefaultRequestHeaders.Authorization;
        c2.DefaultRequestHeaders.Authorization = adminClient.DefaultRequestHeaders.Authorization;
        var results = await Task.WhenAll(
            c1.PostAsJsonAsync($"/api/billing/invoices/{inv2Id}/cash-confirmations", new { amount = inv2Total, idempotencyKey = Guid.NewGuid().ToString("N"), allowPartial = false }),
            c2.PostAsJsonAsync($"/api/billing/invoices/{inv2Id}/cash-confirmations", new { amount = inv2Total, idempotencyKey = Guid.NewGuid().ToString("N"), allowPartial = false }));
        Assert.Equal(1, results.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));

        var paidDetail = await adminClient.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/billing/invoices/{inv2Id}");
        Assert.Equal(inv2Total, paidDetail.GetProperty("paidAmount").GetDecimal());
        Assert.Equal(0m, paidDetail.GetProperty("remainingBalance").GetDecimal());

        // STAFF cannot refund -> ADMIN refunds with reason -> duplicate refund blocked
        using var staffRefund = await staffClient.PostAsJsonAsync($"/api/billing/invoices/{inv2Id}/cash-refunds", new { amount = inv2Total, idempotencyKey = Guid.NewGuid().ToString("N"), reason = "No access" });
        Assert.Equal(HttpStatusCode.Forbidden, staffRefund.StatusCode);

        using var adminRefund = await adminClient.PostAsJsonAsync($"/api/billing/invoices/{inv2Id}/cash-refunds", new { amount = inv2Total, idempotencyKey = Guid.NewGuid().ToString("N"), reason = "Customer left early" });
        adminRefund.EnsureSuccessStatusCode();

        using var dupRefund = await adminClient.PostAsJsonAsync($"/api/billing/invoices/{inv2Id}/cash-refunds", new { amount = inv2Total, idempotencyKey = Guid.NewGuid().ToString("N"), reason = "Dup" });
        Assert.Equal(HttpStatusCode.Conflict, dupRefund.StatusCode);

        var recon = await adminClient.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/cash-drawer/reconciliation");
        Assert.True(recon.GetProperty("totalCashReceived").GetDecimal() >= inv2Total);
        Assert.True(recon.GetProperty("totalCashRefunded").GetDecimal() >= inv2Total);

        // STAFF cannot record cash drawer adjustments -> ADMIN adjusts -> Close + duplicate close blocked with 409
        using var staffMove = await staffClient.PostAsJsonAsync($"/api/cash-drawer/shifts/{shiftId}/movements", new { movementType = "ADDITION", amount = 50m, reason = "Unauthorized" });
        Assert.Equal(HttpStatusCode.Forbidden, staffMove.StatusCode);

        using var adminMove = await adminClient.PostAsJsonAsync($"/api/cash-drawer/shifts/{shiftId}/movements", new { movementType = "ADDITION", amount = 50m, reason = "Float top-up" });
        adminMove.EnsureSuccessStatusCode();

        var expectedClosing = (await adminClient.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/cash-drawer/reconciliation"))
            .GetProperty("activeShift").GetProperty("expectedClosingCash").GetDecimal();
        using var closeRes = await adminClient.PostAsJsonAsync($"/api/cash-drawer/shifts/{shiftId}/close", new { actualClosingCash = expectedClosing, notes = "E2E reconciled close" });
        closeRes.EnsureSuccessStatusCode();
        var closedJson = await closeRes.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("CLOSED", closedJson.GetProperty("status").GetString());
        Assert.Equal(0m, closedJson.GetProperty("discrepancy").GetDecimal());

        using var dupClose = await adminClient.PostAsJsonAsync($"/api/cash-drawer/shifts/{shiftId}/close", new { actualClosingCash = expectedClosing, notes = "Duplicate close" });
        Assert.Equal(HttpStatusCode.Conflict, dupClose.StatusCode);
    }

    private static async Task<GamingSessionDto> PostSessionAsync(HttpClient client, string path)
    {
        using var response = await client.PostAsync(path, null);
        response.EnsureSuccessStatusCode();
        return Assert.IsType<GamingSessionDto>(await response.Content.ReadFromJsonAsync<GamingSessionDto>());
    }
}
