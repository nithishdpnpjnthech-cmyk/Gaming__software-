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

    private static async Task<GamingSessionDto> PostSessionAsync(HttpClient client, string path)
    {
        using var response = await client.PostAsync(path, null);
        response.EnsureSuccessStatusCode();
        return Assert.IsType<GamingSessionDto>(await response.Content.ReadFromJsonAsync<GamingSessionDto>());
    }
}
