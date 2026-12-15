using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GamingCafe.IntegrationTests;

public sealed class K01LayoutTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task AssignmentsAreUniquePersistedMovableAndRevocationAware()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var ct = limit.Token;
        using var admin = factory.CreateClient();
        using var staff = factory.CreateClient();
        using var anonymous = factory.CreateClient();
        var jwt = factory.Services.GetRequiredService<IJwtTokenService>();
        using var actorScope = factory.Services.CreateScope();
        var actorDb = actorScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var actor = await IntegrationTestUser.CreateAsync(actorDb, "ADMIN", ct);
        var staffActor = await IntegrationTestUser.CreateAsync(actorDb, "STAFF", ct);
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateUserToken(actor, ["ADMIN"], []));
        staff.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateUserToken(staffActor, ["STAFF"], []));
        var device = new Device { DeviceCode = $"LAYOUT-{Guid.NewGuid():N}", DisplayName = "Layout station", RegistrationStatus = "APPROVED" };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            db.Devices.Add(device);
            await db.SaveChangesAsync(ct);
        }

        const string path = "/api/layouts";
        var create = new { name = $"K01-{Guid.NewGuid():N}" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync(path, create, ct)).StatusCode);
        var first = await GetCreatedId(await admin.PostAsJsonAsync(path, create, ct), ct);
        var second = await GetCreatedId(await admin.PostAsJsonAsync(path, create, ct), ct);
        Assert.Equal(2, await actorDb.AuditLogs.CountAsync(log =>
            log.UserId == actor.Id && log.TargetType == "PcLayout" &&
            (log.TargetId == first || log.TargetId == second), ct));
        var a = await AddStation(first, 1);
        var b = await AddStation(second, 1);
        var overlap = await admin.PostAsJsonAsync($"{path}/{first}/stations",
            new { name = "Overlap", x = 2, y = 3, width = 10, height = 10, revision = 2 }, ct);
        Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);
        Assert.Equal("STATION_OVERLAP", (await overlap.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("code").GetString());
        var duplicate = await admin.PostAsJsonAsync($"{path}/{first}/stations",
            new { name = "PC-1", x = 1, y = 2, width = 10, height = 10, revision = 2 }, ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("DUPLICATE_STATION_NAME", (await duplicate.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("code").GetString());
        var stale = await admin.PostAsJsonAsync($"{path}/{first}/stations",
            new { name = "Stale", x = 50, y = 50, width = 10, height = 10, revision = 1 }, ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("REVISION_CHANGED", (await stale.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("code").GetString());

        var firstPath = $"{path}/{first}/stations/{a}/device";
        var secondPath = $"{path}/{second}/stations/{b}/device";
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PutAsJsonAsync(firstPath,
            new { deviceId = device.Id, revision = 2 }, ct)).StatusCode);
        var results = await Task.WhenAll(admin.PutAsJsonAsync(firstPath, new { deviceId = device.Id, revision = 2 }, ct),
            admin.PutAsJsonAsync(secondPath, new { deviceId = device.Id, revision = 2 }, ct));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.NoContent);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);

        var firstWon = results[0].StatusCode == HttpStatusCode.NoContent;
        var assigned = firstWon ? a : b;
        var targetLayout = firstWon ? second : first;
        var targetStation = firstWon ? b : a;
        var targetPath = firstWon ? secondPath : firstPath;
        // A direct write also hits the PostgreSQL unique index.
        using (var directScope = factory.Services.CreateScope())
        {
            var db = directScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var station = await db.Set<PcStation>().SingleAsync(s => s.Id == targetStation, ct);
            station.DeviceId = device.Id;
            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(ct));
            Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(ex.InnerException).SqlState);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync(targetPath,
            new { deviceId = device.Id, revision = 2, sourceStationId = assigned }, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"{path}/{targetLayout}/stations/{targetStation}",
            new { name = "PC-2", x = 3, y = 4, width = 12, height = 10, revision = 3 }, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync($"{path}/{targetLayout}", ct)).StatusCode);
        using var restarted = new WebApplicationFactory<Program>();
        using var afterRestart = restarted.CreateClient();
        afterRestart.DefaultRequestHeaders.Authorization = admin.DefaultRequestHeaders.Authorization;
        var moved = await afterRestart.GetFromJsonAsync<JsonElement>($"{path}/{targetLayout}/status", ct);
        var persisted = moved.GetProperty("stations")[0];
        Assert.Equal(device.Id, persisted.GetProperty("deviceId").GetGuid());
        Assert.False(persisted.GetProperty("isOnline").GetBoolean());
        Assert.Equal(12, persisted.GetProperty("width").GetDecimal());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{path}/{targetLayout}/stations/{targetStation}?revision=4", ct)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/devices/approvals/{device.Id}/revoke", null, ct)).StatusCode);
        var revoked = (await admin.GetFromJsonAsync<JsonElement>($"{path}/{targetLayout}/status", ct)).GetProperty("stations")[0];
        Assert.Equal("REVOKED", revoked.GetProperty("registrationStatus").GetString());
        Assert.Equal(device.Id, revoked.GetProperty("deviceId").GetGuid());
        Assert.False(revoked.GetProperty("available").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{targetPath}?revision=4", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync(targetPath,
            new { deviceId = device.Id, revision = 5 }, ct)).StatusCode);

        // Verify rename, available-devices, invalid device 404, device JWT 403, station delete, layout delete, and outbox event.
        // Active approved device JWT must be rejected with 403 Forbidden; revoked device JWT returns 401 Unauthorized.
        var activeDevice = new Device { DeviceCode = $"LAYOUT-DEV-{Guid.NewGuid():N}", DisplayName = "Active layout probe", RegistrationStatus = "APPROVED" };
        var activeThumb = $"{Guid.NewGuid():N}{Guid.NewGuid():N}".ToUpperInvariant();
        activeDevice.Credentials.Add(new DeviceCredential { CertificateThumbprint = activeThumb, CredentialStatus = "ACTIVE" });
        using (var devScope = factory.Services.CreateScope())
        {
            var db = devScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            db.Devices.Add(activeDevice);
            await db.SaveChangesAsync(ct);
        }
        var activeDeviceClient = factory.CreateClient();
        activeDeviceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            jwt.GenerateDeviceToken(activeDevice, activeThumb));
        Assert.Equal(HttpStatusCode.Forbidden, (await activeDeviceClient.GetAsync(path, ct)).StatusCode);

        var revokedDeviceClient = factory.CreateClient();
        revokedDeviceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            jwt.GenerateDeviceToken(device, $"{Guid.NewGuid():N}{Guid.NewGuid():N}".ToUpperInvariant()));
        Assert.Equal(HttpStatusCode.Unauthorized, (await revokedDeviceClient.GetAsync(path, ct)).StatusCode);

        var available = await admin.GetFromJsonAsync<JsonElement>($"{path}/{targetLayout}/available-devices", ct);
        Assert.DoesNotContain(available.EnumerateArray(), d => d.GetProperty("id").GetGuid() == device.Id);

        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync(targetPath,
            new { deviceId = Guid.NewGuid(), revision = 5 }, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"{path}/{targetLayout}",
            new { name = "Renamed Arena", revision = 5 }, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{path}/{targetLayout}/stations/{targetStation}?revision=6", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{path}/{targetLayout}?revision=7", ct)).StatusCode);

        using (var outboxScope = factory.Services.CreateScope())
        {
            var db = outboxScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            Assert.True(await db.NotificationOutbox.AnyAsync(o =>
                o.EventType == "LAYOUT_CHANGED" && o.MethodName == "LayoutChanged", ct));
        }

        Task<Guid> AddStation(Guid layout, long revision) => AddAsync(layout, revision);
        async Task<Guid> AddAsync(Guid layout, long revision) => await GetCreatedId(await admin.PostAsJsonAsync(
            $"{path}/{layout}/stations", new { name = "PC-1", x = 1, y = 2, width = 10, height = 10, revision }, ct), ct);
    }

    private static async Task<Guid> GetCreatedId(HttpResponseMessage response, CancellationToken ct)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();
        }
    }
}
