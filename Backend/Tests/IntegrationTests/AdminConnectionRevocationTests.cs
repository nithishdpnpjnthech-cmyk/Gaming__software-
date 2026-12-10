using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace GamingCafe.IntegrationTests;

public sealed class AdminConnectionRevocationTests
{
    [Fact]
    public async Task BranchMoveRoleDemotionAndDeactivationCloseExistingDashboardConnections()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = deadline.Token;
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Development");
            host.ConfigureServices(services => services.RemoveAll<IHostedService>());
        });
        var branches = Enumerable.Range(0, 2).Select(_ => new Branch
        {
            Code = $"RV-{Guid.NewGuid():N}"[..15].ToUpperInvariant(), Name = "Revocation test"
        }).ToArray();
        var actor = new User { Username = $"rv-super-{Guid.NewGuid():N}", PasswordHash = "unused" };
        var target = new User { BranchId = branches[0].Id, Username = $"rv-admin-{Guid.NewGuid():N}", PasswordHash = "unused" };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var expected = Environment.GetEnvironmentVariable("GAMINGCAFE_TEST_TARGET_DATABASE");
            var config = new NpgsqlConnectionStringBuilder(DatabaseTargetGuard.ValidateIsolatedTestConnection(
                Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"), expected, hasExpectedDatabaseEnvVar: true));
            await DatabaseTargetGuard.AssertConnectedDatabaseAsync(db, expected!, config.Host, config.Port, config.Username, ct);
            var role = await db.Roles.SingleAsync(r => r.Code == "ADMIN", ct);
            db.Branches.AddRange(branches);
            db.Users.AddRange(actor, target);
            var superRole = await db.Roles.SingleAsync(r => r.Code == "SUPER_ADMIN", ct);
            db.UserRoles.Add(new UserRole { UserId = target.Id, RoleId = role.Id });
            db.UserRoles.Add(new UserRole { UserId = actor.Id, RoleId = superRole.Id });
            await db.SaveChangesAsync(ct);
            // Role changes advance the human security revision; tokens must carry the stored value.
            actor = await db.Users.AsNoTracking().SingleAsync(u => u.Id == actor.Id, ct);
            target = await db.Users.AsNoTracking().SingleAsync(u => u.Id == target.Id, ct);
        }
        var jwt = factory.Services.GetRequiredService<IJwtTokenService>();
        using var http = factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateUserToken(actor, ["SUPER_ADMIN"], []));
        HubConnection Connect(string token) => new HubConnectionBuilder().WithUrl("https://localhost/hubs/agent", options =>
        {
            options.Transports = HttpTransportType.LongPolling;
            options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            options.AccessTokenProvider = () => Task.FromResult<string?>(token);
        }).Build();
        async Task AwaitInitialSnapshot(HubConnection connection)
        {
            var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = connection.On<List<GamingSessionDto>>("ActiveSessionsUpdated", _ => received.TrySetResult());
            await connection.StartAsync(ct);
            await received.Task.WaitAsync(ct);
        }

        var oldToken = jwt.GenerateUserToken(target, ["ADMIN"], []);
        await using var first = Connect(oldToken);
        var firstClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Closed += _ => { firstClosed.TrySetResult(); return Task.CompletedTask; };
        await AwaitInitialSnapshot(first);
        var update = await http.PutAsJsonAsync($"/api/users/{target.Id}", new
        {
            roles = new[] { "ADMIN" }, branchId = branches[1].Id
        }, ct);
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        await firstClosed.Task.WaitAsync(ct);
        await using var stale = Connect(oldToken);
        await Assert.ThrowsAsync<HttpRequestException>(() => stale.StartAsync(ct));

        using (var scope = factory.Services.CreateScope())
            target = await scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == target.Id, ct);
        Assert.Equal(branches[1].Id, target.BranchId);
        var adminToken = jwt.GenerateUserToken(target, ["ADMIN"], []);
        await using var second = Connect(adminToken);
        var secondClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        second.Closed += _ => { secondClosed.TrySetResult(); return Task.CompletedTask; };
        await AwaitInitialSnapshot(second);
        Assert.Equal(HttpStatusCode.OK, (await http.PutAsJsonAsync($"/api/users/{target.Id}", new
        {
            roles = new[] { "STAFF" }
        }, ct)).StatusCode);
        await secondClosed.Task.WaitAsync(ct);
        await using var demoted = Connect(adminToken);
        await Assert.ThrowsAsync<HttpRequestException>(() => demoted.StartAsync(ct));

        using (var scope = factory.Services.CreateScope())
            target = await scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == target.Id, ct);
        await using var third = Connect(jwt.GenerateUserToken(target, ["STAFF"], []));
        var thirdClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        third.Closed += _ => { thirdClosed.TrySetResult(); return Task.CompletedTask; };
        await AwaitInitialSnapshot(third);
        Assert.Equal(HttpStatusCode.OK, (await http.PutAsJsonAsync($"/api/users/{target.Id}/status", false, ct)).StatusCode);
        await thirdClosed.Task.WaitAsync(ct);
    }
}
