using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GamingCafe.IntegrationTests;

public class K01DeviceLifecycleTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task RegistrationHeartbeatTimeoutAndRevocationUsePersistedState()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var ct = deadline.Token;
        using var admin = factory.CreateClient();
        using var anonymous = factory.CreateClient();
        using var staff = factory.CreateClient();
        using var deviceClient = factory.CreateClient();
        var jwt = factory.Services.GetRequiredService<IJwtTokenService>();
        User user;
        User staffUser;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            Assert.True(db.Database.IsNpgsql());
            user = await IntegrationTestUser.CreateAsync(db, "ADMIN", ct);
            staffUser = await IntegrationTestUser.CreateAsync(db, "STAFF", ct);
        }

        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/health/ready", ct)).StatusCode);
        var adminToken = jwt.GenerateUserToken(user, ["ADMIN"], []);
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        staff.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            jwt.GenerateUserToken(staffUser, ["STAFF"], []));
        var request = new DeviceRegistrationRequestDto
        {
            DeviceCode = $"K01-{Guid.NewGuid():N}",
            DisplayName = "Disposable K01 station",
            CertificateThumbprint = $"{Guid.NewGuid():N}{Guid.NewGuid():N}".ToUpperInvariant(),
            NetworkInterfaces = [new()
            {
                MacAddress = "00:11:22:33:44:56",
                IpAddress = "192.168.1.50",
                SubnetCidr = "192.168.1.50/24",
                IsPrimary = true
            }]
        };
        var registrations = await Task.WhenAll(
            anonymous.PostAsJsonAsync("/api/devices/register", request, ct),
            anonymous.PostAsJsonAsync("/api/devices/register", request, ct));
        var registered = await registrations[0].Content.ReadFromJsonAsync<DeviceRegistrationResponseDto>(ct);
        var repeated = await registrations[1].Content.ReadFromJsonAsync<DeviceRegistrationResponseDto>(ct);
        Assert.All(registrations, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.NotNull(registered);
        Assert.Equal(registered.BackendDeviceId, repeated?.BackendDeviceId);
        var id = registered.BackendDeviceId;
        var duplicateCode = $"K01-{Guid.NewGuid():N}";
        var originalCode = request.DeviceCode;
        request.DeviceCode = duplicateCode;
        Assert.Equal(HttpStatusCode.Conflict, (await anonymous.PostAsJsonAsync("/api/devices/register", request, ct)).StatusCode);
        request.DeviceCode = originalCode;

        var approval = $"/api/devices/approvals/{id}";
        var pending = await staff.GetFromJsonAsync<JsonElement>("/api/devices/approvals/pending", ct);
        Assert.Contains(pending.EnumerateArray(), device => device.GetProperty("id").GetGuid() == id);
        foreach (var action in new[] { "approve", "reject", "revoke" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync($"{approval}/{action}", null, ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsync($"{approval}/{action}", null, ct)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"{approval}/approve", null, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"{approval}/reject", null, ct)).StatusCode);

        var token = jwt.GenerateDeviceToken(new Device { Id = id, DeviceCode = originalCode }, request.CertificateThumbprint);
        deviceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Forbidden, (await deviceClient.PostAsync($"{approval}/revoke", null, ct)).StatusCode);
        await using var dashboard = Connect(adminToken);
        await using var agent = Connect(token);
        var offline = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedByDevice = false;
        using var adminEvents = dashboard.On<JsonElement>("DeviceStatusChanged", state =>
        {
            if (state.GetProperty("deviceId").GetGuid() == id &&
                state.GetProperty("lastSeenAt").ValueKind == JsonValueKind.String &&
                !state.GetProperty("isOnline").GetBoolean())
                offline.TrySetResult();
        });
        using var agentEvents = agent.On<JsonElement>("DeviceStatusChanged", _ => observedByDevice = true);
        await dashboard.StartAsync(ct);
        await agent.StartAsync(ct);

        var endpoint = $"/api/devices/{id}";
        Assert.False((await admin.GetFromJsonAsync<JsonElement>(endpoint, ct)).GetProperty("isOnline").GetBoolean());
        var heartbeat = new HeartbeatDto
        {
            DeviceId = id, ConnectionId = agent.ConnectionId!, SequenceNumber = 1, CpuUsagePercent = 101
        };
        heartbeat.DeviceId = Guid.NewGuid();
        Assert.Equal("UNAUTHORIZED", (await agent.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", heartbeat, ct)).Status);
        heartbeat.DeviceId = id;
        Assert.Equal("INVALID", (await agent.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", heartbeat, ct)).Status);
        heartbeat.CpuUsagePercent = null;
        heartbeat.NetworkInterfaces.Add(new NetworkInterfaceDto { MacAddress = "invalid", IpAddress = "999.1.1.1" });
        Assert.Equal("INVALID", (await agent.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", heartbeat, ct)).Status);
        heartbeat.NetworkInterfaces.Clear();
        Assert.True((await agent.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", heartbeat, ct)).Accepted);
        Assert.Equal("STALE_SEQUENCE", (await agent.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", heartbeat, ct)).Status);
        var online = await admin.GetFromJsonAsync<JsonElement>(endpoint, ct);
        Assert.True(online.GetProperty("isOnline").GetBoolean());
        Assert.False(online.GetProperty("telemetry").GetProperty("isStale").GetBoolean());
        var lastSeen = online.GetProperty("status").GetProperty("lastSeenAt").GetDateTime();
        await agent.InvokeAsync("ReportKioskState", "LOCKED", ct);
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsJsonAsync($"{endpoint}/maintenance", new { isMaintenance = true }, ct)).StatusCode);
        await offline.Task.WaitAsync(TimeSpan.FromSeconds(40), ct);
        Assert.True(DateTime.UtcNow - lastSeen >= TimeSpan.FromSeconds(15));
        var timedOut = await admin.GetFromJsonAsync<JsonElement>(endpoint, ct);
        Assert.False(timedOut.GetProperty("isOnline").GetBoolean());
        Assert.True(timedOut.GetProperty("telemetry").GetProperty("isStale").GetBoolean());
        Assert.Equal(lastSeen, timedOut.GetProperty("telemetry").GetProperty("receivedAtUtc").GetDateTime());
        Assert.True(timedOut.GetProperty("isMaintenance").GetBoolean());
        Assert.Equal("UNKNOWN", timedOut.GetProperty("observedKioskState").GetString());
        Assert.Equal(lastSeen, timedOut.GetProperty("status").GetProperty("lastSeenAt").GetDateTime());

        // A new connection with the same device credential takes over ownership, and the server closes the older
        // connection instead of leaving a duplicate whose heartbeats could only be rejected.
        var supersededClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.Closed += _ => { supersededClosed.TrySetResult(); return Task.CompletedTask; };
        await using var reconnected = Connect(token);
        await reconnected.StartAsync(ct);
        await supersededClosed.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.Equal(HubConnectionState.Disconnected, agent.State);
        heartbeat.SequenceNumber++;
        heartbeat.ConnectionId = reconnected.ConnectionId!;
        heartbeat.SequenceNumber = 1;
        Assert.True((await reconnected.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", heartbeat, ct)).Accepted);
        Assert.True((await admin.GetFromJsonAsync<JsonElement>(endpoint, ct)).GetProperty("isOnline").GetBoolean());
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        reconnected.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        heartbeat.SequenceNumber++;
        var raceHeartbeat = TryFinalHeartbeatAsync();
        var revoke = admin.PostAsync($"{approval}/revoke", null, ct);
        await Task.WhenAll(raceHeartbeat, revoke);
        Assert.Equal(HttpStatusCode.OK, (await revoke).StatusCode);
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.Equal(HttpStatusCode.Unauthorized, (await deviceClient.PostAsync("/hubs/agent/negotiate?negotiateVersion=1", null, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await deviceClient.GetAsync("/api/auth/me", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/auth/device/challenge",
            new DeviceAuthChallengeRequestDto { DeviceId = id, DeviceCode = originalCode, CertificateThumbprint = request.CertificateThumbprint }, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await anonymous.PostAsJsonAsync("/api/devices/register", request, ct)).StatusCode);
        Assert.False(observedByDevice);

        using var verification = factory.Services.CreateScope();
        var persisted = verification.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var receipts = await persisted.DeviceHeartbeats.Where(h => h.DeviceId == id).Select(h => h.ReceivedAt).ToListAsync(ct);
        Assert.InRange(receipts.Count, await raceHeartbeat ? 3 : 2, 3);
        Assert.Equal(1, await persisted.DeviceConnectionLogs.CountAsync(l => l.DeviceId == id && l.EventType == "TIMEOUT", ct));
        Assert.False(await persisted.Devices.AnyAsync(d => d.DeviceCode == duplicateCode, ct));
        Assert.Equal("REVOKED", await persisted.DeviceCredentials.Where(c => c.DeviceId == id).Select(c => c.CredentialStatus).SingleAsync(ct));
        var revocation = await persisted.AuditLogs.SingleAsync(l => l.TargetId == id && l.Action == "DEVICE_REVOKED", ct);
        Assert.All(receipts, acceptedAt => Assert.True(acceptedAt <= revocation.OccurredAt));

        async Task<bool> TryFinalHeartbeatAsync()
        {
            try
            {
                return (await reconnected.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", heartbeat, ct)).Accepted;
            }
            catch (Exception ex) when (ex is Microsoft.AspNetCore.SignalR.HubException or InvalidOperationException ||
                ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                return false;
            }
        }
    }

    [Fact]
    public async Task ConcurrentApprovalAndRejectionCommitExactlyOneTransition()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        using var admin = factory.CreateClient();
        var jwt = factory.Services.GetRequiredService<IJwtTokenService>();
        using var actorScope = factory.Services.CreateScope();
        var actorDb = actorScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var user = await IntegrationTestUser.CreateAsync(actorDb, ct);
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            jwt.GenerateUserToken(user, ["ADMIN"], []));

        var request = new DeviceRegistrationRequestDto
        {
            DeviceCode = $"K01-{Guid.NewGuid():N}",
            DisplayName = "Disposable approval race",
            CertificateThumbprint = $"{Guid.NewGuid():N}{Guid.NewGuid():N}".ToUpperInvariant()
        };
        using var response = await admin.PostAsJsonAsync("/api/devices/register", request, ct);
        var registration = await response.Content.ReadFromJsonAsync<DeviceRegistrationResponseDto>(ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(registration);

        var id = registration.BackendDeviceId;
        var endpoint = $"/api/devices/approvals/{id}";
        var results = await Task.WhenAll(admin.PostAsync($"{endpoint}/approve", null, ct),
            admin.PostAsync($"{endpoint}/reject", null, ct));
        Assert.Single(results, result => result.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, result => result.StatusCode == HttpStatusCode.Conflict);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var device = await db.Devices.Include(d => d.Credentials).SingleAsync(d => d.Id == id, ct);
        var approved = results[0].StatusCode == HttpStatusCode.OK;
        Assert.Equal(approved ? "APPROVED" : "REJECTED", device.RegistrationStatus);
        Assert.Equal(approved ? "ACTIVE" : "REVOKED", Assert.Single(device.Credentials).CredentialStatus);
        var audit = await db.AuditLogs.SingleAsync(l => l.TargetId == id, ct);
        Assert.Equal(approved ? "DEVICE_APPROVED" : "DEVICE_REJECTED", audit.Action);
        Assert.Equal(user.Id, audit.UserId);
    }

    private HubConnection Connect(string token) => new HubConnectionBuilder()
        .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/agent"), options =>
        {
            options.Transports = HttpTransportType.LongPolling;
            options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            options.AccessTokenProvider = () => Task.FromResult<string?>(token);
        })
        .Build();
}
