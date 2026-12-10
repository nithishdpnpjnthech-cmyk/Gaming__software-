using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using GamingCafe.Api.Data;
using GamingCafe.ClientAgent.Agent;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.Hardware;
using GamingCafe.ClientAgent.Security;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.IntegrationTests;

/// <summary>
/// DEV-MAN-05 / DEV-MAN-07: wire-level contract test between the real backend (HTTP + SignalR, PostgreSQL)
/// and the real Client Agent components (DeviceIdentityManager, HardwareMonitor, ApiClient, agent DTOs and hub
/// method names). Runs in-process (TestServer), so it verifies contracts and workflow, not LAN/TLS or the
/// Windows Service host.
/// </summary>
public class AgentBackendContractE2ETests : IClassFixture<WebApplicationFactory<Program>>, IDisposable
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly DirectoryInfo _identityDir = Directory.CreateTempSubdirectory("GcmsAgentE2E-");
    private const string ServerUrl = "https://localhost";

    public AgentBackendContractE2ETests(WebApplicationFactory<Program> factory) => _factory = factory;

    public void Dispose()
    {
        try { _identityDir.Delete(true); } catch { /* best effort */ }
    }

    private sealed class FixedConfigStore(AgentConfig config) : IAgentConfigurationStore
    {
        public AgentConfig Config { get; private set; } = config;
        public bool IsConfigured => true;
        public Task LoadAsync() => Task.CompletedTask;
        public Task SaveAsync(AgentConfig newConfig) { Config = newConfig; return Task.CompletedTask; }
    }

    private HubConnection AgentHub(string? token) => new HubConnectionBuilder()
        .WithUrl($"{ServerUrl}/hubs/agent", o =>
        {
            o.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
            o.Transports = HttpTransportType.LongPolling;
            if (token != null) o.AccessTokenProvider = () => Task.FromResult<string?>(token);
        })
        .Build();

    private async Task<HttpClient> AdminClientAsync()
    {
        var http = _factory.CreateClient();
        var login = await http.PostAsJsonAsync("/api/auth/login", new { username = "admin", password = "Admin@12345" });
        login.StatusCode.Should().Be(HttpStatusCode.OK, "the seeded admin from Scripts/Database/Seeds/02_seeds.sql must be able to sign in");
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    [Fact]
    public async Task Agent_EnrollsApprovesAuthenticatesHeartbeatsAndAcknowledgesCommands_OverHttpAndSignalR()
    {
        // --- Agent side: real identity, real telemetry, real REST client against the in-process server ---
        var identity = new DeviceIdentityManager(_identityDir.FullName);
        await identity.InitializeAsync();
        var id = identity.Identity;
        var hardware = new HardwareMonitor();
        var config = new FixedConfigStore(new AgentConfig { ServerHost = "localhost", ServerPort = 443, UseHttps = true });
        var api = new ApiClient(_factory.CreateDefaultClient(), config, NullLogger<ApiClient>.Instance);
        var admin = await AdminClientAsync();

        (await api.TestConnectionAsync(ServerUrl))!.Status.Should().Be("Healthy");

        // 1. Registration (same payload as AgentWorkerService.TryRegisterAsync)
        DeviceRegistrationRequestDto Registration(string thumbprint) => new()
        {
            DeviceCode = id.DeviceCode, DisplayName = id.Hostname, Hostname = id.Hostname,
            HardwareFingerprintHash = id.HardwareFingerprintHash, AgentVersion = AgentWorkerService.AgentVersion,
            CertificateThumbprint = thumbprint, CertificateSerialNumber = id.CertificateSerialNumber,
            CertificateSubject = id.CertificateSubject, NetworkInterfaces = hardware.GetNetworkInterfaces()
        };
        var reg = await api.RegisterDeviceAsync(Registration(id.CertificateThumbprint));
        reg.Should().NotBeNull();
        reg!.RegistrationStatus.Should().Be(RegistrationStatuses.Pending);
        var deviceId = reg.BackendDeviceId;
        await identity.SaveBackendRegistrationAsync(deviceId, config.Config.ServerBaseUrl);
        identity.Identity.BackendDeviceId.Should().Be(deviceId, "the agent stores its backend id in the DPAPI-protected identity");

        // 2. Duplicate registration with the same identity is idempotent
        (await api.RegisterDeviceAsync(Registration(id.CertificateThumbprint)))!.BackendDeviceId.Should().Be(deviceId);

        // 3. Same device code with a different certificate is refused (409), missing certificate is 400
        var anon = _factory.CreateClient();
        (await anon.PostAsJsonAsync("/api/devices/register", Registration(new string('A', 64)))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await anon.PostAsJsonAsync("/api/devices/register", Registration(""))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 4. Pending device: poll says PENDING, challenge is refused
        var pending = await api.PollApprovalStatusAsync(deviceId, id.DeviceCode);
        pending!.RegistrationStatus.Should().Be(RegistrationStatuses.Pending);
        (await api.RequestChallengeAsync(deviceId, id.DeviceCode, id.CertificateThumbprint)).Should().BeNull();

        // 5. Admin sees it in the approval queue and approves it
        (await anon.GetAsync("/api/devices/approvals/pending")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var queue = await admin.GetFromJsonAsync<JsonElement>("/api/devices/approvals/pending");
        queue.EnumerateArray().Should().Contain(d => d.GetProperty("id").GetGuid() == deviceId);
        (await admin.PostAsync($"/api/devices/approvals/{deviceId}/approve", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var approved = await api.PollApprovalStatusAsync(deviceId, id.DeviceCode);
        approved!.RegistrationStatus.Should().Be(RegistrationStatuses.Approved);
        approved.CredentialStatus.Should().Be(CredentialStatuses.Active);

        // 6. Invalid credentials: wrong thumbprint, wrong device code, signature from another key, replayed challenge
        (await api.RequestChallengeAsync(deviceId, id.DeviceCode, new string('B', 64))).Should().BeNull();
        (await api.RequestChallengeAsync(deviceId, "PC-NOT-THIS-DEVICE", id.CertificateThumbprint)).Should().BeNull();
        var otherIdentity = new DeviceIdentityManager(Directory.CreateTempSubdirectory("GcmsAgentE2E-other-").FullName);
        await otherIdentity.InitializeAsync();
        var c1 = await api.RequestChallengeAsync(deviceId, id.DeviceCode, id.CertificateThumbprint);
        (await api.AuthenticateDeviceAsync(Auth(c1!.Challenge, otherIdentity.SignChallenge(c1.Challenge)))).Should().BeNull();
        (await api.AuthenticateDeviceAsync(Auth(c1.Challenge, identity.SignChallenge(c1.Challenge)))).Should().BeNull("a challenge is single-use");

        // 7. Valid proof-of-possession login
        var c2 = await api.RequestChallengeAsync(deviceId, id.DeviceCode, id.CertificateThumbprint);
        var auth = await api.AuthenticateDeviceAsync(Auth(c2!.Challenge, identity.SignChallenge(c2.Challenge)));
        auth.Should().NotBeNull();
        auth!.AccessToken.Should().NotBeNullOrEmpty();
        auth.ExpiresInSeconds.Should().BeGreaterThan(0);
        auth.DeviceId.Should().Be(deviceId);

        // 8. Device JWT cannot use admin REST endpoints
        var deviceHttp = _factory.CreateClient();
        deviceHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        (await deviceHttp.GetAsync("/api/devices")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 9. SignalR: anonymous rejected, admin token cannot call device methods
        await FluentActions.Invoking(() => AgentHub(null).StartAsync()).Should().ThrowAsync<HttpRequestException>();
        var adminToken = admin.DefaultRequestHeaders.Authorization!.Parameter;
        await using (var adminHub = AgentHub(adminToken))
        {
            await adminHub.StartAsync();
            await FluentActions.Invoking(() => adminHub.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", hardware.CollectTelemetry(deviceId, "1.0.0")))
                .Should().ThrowAsync<HubException>();
        }

        // 10. Device connects with the event handlers the agent registers
        await using var hub = AgentHub(auth.AccessToken);
        var received = new TaskCompletionSource<DeviceCommandDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var revoked = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.On<DeviceCommandDto>("ReceiveCommand", cmd => received.TrySetResult(cmd));
        hub.On<JsonElement>("DeviceRevoked", p => revoked.TrySetResult(p));
        var closedByServer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.Closed += _ => { closedByServer.TrySetResult(); return Task.CompletedTask; };
        await hub.StartAsync();
        (await hub.InvokeAsync<ClientSessionNotificationDto?>("GetCurrentSession")).Should().BeNull();
        await hub.InvokeAsync("ReplayOutstandingCommands");

        // 11. Heartbeat contract: accepted, sequence enforced, device id bound to the token
        HeartbeatDto Beat(long seq, Guid? device = null)
        {
            var hb = hardware.CollectTelemetry(device ?? deviceId, AgentWorkerService.AgentVersion);
            hb.ConnectionId = hub.ConnectionId!;
            hb.SequenceNumber = seq;
            return hb;
        }
        var ack = await hub.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", Beat(1));
        ack.Accepted.Should().BeTrue();
        ack.Status.Should().Be("ACCEPTED");
        ack.SequenceNumber.Should().Be(1);
        (await hub.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", Beat(1))).Status.Should().Be("STALE_SEQUENCE");
        (await hub.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", Beat(2, Guid.NewGuid()))).Status.Should().Be("UNAUTHORIZED");
        (await hub.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", Beat(2))).Accepted.Should().BeTrue();

        // 12. Persisted in PostgreSQL and visible to the dashboard as online
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            (await db.DeviceHeartbeats.CountAsync(h => h.DeviceId == deviceId)).Should().Be(2);
            (await db.DeviceStatuses.SingleAsync(s => s.DeviceId == deviceId)).LastSeenAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
            (await db.DeviceConnectionLogs.CountAsync(l => l.DeviceId == deviceId && l.EventType == "CONNECTED")).Should().BeGreaterThan(0);
        }
        var list = await admin.GetFromJsonAsync<JsonElement>("/api/devices");
        var row = list.EnumerateArray().Single(d => d.GetProperty("id").GetGuid() == deviceId);
        row.GetProperty("registrationStatus").GetString().Should().Be(RegistrationStatuses.Approved);
        row.GetProperty("isOnline").GetBoolean().Should().BeTrue();

        // 13. Command delivery and acknowledgement (GET_STATUS only: no physical side effects)
        var dispatch = await admin.PostAsJsonAsync("/api/devices/commands/dispatch", new { deviceId, commandType = CommandTypes.GetStatus, reason = "contract test" });
        dispatch.StatusCode.Should().Be(HttpStatusCode.OK);
        var commandId = (await dispatch.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("commandId").GetGuid();
        var cmd = await received.Task.WaitAsync(TimeSpan.FromSeconds(15));
        cmd.CommandId.Should().Be(commandId);
        cmd.DeviceId.Should().Be(deviceId);
        cmd.CommandType.Should().Be(CommandTypes.GetStatus);
        cmd.ExpiresAtUtc.Should().BeAfter(DateTime.UtcNow);
        await hub.InvokeAsync("AcknowledgeCommand", new CommandAckDto { CommandId = cmd.CommandId, DeviceId = deviceId, Status = "SUCCEEDED", ExecutedAtUtc = DateTime.UtcNow });
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var stored = await db.DeviceCommands.AsNoTracking().SingleAsync(c => c.Id == commandId);
            stored.CommandStatus.Should().Be("SUCCEEDED");
        }

        // 14. Revocation: agent is told, and can no longer authenticate
        (await admin.PostAsync($"/api/devices/approvals/{deviceId}/revoke", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        // The server sends DeviceRevoked and then aborts the connection; over long polling the abort can win the race.
        await Task.WhenAny(revoked.Task, closedByServer.Task).WaitAsync(TimeSpan.FromSeconds(15));
        (await api.RequestChallengeAsync(deviceId, id.DeviceCode, id.CertificateThumbprint)).Should().BeNull();
        (await api.PollApprovalStatusAsync(deviceId, id.DeviceCode))!.RegistrationStatus.Should().Be(RegistrationStatuses.Revoked);

        DeviceAuthRequestDto Auth(string challenge, string signature) => new()
        {
            DeviceId = deviceId, DeviceCode = id.DeviceCode, CertificateThumbprint = id.CertificateThumbprint,
            Challenge = challenge, ChallengeSignature = signature, CertificateBase64 = id.CertificateBase64
        };
    }

    [Fact]
    public async Task Agent_NetworkFailure_IsReportedAsNoResult_NotAnUnhandledException()
    {
        // Port 9 (discard) on loopback is closed: the connection is refused immediately.
        var config = new FixedConfigStore(new AgentConfig { ServerHost = "127.0.0.1", ServerPort = 9, UseHttps = true });
        var api = new ApiClient(new HttpClient { Timeout = TimeSpan.FromSeconds(5) }, config, NullLogger<ApiClient>.Instance);
        (await api.TestConnectionAsync(config.Config.ServerBaseUrl)).Should().BeNull();
        (await api.RegisterDeviceAsync(new DeviceRegistrationRequestDto { DeviceCode = "PC-X", DisplayName = "X", CertificateThumbprint = "T" })).Should().BeNull();
        (await api.PollApprovalStatusAsync(Guid.NewGuid(), "PC-X")).Should().BeNull();
        (await api.RequestChallengeAsync(Guid.NewGuid(), "PC-X", "T")).Should().BeNull();
    }

    [Fact]
    public void Agent_RefusesPlainHttpServerConfiguration()
    {
        var config = new AgentConfig { ServerHost = "localhost", ServerPort = 5268, UseHttps = false };
        FluentActions.Invoking(() => config.ServerBaseUrl).Should().Throw<InvalidOperationException>();
        new AgentConfig { ServerHost = "192.168.1.10", ServerPort = 5022, UseHttps = true }.HubUrl.Should().Be("https://192.168.1.10:5022/hubs/agent");
    }
}
