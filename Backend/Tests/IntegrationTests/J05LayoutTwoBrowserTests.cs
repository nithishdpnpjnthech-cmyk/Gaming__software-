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

namespace GamingCafe.IntegrationTests;

/// <summary>
/// J05 acceptance: two operators, each in their own browser (HTTP client and user),
/// edit the same floor layout through the layout APIs. One browser's saved edits are
/// visible to the other; stale and simultaneous edits are rejected, never silently merged.
/// </summary>
public sealed class J05LayoutTwoBrowserTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Path = "/api/layouts";

    [Fact]
    public async Task EditInOneBrowserIsSeenInAnotherAndConflictsAreReported()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var ct = limit.Token;
        var jwt = factory.Services.GetRequiredService<IJwtTokenService>();
        User managerA, managerB, cashier;
        var pc1 = new Device { DeviceCode = $"J05-A-{Guid.NewGuid():N}"[..20], DisplayName = "J05 PC 1", RegistrationStatus = "APPROVED" };
        var pc2 = new Device { DeviceCode = $"J05-B-{Guid.NewGuid():N}"[..20], DisplayName = "J05 PC 2", RegistrationStatus = "APPROVED" };
        var pending = new Device { DeviceCode = $"J05-P-{Guid.NewGuid():N}"[..20], DisplayName = "J05 pending PC", RegistrationStatus = "PENDING" };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            managerA = await IntegrationTestUser.CreateAsync(db, ct);
            managerB = await IntegrationTestUser.CreateAsync(db, "SUPER_ADMIN", ct);
            cashier = await IntegrationTestUser.CreateAsync(db, "STAFF", ct);
            db.Devices.AddRange(pc1, pc2, pending);
            await db.SaveChangesAsync(ct);
        }

        using var browserA = Browser(jwt.GenerateUserToken(managerA, ["ADMIN"], []));
        using var browserB = Browser(jwt.GenerateUserToken(managerB, ["SUPER_ADMIN"], []));
        using var cashierBrowser = Browser(jwt.GenerateUserToken(cashier, ["STAFF"], []));
        using var anonymous = factory.CreateClient();

        // Browser A builds the floor: a layout, two stations and one mapped PC.
        var layout = await CreatedId(await browserA.PostAsJsonAsync(Path, new { name = $"J05 floor {Guid.NewGuid():N}" }, ct), ct);
        var seat1 = await CreatedId(await browserA.PostAsJsonAsync($"{Path}/{layout}/stations",
            Station("Seat 1", 0, 0, await Revision(browserA, layout, ct)), ct), ct);
        var seat2 = await CreatedId(await browserA.PostAsJsonAsync($"{Path}/{layout}/stations",
            Station("Seat 2", 20, 0, await Revision(browserA, layout, ct)), ct), ct);
        Assert.Equal(HttpStatusCode.NoContent, (await browserA.PutAsJsonAsync($"{Path}/{layout}/stations/{seat1}/device",
            new { deviceId = pc1.Id, revision = await Revision(browserA, layout, ct) }, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browserA.PutAsJsonAsync($"{Path}/{layout}/stations/{seat2}",
            Station("Seat 2", 40, 15, await Revision(browserA, layout, ct)), ct)).StatusCode);

        // Browser B (another user, nothing cached) fetches and sees exactly what A saved.
        var seenByB = await Get(browserB, layout, ct);
        Assert.Equal(5, seenByB.GetProperty("revision").GetInt64());
        var b1 = StationById(seenByB, seat1);
        var b2 = StationById(seenByB, seat2);
        Assert.Equal("Seat 1", b1.GetProperty("name").GetString());
        Assert.Equal(pc1.Id, b1.GetProperty("deviceId").GetGuid());
        Assert.Equal(pc1.DeviceCode, b1.GetProperty("deviceCode").GetString());
        Assert.Equal(40m, b2.GetProperty("x").GetDecimal());
        Assert.Equal(15m, b2.GetProperty("y").GetDecimal());
        Assert.Equal(JsonValueKind.Null, b2.GetProperty("deviceId").ValueKind);

        // Authorization: a cashier may view the floor but not change it; anonymous may do neither.
        Assert.Equal(HttpStatusCode.OK, (await cashierBrowser.GetAsync($"{Path}/{layout}", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cashierBrowser.PutAsJsonAsync($"{Path}/{layout}/stations/{seat2}",
            Station("Seat 2", 60, 15, 5), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cashierBrowser.PutAsJsonAsync($"{Path}/{layout}/stations/{seat2}/device",
            new { deviceId = pc2.Id, revision = 5 }, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Path}/{layout}", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync($"{Path}/{layout}/stations",
            Station("Seat 3", 80, 0, 5), ct)).StatusCode);

        // Duplicate IDs: the same PC on a second station, a second "Seat 1", a PC that is not approved.
        await AssertConflict(await browserB.PutAsJsonAsync($"{Path}/{layout}/stations/{seat2}/device",
            new { deviceId = pc1.Id, revision = 5 }, ct), "DEVICE_MAPPED_ELSEWHERE", ct);
        await AssertConflict(await browserB.PutAsJsonAsync($"{Path}/{layout}/stations/{seat2}",
            Station("seat 1", 40, 15, 5), ct), "DUPLICATE_STATION_NAME", ct);
        await AssertConflict(await browserB.PutAsJsonAsync($"{Path}/{layout}/stations/{seat2}/device",
            new { deviceId = pending.Id, revision = 5 }, ct), "DEVICE_NOT_APPROVED", ct);

        // Concurrent edits: both browsers move Seat 2 from the same revision at the same time.
        var race = await Task.WhenAll(
            browserA.PutAsJsonAsync($"{Path}/{layout}/stations/{seat2}", Station("Seat 2", 60, 15, 5), ct),
            browserB.PutAsJsonAsync($"{Path}/{layout}/stations/{seat2}", Station("Seat 2", 40, 40, 5), ct));
        Assert.Single(race, r => r.StatusCode == HttpStatusCode.OK);
        var loser = Assert.Single(race, r => r.StatusCode == HttpStatusCode.Conflict);
        await AssertConflict(loser, "REVISION_CHANGED", ct);
        var winner = race[0].StatusCode == HttpStatusCode.OK
            ? new { browser = browserA, other = browserB, x = 60m, y = 15m }
            : new { browser = browserB, other = browserA, x = 40m, y = 40m };

        // The losing browser's edit was not applied; both browsers see the winner's position.
        foreach (var browser in new[] { browserA, browserB })
        {
            var current = await Get(browser, layout, ct);
            Assert.Equal(6, current.GetProperty("revision").GetInt64());
            Assert.Equal(winner.x, StationById(current, seat2).GetProperty("x").GetDecimal());
            Assert.Equal(winner.y, StationById(current, seat2).GetProperty("y").GetDecimal());
        }

        // A stale browser is told to reload; after reloading its edit is accepted and the other browser sees it.
        await AssertConflict(await winner.other.PutAsJsonAsync($"{Path}/{layout}/stations/{seat2}/device",
            new { deviceId = pc2.Id, revision = 5 }, ct), "REVISION_CHANGED", ct);
        Assert.Equal(HttpStatusCode.NoContent, (await winner.other.PutAsJsonAsync($"{Path}/{layout}/stations/{seat2}/device",
            new { deviceId = pc2.Id, revision = await Revision(winner.other, layout, ct) }, ct)).StatusCode);
        Assert.Equal(pc2.Id, StationById(await Get(winner.browser, layout, ct), seat2).GetProperty("deviceId").GetGuid());

        // The database holds one mapping per PC and one audit entry per accepted edit, by the user who made it.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            Assert.Equal(1, await db.Set<PcStation>().CountAsync(s => s.DeviceId == pc1.Id, ct));
            Assert.Equal(1, await db.Set<PcStation>().CountAsync(s => s.DeviceId == pc2.Id, ct));
            var audit = await db.AuditLogs.Where(a => a.TargetType == "PcLayout" && a.TargetId == layout).ToListAsync(ct);
            Assert.Equal(7, audit.Count);
            Assert.Contains(audit, a => a.UserId == managerA.Id);
            Assert.Contains(audit, a => a.UserId == managerB.Id);
            Assert.DoesNotContain(audit, a => a.UserId == cashier.Id);
        }
    }

    private HttpClient Browser(string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static object Station(string name, decimal x, decimal y, long revision) =>
        new { name, x, y, width = 10, height = 10, revision };

    private static async Task<JsonElement> Get(HttpClient browser, Guid layout, CancellationToken ct) =>
        await browser.GetFromJsonAsync<JsonElement>($"{Path}/{layout}", ct);

    private static async Task<long> Revision(HttpClient browser, Guid layout, CancellationToken ct) =>
        (await Get(browser, layout, ct)).GetProperty("revision").GetInt64();

    private static JsonElement StationById(JsonElement layout, Guid id) =>
        layout.GetProperty("stations").EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == id);

    private static async Task AssertConflict(HttpResponseMessage response, string code, CancellationToken ct)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal(code, body.GetProperty("code").GetString());
            Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("message").GetString()));
        }
    }

    private static async Task<Guid> CreatedId(HttpResponseMessage response, CancellationToken ct)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();
        }
    }
}
