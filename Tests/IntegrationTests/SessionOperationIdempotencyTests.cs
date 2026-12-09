using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Moq;
using Npgsql;

namespace GamingCafe.IntegrationTests;

public sealed class SessionOperationIdempotencyTests
{
    private const string TestSigningKey = "Task3_TestSigningKey_OnlyForIsolatedIntegration";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentQueue<string> _signals = new();
    private readonly User _admin = MakeUser();
    private readonly User _other = MakeUser();
    private readonly User _staff = MakeUser();

    [Fact]
    public async Task AllOperationsReplayOriginalResponsesAcrossIndependentAndRecreatedHosts()
    {
        using var first = CreateHost();
        using var independent = CreateHost();
        var (device, secondDevice) = await SeedAsync(first);
        using var client = CreateClient(first, _admin);
        using var parallelClient = CreateClient(independent, _admin);
        var start = StartBody(device);
        var startKey = Key();
        var pauseKey = Key();
        var extendKey = Key();

        var starts = await Task.WhenAll(
            SendAsync(client, "start", startKey, start),
            SendAsync(parallelClient, "start", startKey, start));
        Assert.Equal(starts[0], starts[1]);
        var session = Session(starts[0]);
        var pause = await SendAsync(client, $"{session.Id}/pause", pauseKey);
        Assert.Equal("PAUSED", Session(pause).SessionStatus);
        Assert.Equal(pause, await SendAsync(parallelClient, $"{session.Id}/pause", pauseKey));
        var resumeKey = Key();
        var resume = await SendAsync(client, $"{session.Id}/resume", resumeKey);
        Assert.Equal("ACTIVE", Session(resume).SessionStatus);
        Assert.Equal(resume, await SendAsync(parallelClient, $"{session.Id}/resume", resumeKey));
        Assert.Equal(pause, await SendAsync(parallelClient, $"{session.Id}/pause", pauseKey));

        var extension = new ExtendSessionRequestDto { AdditionalMinutes = 15 };
        var extends = await Task.WhenAll(
            SendAsync(client, $"{session.Id}/extend", extendKey, extension),
            SendAsync(parallelClient, $"{session.Id}/extend", extendKey, extension));
        Assert.Equal(extends[0], extends[1]);
        Assert.Equal(75, Session(extends[0]).AllocatedDurationMinutes);

        // Existing clients may continue using an unkeyed mutation.
        Assert.Equal(80, Session(await SendAsync(client, $"{session.Id}/extend", null,
            new ExtendSessionRequestDto { AdditionalMinutes = 5 })).AllocatedDurationMinutes);
        var endKey = Key();
        var ends = await Task.WhenAll(
            SendAsync(client, $"{session.Id}/end", endKey),
            SendAsync(parallelClient, $"{session.Id}/end?reason=ADMIN_ENDED", endKey));
        var end = ends[0];
        Assert.Equal("COMPLETED", Session(end).SessionStatus);
        Assert.Equal(end, ends[1]);
        Assert.Equal(HttpStatusCode.Conflict,
            (await SendAsync(parallelClient, $"{session.Id}/end?reason=OTHER", endKey)).Status);

        var cancelSession = Session(await SendAsync(client, "start", null, StartBody(secondDevice)));
        var cancelKey = Key();
        var cancel = await SendAsync(client, $"{cancelSession.Id}/cancel", cancelKey);
        Assert.Equal("CANCELLED", Session(cancel).SessionStatus);
        Assert.Equal(cancel, await SendAsync(parallelClient, $"{cancelSession.Id}/cancel", cancelKey));

        // Discard the original host and retry from a fresh host. This also models
        // a client losing the response after the database commit.
        await first.DisposeAsync();
        using var restarted = CreateHost();
        using var retry = CreateClient(restarted, _admin);
        Assert.Equal(starts[0], await SendAsync(retry, "start", startKey, start));
        Assert.Equal(extends[0], await SendAsync(retry, $"{session.Id}/extend", extendKey, extension));
        Assert.Equal(end, await SendAsync(retry, $"{session.Id}/end", endKey));
        Assert.Equal(cancel, await SendAsync(retry, $"{cancelSession.Id}/cancel", cancelKey));

        using var scope = restarted.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        Assert.Equal(1, await db.GamingSessions.CountAsync(x => x.DeviceId == device));
        Assert.Equal(80, (await db.GamingSessions.FindAsync(session.Id))!.AllocatedDurationMinutes);
        Assert.Equal(3, await db.SessionInvoices.CountAsync(x => x.SessionId == session.Id));
        var finalization = await db.Set<SessionInvoiceFinalization>().SingleAsync(x => x.SessionId == session.Id);
        Assert.Equal(await db.SessionInvoices.Where(x => x.SessionId == session.Id).OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync(),
            finalization.InvoiceIds);
        Assert.Equal("CANCELLED", (await db.Set<SessionInvoiceFinalization>().SingleAsync(x => x.SessionId == cancelSession.Id)).TerminalStatus);
        Assert.Equal(2, await db.SessionEvents.CountAsync(x => x.SessionId == session.Id && x.EventType == "EXTENSION_APPROVED"));
        Assert.Equal(2, await db.AuditLogs.CountAsync(x => x.TargetId == session.Id && x.Action == "SESSION_EXTENDED"));
        Assert.Equal(6, await db.AuditLogs.CountAsync(x => x.TargetId == session.Id && x.TargetType == "GamingSession"));
        Assert.Equal(7, await db.SessionEvents.CountAsync(x => x.SessionId == session.Id));
        Assert.Equal(4, await db.DeviceCommands.CountAsync(x => x.DeviceId == device));
        Assert.Equal(2, await db.DeviceCommands.CountAsync(x => x.DeviceId == secondDevice));
        Assert.Equal(6, await db.Set<SessionOperation>().CountAsync(x => x.CallerId == _admin.Id));
        Assert.Equal(2, _signals.Count(x => x == "SessionStarted"));
        Assert.Single(_signals, x => x == "SessionPaused");
        Assert.Single(_signals, x => x == "SessionResumed");
        Assert.Single(_signals, x => x == "SessionEnded");
    }

    [Fact]
    public async Task LostResponseBodyReplaysTheCommittedPayload()
    {
        using var factory = CreateHost();
        var (device, _) = await SeedAsync(factory);
        using var client = CreateClient(factory, _admin);
        var key = Key();
        var body = StartBody(device);
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/api/sessions/start"))
        {
            request.Headers.Add("Idempotency-Key", key);
            request.Content = JsonContent.Create(body);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using var restarted = CreateHost();
        using var retry = CreateClient(restarted, _admin);
        using var scope = restarted.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var committed = await db.Set<SessionOperation>().SingleAsync(x => x.CallerId == _admin.Id && x.Key == key);
        var replayed = await SendAsync(retry, "start", key, body);
        Assert.Equal(new Response((HttpStatusCode)committed.StatusCode, committed.ResponseBody), replayed);
        Assert.Equal(1, await db.GamingSessions.CountAsync(x => x.DeviceId == device));
        Assert.Single(_signals, x => x == "SessionStarted");
    }

    [Fact]
    public async Task ConflictsAndAuthorizationAreEnforcedBeforeReplay()
    {
        using var factory = CreateHost();
        var (device, secondDevice) = await SeedAsync(factory);
        using var admin = CreateClient(factory, _admin);
        using var other = CreateClient(factory, _other);
        using var staff = CreateClient(factory, _staff, "STAFF");
        using var anonymous = factory.CreateClient();
        var body = StartBody(device);
        var key = Key();
        foreach (var invalid in new[] { "bad,key", "has space", new string('a', 129) })
            Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(admin, "start", invalid, body)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(admin, "start", key, body, extraKey: Key())).Status);
        var started = Session(await SendAsync(admin, "start", key, body));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(anonymous, "start", key, body)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(staff, "start", key, body)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(other, "start", key, body)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(admin, "start", key, StartBody(secondDevice))).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(admin, "start", key,
            new StartSessionRequestDto { DeviceId = device, CustomerName = "Different", DurationMinutes = 60 })).Status);
        var otherSession = Session(await SendAsync(other, "start", key, StartBody(secondDevice)));
        var pauseKey = Key();
        Session(await SendAsync(admin, $"{started.Id}/pause", pauseKey));
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(admin, $"{otherSession.Id}/pause", pauseKey)).Status);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        Assert.Equal(2, await db.Set<SessionOperation>().CountAsync(x => x.Key == key));
        Assert.Equal(1, await db.Set<SessionOperation>().CountAsync(x => x.Key == pauseKey));
        Assert.Equal("ACTIVE", (await db.GamingSessions.FindAsync(otherSession.Id))!.SessionStatus);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConflictingConcurrentStartsHaveOneWinner(bool sharedKey)
    {
        using var factory = CreateHost();
        using var independent = CreateHost();
        var (device, _) = await SeedAsync(factory);
        using var first = CreateClient(factory, _admin);
        using var second = CreateClient(independent, _admin);
        var key = Key();
        var body = StartBody(device);
        var different = StartBody(device);
        different.DurationMinutes++;
        var results = await Task.WhenAll(
            SendAsync(first, "start", key, body),
            SendAsync(second, "start", sharedKey ? key : Key(), different));
        Assert.Single(results, x => x.Status == HttpStatusCode.OK);
        Assert.Single(results, x => x.Status == HttpStatusCode.Conflict);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var session = await db.GamingSessions.SingleAsync(x => x.DeviceId == device);
        Assert.Equal(1, await db.Set<SessionOperation>().CountAsync(x => x.CallerId == _admin.Id));
        Assert.Equal(1, await db.SessionInvoices.CountAsync(x => x.SessionId == session.Id));
        Assert.Equal(2, await db.SessionEvents.CountAsync(x => x.SessionId == session.Id));
        Assert.Equal(1, await db.AuditLogs.CountAsync(x => x.TargetId == session.Id));
        Assert.Single(_signals, x => x == "SessionStarted");
    }

    [Fact]
    public async Task CommitFailureRollsBackStartAndExtensionAndAllowsRetry()
    {
        using var factory = CreateHost();
        var (device, _) = await SeedAsync(factory);
        using var client = CreateClient(factory, _admin);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        const string startKey = "task3-force-start-failure";
        const string extendKey = "task3-force-extend-failure";
        const string endKey = "task6-force-end-failure";
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION abort_task3_test() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              IF NEW.idempotency_key IN ('task3-force-start-failure', 'task3-force-extend-failure', 'task6-force-end-failure') THEN
                RAISE EXCEPTION 'Task 3 synthetic deferred commit failure';
              END IF;
              RETURN NEW;
            END $$;
            CREATE CONSTRAINT TRIGGER abort_task3_test AFTER INSERT ON session_operations
              DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION abort_task3_test();
            """);
        GamingSessionDto session;
        try
        {
            Assert.Equal(HttpStatusCode.InternalServerError, (await SendAsync(client, "start", startKey, StartBody(device))).Status);
            Assert.False(await db.GamingSessions.AnyAsync(x => x.DeviceId == device));
            Assert.False(await db.SessionEvents.AnyAsync(x => x.DeviceId == device));
            Assert.False(await db.AuditLogs.AnyAsync(x => x.UserId == _admin.Id));
            Assert.False(await db.DeviceCommands.AnyAsync(x => x.DeviceId == device));
            Assert.Empty(_signals);

            session = Session(await SendAsync(client, "start", null, StartBody(device)));
            Assert.Equal(HttpStatusCode.InternalServerError, (await SendAsync(client, $"{session.Id}/extend", extendKey,
                new ExtendSessionRequestDto { AdditionalMinutes = 20 })).Status);
            Assert.Equal(60, (await db.GamingSessions.AsNoTracking().SingleAsync(x => x.Id == session.Id)).AllocatedDurationMinutes);
            Assert.Equal(1, await db.SessionInvoices.CountAsync(x => x.SessionId == session.Id));
            Assert.Equal(2, await db.SessionEvents.CountAsync(x => x.SessionId == session.Id));
            Assert.Equal(1, await db.AuditLogs.CountAsync(x => x.TargetId == session.Id));
            Assert.Equal(HttpStatusCode.InternalServerError, (await SendAsync(client, $"{session.Id}/end", endKey)).Status);
            Assert.Equal("ACTIVE", await db.GamingSessions.Where(x => x.Id == session.Id).Select(x => x.SessionStatus).SingleAsync());
            Assert.False(await db.Set<SessionInvoiceFinalization>().AnyAsync(x => x.SessionId == session.Id));
            Assert.False(await db.DeviceCommands.AnyAsync(x => x.CompletionSessionId == session.Id));
            Assert.Equal(0, await db.Set<SessionOperation>().CountAsync(x => x.CallerId == _admin.Id));
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER abort_task3_test ON session_operations; DROP FUNCTION abort_task3_test();");
        }

        Assert.Equal(80, Session(await SendAsync(client, $"{session.Id}/extend", extendKey,
            new ExtendSessionRequestDto { AdditionalMinutes = 20 })).AllocatedDurationMinutes);
        Assert.Equal(2, await db.SessionInvoices.CountAsync(x => x.SessionId == session.Id));
        var end = await SendAsync(client, $"{session.Id}/end", endKey);
        Session(end);
        Assert.Equal(end, await SendAsync(client, $"{session.Id}/end", endKey));
        Assert.Single(await db.Set<SessionInvoiceFinalization>().Where(x => x.SessionId == session.Id).ToListAsync());
        Session(await SendAsync(client, "start", startKey, StartBody(device)));
        Assert.Equal(3, await db.Set<SessionOperation>().CountAsync(x => x.CallerId == _admin.Id));
    }

    private WebApplicationFactory<Program> CreateHost()
    {
        var group = new Mock<IClientProxy>();
        group.Setup(x => x.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
            .Callback<string, object?[], CancellationToken>((name, _, _) => _signals.Enqueue(name))
            .Returns(Task.CompletedTask);
        var clients = new Mock<IHubClients>();
        clients.Setup(x => x.Group(It.IsAny<string>())).Returns(group.Object);
        var hub = new Mock<IHubContext<AgentHub>>();
        hub.SetupGet(x => x.Clients).Returns(clients.Object);

        return new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Development");
            host.UseSetting("Jwt:SecretKey", TestSigningKey);
            host.ConfigureServices(services =>
            {
                services.RemoveAll<IHostedService>();
                services.AddSingleton(hub.Object);
            });
        });
    }

    private HttpClient CreateClient(WebApplicationFactory<Program> factory, User user, string role = "ADMIN")
    {
        var client = factory.CreateClient();
        var jwt = factory.Services.GetRequiredService<IJwtTokenService>();
        client.DefaultRequestHeaders.Authorization = new("Bearer", jwt.GenerateUserToken(user, [role], []));
        return client;
    }

    private async Task<(Guid, Guid)> SeedAsync(WebApplicationFactory<Program> factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var expected = Environment.GetEnvironmentVariable("GAMINGCAFE_TEST_TARGET_DATABASE");
        var configuration = new NpgsqlConnectionStringBuilder(DatabaseTargetGuard.ValidateIsolatedTestConnection(
            Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"), expected, hasExpectedDatabaseEnvVar: true));
        await DatabaseTargetGuard.AssertConnectedDatabaseAsync(db, expected!, configuration.Host, configuration.Port, configuration.Username);
        var devices = Enumerable.Range(0, 2).Select(_ => new Device
        {
            DeviceCode = $"T3-{Guid.NewGuid():N}"[..18], DisplayName = "Task 3 PC", RegistrationStatus = "APPROVED"
        }).ToArray();
        db.Devices.AddRange(devices);
        db.Users.AddRange(_admin, _other, _staff);
        await db.SaveChangesAsync();
        await IntegrationTestUser.AttachRoleAsync(db, _admin, "ADMIN");
        await IntegrationTestUser.AttachRoleAsync(db, _other, "ADMIN");
        await IntegrationTestUser.AttachRoleAsync(db, _staff, "STAFF");
        var settings = scope.ServiceProvider.GetRequiredService<ISystemSettingsRepository>();
        await settings.SetSettingValueAsync("billing.tax_percent", "18");
        await settings.SetSettingValueAsync("billing.tax_method", "\"INCLUSIVE\"");
        return (devices[0].Id, devices[1].Id);
    }

    private static async Task<Response> SendAsync(HttpClient client, string path, string? key, object? body = null,
        string? extraKey = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/sessions/" + path);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        if (key is not null)
            request.Headers.TryAddWithoutValidation("Idempotency-Key", extraKey is null ? [key] : [key, extraKey]);
        using var response = await client.SendAsync(request);
        return new(response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static GamingSessionDto Session(Response response)
    {
        Assert.True(response.Status == HttpStatusCode.OK, $"Expected 200. Got {response.Status}: {response.Body}");
        return JsonSerializer.Deserialize<GamingSessionDto>(response.Body, Json)!;
    }

    private static User MakeUser() => new() { Username = $"task3-{Guid.NewGuid():N}", PasswordHash = "unused" };
    private static string Key() => $"task3-{Guid.NewGuid():N}";
    private static StartSessionRequestDto StartBody(Guid device) =>
        new() { DeviceId = device, CustomerName = "Task 3 test", DurationMinutes = 60 };

    private sealed record Response(HttpStatusCode Status, string Body);
}
