using System.Threading.Channels;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace GamingCafe.IntegrationTests;

public sealed class BranchRealtimeIsolationTests
{
    [Fact]
    public async Task AuthenticatedDashboardsReceiveOnlyTheirBranchSnapshotAndEvents()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Development");
            host.ConfigureServices(services => services.RemoveAll<IHostedService>());
        });
        var branches = Enumerable.Range(0, 2).Select(_ => new Branch
        {
            Code = $"RT-{Guid.NewGuid():N}"[..15].ToUpperInvariant(), Name = "Realtime test branch"
        }).ToArray();
        var seededSettings = new List<string>();
        var users = branches.Select(b => new User { BranchId = b.Id, Username = $"rt-{Guid.NewGuid():N}", PasswordHash = "unused" }).ToArray();
        var super = new User { Username = $"rt-super-{Guid.NewGuid():N}", PasswordHash = "unused" };
        var devices = branches.Select(b => new Device { BranchId = b.Id, DeviceCode = $"RT-{Guid.NewGuid():N}"[..15], DisplayName = "Realtime test PC", RegistrationStatus = "APPROVED" }).ToArray();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var expected = Environment.GetEnvironmentVariable("GAMINGCAFE_TEST_TARGET_DATABASE");
            var settings = new NpgsqlConnectionStringBuilder(DatabaseTargetGuard.ValidateIsolatedTestConnection(
                Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"), expected, hasExpectedDatabaseEnvVar: true));
            await DatabaseTargetGuard.AssertConnectedDatabaseAsync(db, expected!, settings.Host, settings.Port, settings.Username, ct);
            db.Branches.AddRange(branches);
            db.Users.AddRange(users.Concat([super]));
            db.Devices.AddRange(devices);
            await db.SaveChangesAsync(ct);

            // Dashboard roles are authoritative from the database, and pricing needs explicit tax settings.
            var adminRole = await db.Roles.SingleAsync(r => r.Code == "ADMIN", ct);
            var superRole = await db.Roles.SingleAsync(r => r.Code == "SUPER_ADMIN", ct);
            db.UserRoles.AddRange(users.Select(u => new UserRole { UserId = u.Id, RoleId = adminRole.Id }));
            db.UserRoles.Add(new UserRole { UserId = super.Id, RoleId = superRole.Id });
            foreach (var (key, value) in new[] { (BillingSettingKeys.TaxPercent, "18"), (BillingSettingKeys.TaxMethod, "\"INCLUSIVE\"") })
                if (!await db.SystemSettings.AnyAsync(x => x.SettingKey == key, ct))
                {
                    db.SystemSettings.Add(new SystemSetting { SettingKey = key, SettingValue = value });
                    seededSettings.Add(key);
                }
            await db.SaveChangesAsync(ct);
            // Role changes advance the stored security revision; tokens must carry the current value.
            var userIds = users.Select(x => x.Id).ToArray();
            var reloaded = (await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToListAsync(ct)).ToDictionary(u => u.Id);
            users = userIds.Select(id => reloaded[id]).ToArray(); // keep users[i] aligned with branches[i]
            super = await db.Users.AsNoTracking().SingleAsync(u => u.Id == super.Id, ct);
        }
        var sessionIds = new List<Guid>();
        try
        {
        for (var i = 0; i < devices.Length; i++)
        {
            using var scope = factory.Services.CreateScope();
            var session = await scope.ServiceProvider.GetRequiredService<IGamingSessionService>().StartSessionAsync(
                new StartSessionRequestDto { DeviceId = devices[i].Id, CustomerName = "Realtime test", DurationMinutes = 60 }, users[i].Id, ct);
            sessionIds.Add(session.Id);
        }

        var jwt = factory.Services.GetRequiredService<IJwtTokenService>();
        HubConnection Connect(User user, string role) => new HubConnectionBuilder()
            .WithUrl("https://localhost/hubs/agent", options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.AccessTokenProvider = () => Task.FromResult<string?>(jwt.GenerateUserToken(user, [role], []));
            }).Build();
        await using var a = Connect(users[0], "ADMIN");
        await using var b = Connect(users[1], "ADMIN");
        await using var all = Connect(super, "SUPER_ADMIN");
        var snapshots = new[] { Channel.CreateUnbounded<List<GamingSessionDto>>(), Channel.CreateUnbounded<List<GamingSessionDto>>(), Channel.CreateUnbounded<List<GamingSessionDto>>() };
        using var l0 = a.On<List<GamingSessionDto>>("ActiveSessionsUpdated", value => snapshots[0].Writer.TryWrite(value));
        using var l1 = b.On<List<GamingSessionDto>>("ActiveSessionsUpdated", value => snapshots[1].Writer.TryWrite(value));
        using var l2 = all.On<List<GamingSessionDto>>("ActiveSessionsUpdated", value => snapshots[2].Writer.TryWrite(value));
        await a.StartAsync(ct); await b.StartAsync(ct); await all.StartAsync(ct);
        var snapshotA = await snapshots[0].Reader.ReadAsync(ct);
        var snapshotB = await snapshots[1].Reader.ReadAsync(ct);
        var snapshotAll = await snapshots[2].Reader.ReadAsync(ct);
        Assert.Contains(snapshotA, s => s.Id == sessionIds[0]);
        Assert.DoesNotContain(snapshotA, s => s.Id == sessionIds[1]);
        Assert.Contains(snapshotB, s => s.Id == sessionIds[1]);
        Assert.DoesNotContain(snapshotB, s => s.Id == sessionIds[0]);
        Assert.Contains(snapshotAll, s => s.Id == sessionIds[0]);
        Assert.Contains(snapshotAll, s => s.Id == sessionIds[1]);

        var events = new[] { Channel.CreateUnbounded<string>(), Channel.CreateUnbounded<string>(), Channel.CreateUnbounded<string>() };
        using var e0 = a.On<string>("TestBranchEvent", value => events[0].Writer.TryWrite(value));
        using var e1 = b.On<string>("TestBranchEvent", value => events[1].Writer.TryWrite(value));
        using var e2 = all.On<string>("TestBranchEvent", value => events[2].Writer.TryWrite(value));
        var hub = factory.Services.GetRequiredService<IHubContext<AgentHub>>();
        await hub.Clients.Groups(["AdminDashboard", $"AdminBranch:{branches[0].Id:D}"]).SendAsync("TestBranchEvent", "branch-a", ct);
        Assert.Equal("branch-a", await events[0].Reader.ReadAsync(ct));
        Assert.Equal("branch-a", await events[2].Reader.ReadAsync(ct));
        await hub.Clients.Groups(["AdminDashboard", $"AdminBranch:{branches[1].Id:D}"]).SendAsync("TestBranchEvent", "branch-b", ct);
        Assert.Equal("branch-b", await events[1].Reader.ReadAsync(ct));
        Assert.Equal("branch-b", await events[2].Reader.ReadAsync(ct));
        // A second event to A acts as an ordering barrier: a leaked B event
        // would be read before this marker on the same connection.
        await hub.Clients.Groups(["AdminDashboard", $"AdminBranch:{branches[0].Id:D}"]).SendAsync("TestBranchEvent", "barrier", ct);
        Assert.Equal("barrier", await events[0].Reader.ReadAsync(ct));
        }
        finally
        {
            for (var i = 0; i < sessionIds.Count; i++)
            {
                using var scope = factory.Services.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IGamingSessionService>()
                    .CancelSessionAsync(sessionIds[i], users[i].Id, ct: CancellationToken.None);
            }
            using var cleanup = factory.Services.CreateScope();
            var cleanupDb = cleanup.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            cleanupDb.SystemSettings.RemoveRange(await cleanupDb.SystemSettings.Where(x => seededSettings.Contains(x.SettingKey)).ToListAsync());
            await cleanupDb.SaveChangesAsync();
        }
    }
}
