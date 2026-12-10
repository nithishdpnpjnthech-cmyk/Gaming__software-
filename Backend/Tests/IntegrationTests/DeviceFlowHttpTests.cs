using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Hubs;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.ClientAgent.Agent;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.ClientAgent.Hardware;
using GamingCafe.ClientAgent.Security;
using System.Reflection;
using Moq;

namespace GamingCafe.IntegrationTests;

public sealed class DeviceFlowHttpTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    private static string Thumbprint(Guid id) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(id.ToByteArray()));

    [Fact]
    public async Task Register_RepeatedIdentityRemainsPending()
    {
        var id = Guid.NewGuid();
        using var client = factory.CreateClient();
        var registration = new DeviceRegistrationRequestDto
        {
            DeviceCode = id.ToString("N"), DisplayName = "New station",
            CertificateThumbprint = Thumbprint(id), HardwareFingerprintHash = Thumbprint(id)
        };
        var first = await RegisterAsync(client, registration);
        registration.DisplayName = "Renamed station";
        var again = await RegisterAsync(client, registration);
        Assert.Equal(first.BackendDeviceId, again.BackendDeviceId);
        Assert.Equal(RegistrationStatuses.Pending, first.RegistrationStatus);
        Assert.Equal(RegistrationStatuses.Pending, again.RegistrationStatus);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        Assert.Single(db.DeviceCredentials, credential => credential.DeviceId == first.BackendDeviceId);
    }

    private static async Task<DeviceRegistrationResponseDto> RegisterAsync(HttpClient client, DeviceRegistrationRequestDto registration)
    {
        using var response = await client.PostAsJsonAsync("/api/devices/register", registration);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<DeviceRegistrationResponseDto>())!;
    }

    [Fact]
    public async Task PendingList_ApprovalAndAudit_UseAuthenticatedOperator()
    {
        var (id, admin) = await SeedAsync(RegistrationStatuses.Pending);
        using var client = Client(UserToken(admin));
        using var pending = await GetAsync(client, "/api/devices/approvals/pending");
        Assert.Contains(pending.RootElement.EnumerateArray(), row => row.GetProperty("id").GetGuid() == id);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/devices/approvals/{id}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/devices/approvals/{id}/approve", null)).StatusCode);
        using var detail = await GetAsync(client, $"/api/devices/{id}");
        Assert.Equal(admin.Id, detail.RootElement.GetProperty("approvedBy").GetGuid());
        Assert.NotEqual(default, detail.RootElement.GetProperty("approvedAt").GetDateTime());
        using var forbiddenAudit = await client.GetAsync("/api/devices/logs/audit");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenAudit.StatusCode);
        using var ownerClient = Client(UserToken(admin, "SUPER_ADMIN"));
        using var audit = await GetAsync(ownerClient, "/api/devices/logs/audit");
        var entry = Assert.Single(audit.RootElement.EnumerateArray(), row =>
            row.GetProperty("targetId").ValueKind == JsonValueKind.String &&
            row.GetProperty("targetId").GetGuid() == id);
        Assert.Equal("DEVICE_APPROVED", entry.GetProperty("action").GetString());
        Assert.Equal(admin.Username, entry.GetProperty("username").GetString());
    }

    [Theory]
    [InlineData("approve", RegistrationStatuses.Approved, CredentialStatuses.Active)]
    [InlineData("reject", RegistrationStatuses.Rejected, CredentialStatuses.Revoked)]
    [InlineData("revoke", RegistrationStatuses.Revoked, CredentialStatuses.Revoked)]
    public async Task EnrollmentNotification_FollowsPersistedDeviceAndCredentialState(
        string action, string registrationStatus, string credentialStatus)
    {
        var (id, admin) = await SeedAsync(action == "revoke" ? RegistrationStatuses.Approved : RegistrationStatuses.Pending);
        var adminToken = UserToken(admin);
        using var client = Client(adminToken);
        await using var dashboard = Connect(adminToken);
        var notification = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        dashboard.On<JsonElement>("DeviceEnrollmentChanged", evt => notification.TrySetResult(evt.GetProperty("deviceId").GetGuid()));
        await dashboard.StartAsync();

        using var response = await client.PostAsync($"/api/devices/approvals/{id}/{action}", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(id, await notification.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        using var anonymous = factory.CreateClient();
        var snapshot = await anonymous.GetFromJsonAsync<DeviceApprovalStatusDto>(
            $"/api/devices/status/poll?deviceId={id}&deviceCode={id:N}");
        Assert.Equal(registrationStatus, snapshot!.RegistrationStatus);
        Assert.Equal(credentialStatus, snapshot.CredentialStatus);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var reviewAudit = Assert.Single(await db.AuditLogs.Where(log => log.TargetId == id).ToListAsync());
        Assert.Equal(admin.Id, reviewAudit.UserId);
        Assert.Equal($"DEVICE_{(action == "approve" ? "APPROVED" : action == "reject" ? "REJECTED" : "REVOKED")}", reviewAudit.Action);
        if (action == "approve")
        {
            var provisioned = Assert.Single(await db.SecurityEvents.Where(evt =>
                evt.DeviceId == id && evt.EventType == "DEVICE_CREDENTIAL_PROVISIONED").ToListAsync());
            Assert.Equal("SUCCESS", provisioned.Outcome);
        }
    }

    [Fact]
    public async Task InventoryAndDashboard_UseConfiguredHeartbeatGraceAfterDisconnect()
    {
        var (id, admin) = await SeedAsync(RegistrationStatuses.Approved);
        var (expired, _) = await SeedAsync(RegistrationStatuses.Approved);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var settings = scope.ServiceProvider.GetRequiredService<ISystemSettingsRepository>();
        const string key = "heartbeat_timeout_seconds";
        var previous = await settings.GetSettingValueAsync(key);
        await settings.SetSettingValueAsync(key, "120");
        using var client = Client(UserToken(admin));
        try
        {
            await using var agent = Connect(DeviceToken(id));
            await agent.StartAsync();
            await agent.InvokeAsync("SendHeartbeat", new HeartbeatDto { DeviceId = id });
            await agent.StopAsync();

            var status = await db.DeviceStatuses.SingleAsync(row => row.DeviceId == id);
            status.LastSeenAt = DateTime.UtcNow.AddSeconds(-40);
            db.DeviceStatuses.Add(new DeviceStatus { DeviceId = expired, LastSeenAt = DateTime.UtcNow.AddMinutes(-4) });
            await db.SaveChangesAsync();

            using var inventory = await GetAsync(client, "/api/devices");
            using var summary = await GetAsync(client, "/api/dashboard");
            var dashboardDevices = summary.RootElement.GetProperty("devices");
            static bool Online(JsonElement list, Guid id) => list.EnumerateArray()
                .Single(row => row.GetProperty("id").GetGuid() == id).GetProperty("isOnline").GetBoolean();

            Assert.True(Online(inventory.RootElement, id));
            Assert.True(Online(dashboardDevices, id));
            Assert.False(Online(inventory.RootElement, expired));
            Assert.False(Online(dashboardDevices, expired));
        }
        finally
        {
            if (previous != null)
                await settings.SetSettingValueAsync(key, previous);
            else
            {
                var setting = await db.SystemSettings.FindAsync(key);
                if (setting != null) db.SystemSettings.Remove(setting);
                await db.SaveChangesAsync();
            }
        }
    }

    [Fact]
    public async Task Reject_PreventsTokenIssue()
    {
        var (id, admin) = await SeedAsync(RegistrationStatuses.Pending);
        using var client = Client(UserToken(admin));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/devices/approvals/{id}/reject", null)).StatusCode);
        var response = await client.PostAsJsonAsync("/api/auth/device/challenge", new DeviceAuthChallengeRequestDto
        {
            DeviceId = id, DeviceCode = id.ToString("N"), CertificateThumbprint = Thumbprint(id)
        });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/devices/approvals/{id}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/devices/approvals/{id}/reject", null)).StatusCode);
    }

    [Fact]
    public async Task PendingReview_RequiresAdminAndCommitsOnlyOneCompetingDecision()
    {
        var (id, admin) = await SeedAsync(RegistrationStatuses.Pending);
        var route = $"/api/devices/approvals/{id}";
        using var anonymous = factory.CreateClient();
        var staffUser = await SeedUserAsync("STAFF");
        using var staff = Client(UserToken(staffUser, "STAFF"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/devices/approvals/pending")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync("/api/devices/approvals/pending")).StatusCode);
        foreach (var action in new[] { "approve", "reject" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync($"{route}/{action}", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsync($"{route}/{action}", null)).StatusCode);
        }

        using var approver = Client(UserToken(admin));
        var (_, secondAdmin) = await SeedAsync(RegistrationStatuses.Pending, "SUPER_ADMIN");
        using var rejector = Client(UserToken(secondAdmin, "SUPER_ADMIN"));
        var results = await Task.WhenAll(approver.PostAsync($"{route}/approve", null), rejector.PostAsync($"{route}/reject", null));
        Assert.Single(results, result => result.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, result => result.StatusCode == HttpStatusCode.Conflict);
        var approved = results[0].StatusCode == HttpStatusCode.OK;
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var device = await db.Devices.Include(d => d.Credentials).SingleAsync(d => d.Id == id);
        Assert.Equal(approved ? RegistrationStatuses.Approved : RegistrationStatuses.Rejected, device.RegistrationStatus);
        Assert.Equal(approved ? CredentialStatuses.Active : CredentialStatuses.Revoked, Assert.Single(device.Credentials).CredentialStatus);
        var audit = Assert.Single(await db.AuditLogs.Where(log => log.TargetId == id).ToListAsync());
        Assert.Equal(approved ? "DEVICE_APPROVED" : "DEVICE_REJECTED", audit.Action);
        Assert.Equal(approved ? admin.Id : secondAdmin.Id, audit.UserId);
        Assert.Equal(HttpStatusCode.NotFound, (await approver.PostAsync($"/api/devices/approvals/{Guid.NewGuid()}/reject", null)).StatusCode);
    }

    [Fact]
    public async Task Resubmission_OnlyCurrentRevisionCanApproveOrRejectTheSameIdentity()
    {
        var (id, admin) = await SeedAsync(RegistrationStatuses.Pending);
        using var client = Client(UserToken(admin));
        using var anonymous = factory.CreateClient();
        var route = $"/api/devices/approvals/{id}";

        async Task<int> PendingRevisionAsync()
        {
            using var queue = await GetAsync(client, "/api/devices/approvals/pending");
            return Assert.Single(queue.RootElement.EnumerateArray(), row => row.GetProperty("id").GetGuid() == id)
                .GetProperty("enrollmentRevision").GetInt32();
        }

        var stale = await PendingRevisionAsync();
        using var rejected = await client.PostAsync($"{route}/reject?enrollmentRevision={stale}", null);
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);

        using var resubmitted = await anonymous.PostAsJsonAsync("/api/devices/register", new DeviceRegistrationRequestDto
        {
            DeviceCode = id.ToString("N"),
            DisplayName = "Resubmitted test station",
            CertificateThumbprint = Thumbprint(id)
        });
        resubmitted.EnsureSuccessStatusCode();
        var registration = await resubmitted.Content.ReadFromJsonAsync<DeviceRegistrationResponseDto>();
        Assert.Equal(id, registration!.BackendDeviceId);
        var current = await PendingRevisionAsync();
        Assert.Equal(stale + 1, current);

        foreach (var action in new[] { "approve", "reject" })
        {
            using var outdated = await client.PostAsync($"{route}/{action}?enrollmentRevision={stale}", null);
            using var omitted = await client.PostAsync($"{route}/{action}", null);
            Assert.Equal(HttpStatusCode.Conflict, outdated.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, omitted.StatusCode);
        }
        Assert.Equal(current, await PendingRevisionAsync());
        using var approved = await client.PostAsync($"{route}/approve?enrollmentRevision={current}", null);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var device = await db.Devices.Include(row => row.Credentials).SingleAsync(row => row.Id == id);
        Assert.Equal(current, device.EnrollmentRevision);
        Assert.Equal(RegistrationStatuses.Approved, device.RegistrationStatus);
        var credential = Assert.Single(device.Credentials);
        Assert.Equal(Thumbprint(id), credential.CertificateThumbprint);
        Assert.Equal(CredentialStatuses.Active, credential.CredentialStatus);
        Assert.Equal(2, await db.AuditLogs.CountAsync(row => row.TargetId == id &&
            (row.Action == "DEVICE_APPROVED" || row.Action == "DEVICE_REJECTED")));
    }

    [Fact]
    public async Task PendingReview_RejectsStaleDatabaseWriterAndPreservesWinningCredential()
    {
        var (id, admin) = await SeedAsync(RegistrationStatuses.Pending);
        using var scope = factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IDeviceRepository>();
        var staleDevice = (await repository.GetByIdAsync(id))!;
        Assert.Equal(RegistrationStatuses.Pending, staleDevice.RegistrationStatus);

        using var client = Client(UserToken(admin));
        using var approved = await client.PostAsync($"/api/devices/approvals/{id}/approve", null);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);

        staleDevice.RegistrationStatus = RegistrationStatuses.Rejected;
        Assert.Single(staleDevice.Credentials).CredentialStatus = CredentialStatuses.Revoked;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => repository.UpdateAsync(staleDevice));

        using var verificationScope = factory.Services.CreateScope();
        var persisted = (await verificationScope.ServiceProvider.GetRequiredService<IDeviceRepository>().GetByIdAsync(id))!;
        Assert.Equal(RegistrationStatuses.Approved, persisted.RegistrationStatus);
        Assert.Equal(CredentialStatuses.Active, Assert.Single(persisted.Credentials).CredentialStatus);
    }

    [Fact]
    public async Task Revoke_DisconnectsAgentAndInvalidatesHttpToken()
    {
        var (id, admin) = await SeedAsync(RegistrationStatuses.Approved);
        using var client = Client(UserToken(admin));
        var token = DeviceToken(id);
        await using var hub = Connect(token);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        await hub.StartAsync();
        await hub.InvokeAsync("SendHeartbeat", new HeartbeatDto { DeviceId = id });

        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/devices/approvals/{id}/reject", null)).StatusCode);
        Assert.Equal(HubConnectionState.Connected, hub.State);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/devices/approvals/{id}/revoke", null)).StatusCode);
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(HubConnectionState.Disconnected, hub.State);
        using var agent = Client(token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.GetAsync(
            $"/api/devices/status/poll?deviceId={id}&deviceCode={id:N}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.PostAsJsonAsync("/api/devices/commands/ack",
            new CommandAckDto { DeviceId = id, CommandId = Guid.NewGuid(), Status = "SUCCEEDED" })).StatusCode);
    }

    [Fact]
    public async Task HubAndHttp_RecheckCredentialWhileEnrollmentIsStillApproved()
    {
        var (id, _) = await SeedAsync(RegistrationStatuses.Approved);
        var token = DeviceToken(id);
        using var http = Client(token);
        await using var hub = Connect(token);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };

        await hub.StartAsync();
        await hub.InvokeAsync("SendHeartbeat", new HeartbeatDto { DeviceId = id });
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/auth/me")).StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var credential = await db.DeviceCredentials.SingleAsync(row => row.DeviceId == id);
            credential.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/auth/me")).StatusCode);
        var failure = await Record.ExceptionAsync(() => hub.InvokeAsync("SendHeartbeat", new HeartbeatDto { DeviceId = id }));
        Assert.NotNull(failure);
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData("LOCK", 0)]
    [InlineData("UNLOCK", 0)]
    [InlineData("GET_STATUS", 0)]
    [InlineData("SHUTDOWN", 0)]
    [InlineData("RESTART", 0)]
    [InlineData("SLEEP", 0)]
    [InlineData("HIBERNATE", 0)]
    [InlineData("LOCK", 1)]
    [InlineData("UNLOCK", 1)]
    [InlineData("SHUTDOWN", 1)]
    [InlineData("RESTART", 1)]
    [InlineData("SLEEP", 1)]
    [InlineData("HIBERNATE", 1)]
    [InlineData("SLEEP", 2)]
    [InlineData("HIBERNATE", 2)]
    public async Task Ack_Duplicate_IsIdempotent_AndHistoryIncludesRequester(string commandType, int scenario)
    {
        var (id, admin) = await SeedAsync(RegistrationStatuses.Approved);
        using var client = Client(UserToken(admin));
        var token = DeviceToken(id);
        await using var hub = Connect(token);
        var received = new TaskCompletionSource<DeviceCommandDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = hub.On<DeviceCommandDto>("ReceiveCommand", cmd => { received.TrySetResult(cmd); });
        await hub.StartAsync();
        await hub.InvokeAsync("SendHeartbeat", new HeartbeatDto { DeviceId = id });
        var response = await client.PostAsJsonAsync("/api/devices/commands/dispatch",
            new { deviceId = id, commandType });
        response.EnsureSuccessStatusCode();
        using var dispatch = await response.Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal("DISPATCHED", dispatch!.RootElement.GetProperty("commandStatus").GetString());
        var command = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(commandType, command.CommandType);
        var journalDirectory = Directory.CreateTempSubdirectory("gcms-command-flow-");
        var executions = 0;
        var journal = new GamingCafe.ClientAgent.Commands.CommandJournal(journalDirectory.FullName);
        var accepted = scenario == 1;
        var ipc = new Mock<ILockScreenIpcServer>();
        ipc.Setup(x => x.RequestCommandAsync(It.IsAny<string>(), It.IsAny<object?>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync(accepted);
        var suspend = new Mock<IWindowsSuspend>();
        suspend.Setup(x => x.IsAllowed(It.IsAny<bool>())).Returns(scenario != 2);
        suspend.Setup(x => x.Suspend(It.IsAny<bool>())).Returns((accepted, accepted ? 0 : 5));
        var power = new Mock<IWindowsPowerProcess>();
        power.Setup(x => x.RunAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>())).ReturnsAsync(accepted ? 0 : 5);
        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance, ipc.Object, suspend.Object, power.Object);
        Task<CommandAckDto> ControlledExecute() { executions++; return executor.ExecuteCommandAsync(command); }
        var ack = await journal.ExecuteOnceAsync(command, ControlledExecute);
        var replay = await new GamingCafe.ClientAgent.Commands.CommandJournal(journalDirectory.FullName)
            .ExecuteOnceAsync(command, ControlledExecute);
        Assert.Equal(1, executions);
        var expectedStatus = scenario == 2 ? "UNSUPPORTED" : !accepted ? "FAILED" : commandType is "SHUTDOWN" or "RESTART" ? "SCHEDULED" : "UNKNOWN";
        Assert.Equal(expectedStatus, replay.Status);
        journalDirectory.Delete(true);
        await hub.InvokeAsync("AcknowledgeCommand", ack);

        using var agent = Client(token);
        var originalError = ack.ErrorMessage;
        ack.ErrorMessage = "Duplicate result";
        Assert.Equal(HttpStatusCode.OK, (await agent.PostAsJsonAsync("/api/devices/commands/ack", ack)).StatusCode);
        ack.CommandId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await agent.PostAsJsonAsync("/api/devices/commands/ack", ack)).StatusCode);

        using var history = await GetAsync(client, $"/api/devices/commands/{id}");
        var row = Assert.Single(history.RootElement.EnumerateArray());
        Assert.Equal(expectedStatus, row.GetProperty("commandStatus").GetString());
        Assert.Equal(originalError, row.GetProperty("errorMessage").GetString());
        Assert.Equal(admin.Username, row.GetProperty("requestedByUsername").GetString());
        Assert.NotEqual(default, row.GetProperty("dispatchedAt").GetDateTime());
        Assert.NotEqual(default, row.GetProperty("completedAt").GetDateTime());
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        Assert.Single(db.DeviceCommandLogs, log => log.CommandId == command.CommandId && log.EventType == expectedStatus);
        Assert.Single(db.AuditLogs, log => log.TargetId == command.CommandId && log.UserId == admin.Id && log.Action == "COMMAND_DISPATCHED");
    }

    [Fact]
    public async Task ExpiredDelivery_IsNotExecuted_AndIsReportedInHistory()
    {
        var (id, admin) = await SeedAsync(RegistrationStatuses.Approved);
        using var client = Client(UserToken(admin));
        await using var hub = Connect(DeviceToken(id));
        var received = new TaskCompletionSource<DeviceCommandDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = hub.On<DeviceCommandDto>("ReceiveCommand", cmd => received.TrySetResult(cmd));
        await hub.StartAsync();
        await hub.InvokeAsync("SendHeartbeat", new HeartbeatDto { DeviceId = id });
        using var response = await client.PostAsJsonAsync("/api/devices/commands/dispatch",
            new { deviceId = id, commandType = CommandTypes.GetStatus });
        response.EnsureSuccessStatusCode();
        var command = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Simulate an expired delivery at the Agent while the server result can still settle first.
        command.ExpiresAtUtc = DateTime.UtcNow.AddSeconds(-1);
        var directory = Directory.CreateTempSubdirectory("gcms-expired-flow-");
        try
        {
            var ran = false;
            var ack = await new GamingCafe.ClientAgent.Commands.CommandJournal(directory.FullName)
                .ExecuteOnceAsync(command, () => { ran = true; return Task.FromResult(new CommandAckDto()); });
            Assert.False(ran);
            Assert.Equal("EXPIRED", ack.Status);
            await hub.InvokeAsync("AcknowledgeCommand", ack);
            using var history = await GetAsync(client, $"/api/devices/commands/{id}");
            var row = Assert.Single(history.RootElement.EnumerateArray());
            Assert.Equal("EXPIRED", row.GetProperty("commandStatus").GetString());
            Assert.Contains("expired", row.GetProperty("errorMessage").GetString()!, StringComparison.OrdinalIgnoreCase);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task Dispatch_OfflineDevice_Behaviour_AndBulkAuthorization()
    {
        var (offline, _) = await SeedAsync(RegistrationStatuses.Approved);
        var (pending, _) = await SeedAsync(RegistrationStatuses.Pending);
        var superAdmin = await SeedUserAsync("SUPER_ADMIN");
        using var client = Client(UserToken(superAdmin, "SUPER_ADMIN"));
        var response = await client.PostAsJsonAsync("/api/devices/commands/dispatch-bulk",
            new { deviceIds = new[] { offline, pending, offline }, commandType = CommandTypes.GetStatus });
        response.EnsureSuccessStatusCode();
        using var body = await response.Content.ReadFromJsonAsync<JsonDocument>();
        var rows = body!.RootElement.EnumerateArray().ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Equal("PENDING", rows[0].GetProperty("commandStatus").GetString());
        Assert.Equal("Device offline; command is queued until the agent reconnects.", rows[0].GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("commandId").ValueKind);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/devices/commands/dispatch-bulk",
            new { deviceIds = Enumerable.Repeat(offline, 51), commandType = CommandTypes.GetStatus })).StatusCode);

        var staffUser = await SeedUserAsync("STAFF");
        using var staff = Client(UserToken(staffUser, "STAFF"));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var commandsBefore = await db.DeviceCommands.CountAsync(row => row.DeviceId == offline);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync("/api/devices/commands/dispatch-bulk",
            new { deviceIds = new[] { offline }, commandType = CommandTypes.GetStatus })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync("/api/devices/commands/dispatch",
            new { deviceId = offline, commandType = CommandTypes.GetStatus })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync("/api/devices/commands/dispatch/",
            new { deviceId = offline, commandType = CommandTypes.GetStatus })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync("/api/devices/commands/dispatch-bulk/",
            new { deviceIds = new[] { offline }, commandType = CommandTypes.GetStatus })).StatusCode);
        Assert.Equal(commandsBefore, await db.DeviceCommands.CountAsync(row => row.DeviceId == offline));
        Assert.Equal(4, await db.SecurityEvents.AsNoTracking().CountAsync(row =>
            row.EventType == "COMMAND_DISPATCH_DENIED" && row.Outcome == "DENIED" && row.Details!.Contains(staffUser.Id.ToString())));
    }

    [Fact]
    public async Task Ack_HttpPublishesAcceptedTransitionOnly_AndLegacyAcknowledgedCannotComplete()
    {
        var (id, admin) = await SeedAsync(RegistrationStatuses.Approved);
        using var agent = Client(DeviceToken(id));
        await using var dashboard = Connect(UserToken(admin));
        await using var device = Connect(DeviceToken(id), negotiate: true);
        var events = new System.Collections.Concurrent.ConcurrentQueue<Guid>();
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = dashboard.On<JsonElement>("CommandAcknowledged", value =>
        {
            events.Enqueue(value.GetProperty("commandId").GetGuid());
            accepted.TrySetResult();
        });
        await dashboard.StartAsync();
        await device.StartAsync();
        var connectionId = device.ConnectionId;
        Assert.False(string.IsNullOrWhiteSpace(connectionId));
        var initialHeartbeat = await device.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", new HeartbeatDto
        {
            DeviceId = id,
            ConnectionId = connectionId!,
            SequenceNumber = 1
        });
        Assert.True(initialHeartbeat.Accepted, initialHeartbeat.Status);

        async Task<Guid> DispatchAsync()
        {
            using var client = Client(UserToken(admin));
            using var response = await client.PostAsJsonAsync("/api/devices/commands/dispatch",
                new { deviceId = id, commandType = CommandTypes.GetStatus });
            response.EnsureSuccessStatusCode();
            using var result = await response.Content.ReadFromJsonAsync<JsonDocument>();
            return result!.RootElement.GetProperty("commandId").GetGuid();
        }

        var commandId = await DispatchAsync();
        var legacyId = await DispatchAsync();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var legacy = await db.DeviceCommands.FindAsync(legacyId);
            legacy!.CommandStatus = "ACKNOWLEDGED";
            await db.SaveChangesAsync();
        }

        var ack = new CommandAckDto { DeviceId = id, CommandId = commandId, Status = "SUCCEEDED" };
        Assert.Equal(HttpStatusCode.OK, (await agent.PostAsJsonAsync("/api/devices/commands/ack", ack)).StatusCode);
        await accepted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await device.InvokeAsync("AcknowledgeCommand", ack);
        ack.CommandId = legacyId;
        Assert.Equal(HttpStatusCode.NotFound, (await agent.PostAsJsonAsync("/api/devices/commands/ack", ack)).StatusCode);

        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var heartbeat = dashboard.On<JsonElement>("HeartbeatReceived", _ => barrier.TrySetResult());
        var finalHeartbeat = await device.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", new HeartbeatDto
        {
            DeviceId = id,
            ConnectionId = connectionId!,
            SequenceNumber = 2
        });
        Assert.True(finalHeartbeat.Accepted, finalHeartbeat.Status);
        await barrier.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(new[] { commandId }, events.ToArray());
    }

    [Theory]
    [InlineData("SUCCEEDED", null)]
    [InlineData("FAILED", "Agent execution failed")]
    public async Task AgentReceipt_IsDurableAndIdempotentAcrossReconnectWithoutCompletingCommand(string status, string? error)
    {
        var (id, admin) = await SeedAsync(RegistrationStatuses.Approved);
        using var browser = Client(UserToken(admin));
        using var agent = Client(DeviceToken(id));
        var historyUrl = $"/api/devices/commands/{id}";
        using var dispatch = await browser.PostAsJsonAsync("/api/devices/commands/dispatch",
            new { deviceId = id, commandType = CommandTypes.GetStatus });
        dispatch.EnsureSuccessStatusCode();
        using var result = await dispatch.Content.ReadFromJsonAsync<JsonDocument>();
        var commandId = result!.RootElement.GetProperty("commandId").GetGuid();
        Assert.Equal("PENDING", result.RootElement.GetProperty("commandStatus").GetString());
        var receipt = new CommandAckDto { DeviceId = id, CommandId = commandId, Status = "ACKNOWLEDGED" };
        using var premature = await agent.PostAsJsonAsync("/api/devices/commands/ack", receipt);
        Assert.Equal(HttpStatusCode.NotFound, premature.StatusCode);

        await using var device = Connect(DeviceToken(id), negotiate: true);
        var delivered = new TaskCompletionSource<DeviceCommandDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = device.On<DeviceCommandDto>("ReceiveCommand", cmd => { delivered.TrySetResult(cmd); });
        await device.StartAsync();
        Assert.Equal(commandId, (await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5))).CommandId);
        using (var dispatched = await GetAsync(browser, historyUrl))
        {
            var row = Assert.Single(dispatched.RootElement.EnumerateArray());
            Assert.Equal("DISPATCHED", row.GetProperty("commandStatus").GetString());
            Assert.Equal(JsonValueKind.Null, row.GetProperty("acknowledgedAt").ValueKind);
        }

        await device.InvokeAsync("AcknowledgeCommand", receipt);
        using var duplicate = await agent.PostAsJsonAsync("/api/devices/commands/ack", receipt);
        duplicate.EnsureSuccessStatusCode();
        using (var acknowledged = await GetAsync(browser, historyUrl))
        {
            var row = Assert.Single(acknowledged.RootElement.EnumerateArray());
            Assert.Equal("ACKNOWLEDGED", row.GetProperty("commandStatus").GetString());
            Assert.NotEqual(default, row.GetProperty("acknowledgedAt").GetDateTime());
            Assert.Equal(JsonValueKind.Null, row.GetProperty("completedAt").ValueKind);
        }

        await device.StopAsync();
        await using var reconnect = Connect(DeviceToken(id), negotiate: true);
        var replayed = new TaskCompletionSource<DeviceCommandDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var replay = reconnect.On<DeviceCommandDto>("ReceiveCommand", cmd => { replayed.TrySetResult(cmd); });
        await reconnect.StartAsync();
        await reconnect.InvokeAsync("ReplayOutstandingCommands");
        Assert.Equal(commandId, (await replayed.Task.WaitAsync(TimeSpan.FromSeconds(5))).CommandId);
        var completion = new CommandAckDto { DeviceId = id, CommandId = commandId, Status = status, ErrorMessage = error };
        await reconnect.InvokeAsync("AcknowledgeCommand", completion);
        using var final = await GetAsync(browser, historyUrl);
        var outcome = Assert.Single(final.RootElement.EnumerateArray());
        Assert.Equal(status, outcome.GetProperty("commandStatus").GetString());
        Assert.Equal(error, outcome.GetProperty("errorMessage").GetString());
        Assert.NotEqual(default, outcome.GetProperty("acknowledgedAt").GetDateTime());
        Assert.NotEqual(default, outcome.GetProperty("completedAt").GetDateTime());
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        Assert.Single(db.DeviceCommandLogs, log => log.CommandId == commandId && log.EventType == "ACKNOWLEDGED");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommandDeadline_MarksDispatchedOutcomeUnknownAndRejectsLateSuccess(bool received)
    {
        var (id, admin) = await SeedAsync(RegistrationStatuses.Approved);
        var command = new DeviceCommand
        {
            DeviceId = id, RequestedBy = admin.Id, CommandType = CommandTypes.GetStatus,
            CommandStatus = received ? "ACKNOWLEDGED" : "DISPATCHED",
            RequestedAt = DateTime.UtcNow.AddMinutes(-2),
            DispatchedAt = DateTime.UtcNow.AddMinutes(-1),
            ExpiresAt = DateTime.UtcNow.AddSeconds(-1)
        };
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        db.DeviceCommands.Add(command);
        if (received)
            db.DeviceCommandLogs.Add(new DeviceCommandLog
            {
                CommandId = command.Id, EventType = "ACKNOWLEDGED", Details = DeviceCommandLog.AgentReceipt
            });
        await db.SaveChangesAsync();
        await GamingCafe.Api.BackgroundServices.CommandLifecycleBackgroundService.ReconcileExpiredCommandsAsync(
            db, DateTime.UtcNow, CancellationToken.None);

        using var agent = Client(DeviceToken(id));
        var success = new CommandAckDto { DeviceId = id, CommandId = command.Id, Status = "SUCCEEDED" };
        using var rejected = await agent.PostAsJsonAsync("/api/devices/commands/ack", success);
        Assert.Equal(HttpStatusCode.NotFound, rejected.StatusCode);
        using var browser = Client(UserToken(admin));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            using var history = await browser.GetFromJsonAsync<JsonDocument>($"/api/devices/commands/{id}", deadline.Token);
            var row = Assert.Single(history!.RootElement.EnumerateArray());
            if (row.GetProperty("commandStatus").GetString() == "UNKNOWN")
            {
                Assert.Contains("outcome was not confirmed", row.GetProperty("errorMessage").GetString());
                Assert.NotEqual(default, row.GetProperty("completedAt").GetDateTime());
                break;
            }
            await Task.Delay(100, deadline.Token);
        }
    }

    [Fact]
    public async Task WakeDispatch_ReconnectionObservesDeviceWithoutClaimingPacketCausedPowerOn()
    {
        var (id, admin) = await SeedAsync(RegistrationStatuses.Approved);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var service = new GamingCafe.Api.Services.DeviceCommandService(
            scope.ServiceProvider.GetRequiredService<ICommandRepository>(),
            scope.ServiceProvider.GetRequiredService<IDeviceRepository>(),
            scope.ServiceProvider.GetRequiredService<ILogRepository>()) {
                WakeSender = (_, _) => Task.FromResult<string?>(null)
            };
        var command = (await service.DispatchCommandAsync(id, admin.Id, CommandTypes.Wake, null))!;
        Assert.Equal("DISPATCHED", command.CommandStatus);
        await using var hub = Connect(DeviceToken(id), negotiate: true);
        await hub.StartAsync();
        var heartbeat = await hub.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", new HeartbeatDto {
            DeviceId = id, ConnectionId = hub.ConnectionId!, SequenceNumber = 1 });
        Assert.True(heartbeat.Accepted);
        using var client = Client(UserToken(admin));
        using var history = await GetAsync(client, $"/api/devices/commands/{id}");
        var row = Assert.Single(history.RootElement.EnumerateArray());
        Assert.Equal("UNKNOWN", row.GetProperty("commandStatus").GetString());
        Assert.Contains("effect cannot be verified", row.GetProperty("errorMessage").GetString()!);
        Assert.NotNull((await db.DeviceStatuses.AsNoTracking().SingleAsync(x => x.DeviceId == id)).LastSeenAt);
        Assert.Single(await db.AuditLogs.AsNoTracking().Where(x => x.TargetId == command.Id && x.Action == "COMMAND_DISPATCHED").ToListAsync());
        await using var secondHub = Connect(DeviceToken(id), negotiate: true);
        await secondHub.StartAsync();
        await secondHub.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", new HeartbeatDto {
            DeviceId = id, ConnectionId = secondHub.ConnectionId!, SequenceNumber = 1 });
        Assert.Single(await db.DeviceCommandLogs.AsNoTracking().Where(x => x.CommandId == command.Id && x.EventType == "UNKNOWN").ToListAsync());
    }

    [Fact]
    public async Task SingleDispatch_ReportsOfflineAndWakeUsesItsOwnPath()
    {
        const string queued = "Device offline; command is queued until the agent reconnects.";
        foreach (var (type, status, reason) in new[]
        {
            (CommandTypes.GetStatus, "PENDING", queued),
            (CommandTypes.Lock, "PENDING", queued),
            (CommandTypes.Unlock, "PENDING", queued),
            (CommandTypes.Restart, "PENDING", queued),
            (CommandTypes.Shutdown, "PENDING", queued),
            (CommandTypes.Sleep, "PENDING", queued),
            (CommandTypes.Hibernate, "PENDING", queued),
            (CommandTypes.Wake, "FAILED", "No Wake-on-LAN-enabled network interface is configured.")
        })
        {
            var (id, admin) = await SeedAsync(RegistrationStatuses.Approved);
            using var client = Client(UserToken(admin));
            using var response = await client.PostAsJsonAsync("/api/devices/commands/dispatch",
                new { deviceId = id, commandType = type });
            response.EnsureSuccessStatusCode();
            using var result = await response.Content.ReadFromJsonAsync<JsonDocument>();
            Assert.Equal(status, result!.RootElement.GetProperty("commandStatus").GetString());
            Assert.Equal(reason, result.RootElement.GetProperty("errorMessage").GetString());
            if (type == CommandTypes.Wake)
            {
                var commandId = result.RootElement.GetProperty("commandId").GetGuid();
                using var scope = factory.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
                Assert.Single(db.AuditLogs, log => log.TargetId == commandId && log.UserId == admin.Id && log.Action == "COMMAND_DISPATCH_FAILED");
                Assert.Single(db.DeviceCommandLogs, log => log.CommandId == commandId && log.EventType == "FAILED" && log.Details == reason);
            }
        }
    }

    [Theory]
    [InlineData("GET_STATUS", 0)]
    [InlineData("LOCK", 0)]
    [InlineData("UNLOCK", 0)]
    [InlineData("SHUTDOWN", 0)]
    [InlineData("RESTART", 0)]
    [InlineData("SLEEP", 0)]
    [InlineData("HIBERNATE", 0)]
    [InlineData("LOCK", 1)]
    [InlineData("UNLOCK", 1)]
    [InlineData("SHUTDOWN", 1)]
    [InlineData("RESTART", 1)]
    [InlineData("SLEEP", 1)]
    [InlineData("HIBERNATE", 1)]
    [InlineData("SLEEP", 2)]
    [InlineData("HIBERNATE", 2)]
    [InlineData("LOCK", 3)]
    [InlineData("UNLOCK", 3)]
    [InlineData("GET_STATUS", 3)]
    [InlineData("SHUTDOWN", 3)]
    [InlineData("RESTART", 3)]
    [InlineData("SLEEP", 3)]
    [InlineData("HIBERNATE", 3)]
    public async Task ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(string commandType, int scenario)
    {
        var (id, admin) = await SeedAsync(RegistrationStatuses.Approved);
        var directory = Directory.CreateTempSubdirectory("gcms-status-flow-");
        var config = new Mock<IAgentConfigurationStore>();
        config.SetupGet(x => x.Config).Returns(new AgentConfig { BackendDeviceId = id });
        var identity = new Mock<IDeviceIdentityManager>();
        identity.SetupGet(x => x.Identity).Returns(new DeviceIdentityData { LocalDeviceId = Guid.NewGuid(), BackendDeviceId = id });
        var hardware = new Mock<IHardwareMonitor>();
        hardware.Setup(x => x.CollectTelemetry(id, It.IsAny<string>())).Returns(() => new HeartbeatDto { DeviceId = id });
        var ipc = new Mock<ILockScreenIpcServer>();
        ipc.Setup(x => x.BroadcastMessageAsync(It.IsAny<string>(), It.IsAny<object?>())).Returns(Task.CompletedTask);
        ipc.Setup(x => x.GetObservation()).Returns(new LockScreenObservationSnapshot("UNKNOWN", false, true, DateTime.UtcNow));
        ipc.Setup(x => x.RequestCommandAsync(It.IsAny<string>(), It.IsAny<object?>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync(scenario == 1);
        var suspend = new Mock<IWindowsSuspend>();
        suspend.Setup(x => x.IsAllowed(It.IsAny<bool>())).Returns(scenario != 2);
        suspend.Setup(x => x.Suspend(It.IsAny<bool>())).Returns((scenario == 1, scenario == 1 ? 0 : 5));
        var power = new Mock<IWindowsPowerProcess>();
        power.Setup(x => x.RunAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>())).ReturnsAsync(scenario == 1 ? 0 : 5);
        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance, ipc.Object, suspend.Object, power.Object);
        var journal = new CommandJournal(directory.FullName);
        using var worker = new AgentWorkerService(config.Object, identity.Object, Mock.Of<IApiClient>(), hardware.Object,
            executor, ipc.Object, NullLogger<AgentWorkerService>.Instance,
            commandJournal: journal, orderingStoreDirectory: directory.FullName);
        typeof(AgentWorkerService).GetField("_connectionFactory", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(worker, (Func<HubConnection>)(() => Connect(DeviceToken(id), negotiate: true)));
        using var client = Client(UserToken(admin));

        async Task WaitForJournalDispositionAsync(Guid commandId)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var changes = Channel.CreateBounded<bool>(1);
            using var watcher = new FileSystemWatcher(directory.FullName, "command-journal.bin")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite
            };
            watcher.Changed += (_, _) => changes.Writer.TryWrite(true);
            watcher.Created += (_, _) => changes.Writer.TryWrite(true);
            watcher.Renamed += (_, _) => changes.Writer.TryWrite(true);
            watcher.EnableRaisingEvents = true;

            // The server can commit the result before the Agent marks the journal acknowledged.
            while ((await journal.GetPendingAcknowledgementsAsync(id)).Any(entry => entry.CommandId == commandId))
                await changes.Reader.ReadAsync(timeout.Token);
        }

        async Task<Guid> DispatchAsync(string? expectedInitialStatus = null)
        {
            using var response = await client.PostAsJsonAsync("/api/devices/commands/dispatch", new { deviceId = id, commandType });
            response.EnsureSuccessStatusCode();
            using var dispatch = await response.Content.ReadFromJsonAsync<JsonDocument>();
            if (expectedInitialStatus != null) Assert.Equal(expectedInitialStatus, dispatch!.RootElement.GetProperty("commandStatus").GetString());
            return dispatch!.RootElement.GetProperty("commandId").GetGuid();
        }
        try
        {
            var commandId = scenario == 3 ? await DispatchAsync("PENDING") : Guid.Empty;
            await ((Task)typeof(AgentWorkerService).GetMethod("EnsureSignalRConnectedAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(worker, [CancellationToken.None])!).WaitAsync(TimeSpan.FromSeconds(20));
            if (scenario != 3) commandId = await DispatchAsync();
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            DeviceCommand? command;
            var deadline = DateTime.UtcNow.AddSeconds(10);
            do { await Task.Delay(100); command = await db.DeviceCommands.AsNoTracking().SingleAsync(x => x.Id == commandId); }
            while (DateTime.UtcNow < deadline && command.CommandStatus is "PENDING" or "DISPATCHED" or "ACKNOWLEDGED");
            var expectedStatus = commandType == "GET_STATUS" ? "SUCCEEDED" : scenario == 2 ? "UNSUPPORTED" :
                scenario is 0 or 3 ? "FAILED" : commandType is "SHUTDOWN" or "RESTART" ? "SCHEDULED" : "UNKNOWN";
            Assert.Equal(expectedStatus, command.CommandStatus);
            if (commandType == "GET_STATUS")
            {
                using var result = JsonDocument.Parse(command.ResultPayload!);
                Assert.Equal(id, result.RootElement.GetProperty("deviceId").GetGuid());
                Assert.Equal("UNKNOWN", result.RootElement.GetProperty("lockScreen").GetProperty("state").GetString());
                hardware.Verify(x => x.CollectTelemetry(id, It.IsAny<string>()), Times.AtLeastOnce);
            }
            else Assert.False(string.IsNullOrEmpty(command.ErrorMessage));
            Assert.Single(await db.DeviceCommandLogs.AsNoTracking().Where(x => x.CommandId == commandId && x.EventType == expectedStatus).ToListAsync());
            await WaitForJournalDispositionAsync(commandId);
            if (scenario == 0)
            {
                // The server saves the outcome before the agent persists its acknowledgement.
                // Wait for that second write before checking whether replay changed the journal.
                var ackDeadline = DateTime.UtcNow.AddSeconds(5);
                var pending = true;
                while (pending && DateTime.UtcNow < ackDeadline)
                {
                    try { pending = (await new CommandJournal(directory.FullName).GetPendingAcknowledgementsAsync(id)).Any(x => x.CommandId == commandId); }
                    catch (IOException) { }
                    if (pending) await Task.Delay(25);
                }
                Assert.False(pending, "Agent did not persist the command acknowledgement.");
                var protectedJournal = await File.ReadAllBytesAsync(Path.Combine(directory.FullName, "command-journal.bin"));
                var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                hardware.Setup(x => x.CollectTelemetry(id, It.IsAny<string>())).Callback(() => barrier.TrySetResult())
                    .Returns(() => new HeartbeatDto { DeviceId = id });
                var clients = factory.Services.GetRequiredService<IHubContext<AgentHub>>().Clients.Group($"device_{id}");
                await clients.SendAsync("ReceiveCommand", new DeviceCommandDto { CommandId = command.Id, DeviceId = id,
                    CommandType = command.CommandType, Reason = command.Reason, ExpiresAtUtc = command.ExpiresAt });
                await clients.SendAsync("ReceiveCommand", new DeviceCommandDto { CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(),
                    CommandType = commandType, ExpiresAtUtc = DateTime.UtcNow.AddMinutes(1) });
                await clients.SendAsync("RequestHeartbeat");
                await barrier.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(protectedJournal, await File.ReadAllBytesAsync(Path.Combine(directory.FullName, "command-journal.bin")));
                var expired = new DeviceCommandDto { CommandId = Guid.NewGuid(), DeviceId = id, CommandType = commandType,
                    ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1) };
                var expiryBarrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                hardware.Setup(x => x.CollectTelemetry(id, It.IsAny<string>())).Callback(() => expiryBarrier.TrySetResult())
                    .Returns(() => new HeartbeatDto { DeviceId = id });
                await clients.SendAsync("ReceiveCommand", expired);
                await clients.SendAsync("RequestHeartbeat");
                await expiryBarrier.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var journalDeadline = DateTime.UtcNow.AddSeconds(5);
                var currentJournal = await File.ReadAllBytesAsync(Path.Combine(directory.FullName, "command-journal.bin"));
                while (DateTime.UtcNow < journalDeadline && protectedJournal.SequenceEqual(currentJournal))
                {
                    await Task.Delay(25);
                    currentJournal = await File.ReadAllBytesAsync(Path.Combine(directory.FullName, "command-journal.bin"));
                }
                Assert.False(protectedJournal.SequenceEqual(currentJournal));
                await WaitForJournalDispositionAsync(expired.CommandId);
                CommandAckDto? expiredResult = null;
                while (expiredResult == null && DateTime.UtcNow < journalDeadline)
                {
                    try { expiredResult = await new CommandJournal(directory.FullName).ExecuteOnceAsync(expired,
                        () => throw new InvalidOperationException("Expired command must not execute")); }
                    catch (IOException) { await Task.Delay(25); }
                }
                Assert.NotNull(expiredResult);
                Assert.Equal("EXPIRED", expiredResult.Status);
                if (commandType is "LOCK" or "UNLOCK")
                    ipc.Verify(x => x.RequestCommandAsync(commandType, It.IsAny<object?>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Once);
                if (commandType is "SHUTDOWN" or "RESTART")
                    power.Verify(x => x.RunAsync(commandType == "RESTART", It.IsAny<CancellationToken>()), Times.Once);
                if (commandType is "SLEEP" or "HIBERNATE")
                    suspend.Verify(x => x.Suspend(commandType == "HIBERNATE"), Times.Once);
            }
        }
        finally
        {
            await ((Task)typeof(AgentWorkerService).GetMethod("RetireConnectionAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(worker, null)!);
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task CommandAcknowledgement_RejectsCrossDeviceIdentityAndPreservesCommand()
    {
        var (owner, admin) = await SeedAsync(RegistrationStatuses.Approved);
        var (other, _) = await SeedAsync(RegistrationStatuses.Approved);
        using var adminClient = Client(UserToken(admin));
        await using var ownerHub = Connect(DeviceToken(owner));
        await ownerHub.StartAsync();
        await ownerHub.InvokeAsync("SendHeartbeat", new HeartbeatDto { DeviceId = owner });
        using var response = await adminClient.PostAsJsonAsync("/api/devices/commands/dispatch",
            new { deviceId = owner, commandType = CommandTypes.GetStatus });
        response.EnsureSuccessStatusCode();
        using var result = await response.Content.ReadFromJsonAsync<JsonDocument>();
        var commandId = result!.RootElement.GetProperty("commandId").GetGuid();
        using var otherClient = Client(DeviceToken(other));
        var ack = new CommandAckDto { DeviceId = owner, CommandId = commandId, Status = "SUCCEEDED" };
        Assert.Equal(HttpStatusCode.Forbidden, (await otherClient.PostAsJsonAsync("/api/devices/commands/ack", ack)).StatusCode);
        ack.DeviceId = other;
        Assert.Equal(HttpStatusCode.NotFound, (await otherClient.PostAsJsonAsync("/api/devices/commands/ack", ack)).StatusCode);
        using var history = await GetAsync(adminClient, $"/api/devices/commands/{owner}");
        var row = Assert.Single(history.RootElement.EnumerateArray());
        Assert.Equal("DISPATCHED", row.GetProperty("commandStatus").GetString());
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        Assert.Single(await db.SecurityEvents.AsNoTracking().Where(x => x.DeviceId == other && x.EventType == "COMMAND_ACK_IDENTITY_MISMATCH" && x.Outcome == "DENIED").ToListAsync());
        Assert.Single(await db.SecurityEvents.AsNoTracking().Where(x => x.DeviceId == other && x.EventType == "COMMAND_ACK_REJECTED" && x.Outcome == "DENIED").ToListAsync());
    }

    [Fact]
    public async Task BackgroundTimeout_PreservesUncertainOutcomesAndRejectsLateAcknowledgements()
    {
        var (deviceId, admin) = await SeedAsync(RegistrationStatuses.Approved);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var now = DateTime.UtcNow;
        DeviceCommand NewCommand(string status, string type) => new() {
            Id = Guid.NewGuid(), DeviceId = deviceId, RequestedBy = admin.Id, CommandType = type,
            CommandStatus = status, RequestedAt = now.AddMinutes(-2), ExpiresAt = now.AddSeconds(-1),
            DispatchedAt = status == "PENDING" ? null : now.AddMinutes(-1)
        };
        var pending = NewCommand("PENDING", "GET_STATUS");
        var dispatched = NewCommand("DISPATCHED", "LOCK");
        var scheduled = NewCommand("SCHEDULED", "SHUTDOWN");
        db.DeviceCommands.AddRange(pending, dispatched, scheduled);
        await db.SaveChangesAsync();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        List<DeviceCommand> rows;
        do
        {
            await Task.Delay(200);
            rows = await db.DeviceCommands.AsNoTracking().Where(x => x.DeviceId == deviceId).ToListAsync();
        } while (DateTime.UtcNow < deadline && rows.Any(x => x.CommandStatus is "PENDING" or "DISPATCHED" or "SCHEDULED"));
        Assert.Equal("EXPIRED", rows.Single(x => x.Id == pending.Id).CommandStatus);
        Assert.Equal("UNKNOWN", rows.Single(x => x.Id == dispatched.Id).CommandStatus);
        Assert.Equal("UNKNOWN", rows.Single(x => x.Id == scheduled.Id).CommandStatus);
        Assert.All(rows, x => Assert.NotNull(x.ErrorMessage));
        using var agent = Client(DeviceToken(deviceId));
        var response = await agent.PostAsJsonAsync("/api/devices/commands/ack", new CommandAckDto {
            DeviceId = deviceId, CommandId = scheduled.Id, Status = "SUCCEEDED" });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("UNKNOWN", (await db.DeviceCommands.AsNoTracking().SingleAsync(x => x.Id == scheduled.Id)).CommandStatus);
        Assert.Single(await db.SecurityEvents.AsNoTracking().Where(x => x.DeviceId == deviceId && x.EventType == "COMMAND_ACK_REJECTED" && x.Outcome == "DENIED").ToListAsync());
        var logs = await db.DeviceCommandLogs.AsNoTracking().Where(x => x.CommandId == pending.Id || x.CommandId == dispatched.Id || x.CommandId == scheduled.Id).ToListAsync();
        Assert.Equal(3, logs.Count);
        Assert.Single(logs, x => x.CommandId == pending.Id && x.EventType == "EXPIRED");
        Assert.Single(logs, x => x.CommandId == scheduled.Id && x.EventType == "UNKNOWN");
    }

    [Fact]
    public async Task Cleanup_FailsOnlyExpiredUnfinishedDispatches_AndIsIdempotent()
    {
        var (id, admin) = await SeedAsync(RegistrationStatuses.Approved);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var now = DateTime.UtcNow;
        DeviceCommand MakeCommand(string status, DateTime expires) => new()
        {
            Id = Guid.NewGuid(), DeviceId = id, RequestedBy = admin.Id, CommandType = CommandTypes.GetStatus,
            CommandStatus = status, RequestedAt = now.AddMinutes(-10), DispatchedAt = now.AddMinutes(-10),
            ExpiresAt = expires
        };
        var stuck = MakeCommand("DISPATCHED", now.AddMinutes(-5));
        var inFlight = MakeCommand("DISPATCHED", now.AddMinutes(5));
        var terminal = MakeCommand("SUCCEEDED", now.AddMinutes(-5));
        db.DeviceCommands.AddRange(stuck, inFlight, terminal);
        await db.SaveChangesAsync();

        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "fail_expired_dispatched_commands.sql"));
        await db.Database.ExecuteSqlRawAsync(sql);
        await db.Database.ExecuteSqlRawAsync(sql);
        db.ChangeTracker.Clear();
        Assert.Equal("FAILED", (await db.DeviceCommands.FindAsync(stuck.Id))!.CommandStatus);
        Assert.Equal("DISPATCHED", (await db.DeviceCommands.FindAsync(inFlight.Id))!.CommandStatus);
        Assert.Equal("SUCCEEDED", (await db.DeviceCommands.FindAsync(terminal.Id))!.CommandStatus);
        Assert.Single(db.DeviceCommandLogs, log => log.CommandId == stuck.Id && log.EventType == "FAILED");
        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task Tasks11To20_EnforcesRoleMatrixErrorsPowerSessionIsolationAndK03R01Lifecycle()
    {
        var (deviceId, admin) = await SeedAsync(RegistrationStatuses.Approved);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        await new GamingCafe.Api.Repositories.SystemSettingsRepository(db).SetSettingValueAsync("billing.tax_percent", "18");
        await new GamingCafe.Api.Repositories.SystemSettingsRepository(db).SetSettingValueAsync("billing.tax_method", "\"INCLUSIVE\"");

        using var anonymous = factory.CreateClient();
        var superAdminUser = await SeedUserAsync("SUPER_ADMIN");
        var staffUser = await SeedUserAsync("STAFF");
        using var superAdmin = Client(UserToken(superAdminUser, "SUPER_ADMIN"));
        using var staff = Client(UserToken(staffUser, "STAFF"));
        using var agentHttp = Client(DeviceToken(deviceId));

        // K04 / Task 11: Unauthorized (401) & Forbidden (403) enforcement on API routes
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/devices/commands/{deviceId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/devices/commands/dispatch",
            new { deviceId, commandType = CommandTypes.GetStatus })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/devices/commands/dispatch-bulk",
            new { deviceIds = new[] { deviceId }, commandType = CommandTypes.GetStatus })).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync("/api/devices/commands/dispatch",
            new { deviceId, commandType = CommandTypes.Lock })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agentHttp.GetAsync($"/api/devices/commands/{deviceId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agentHttp.PostAsJsonAsync("/api/devices/commands/dispatch",
            new { deviceId, commandType = CommandTypes.Lock })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync($"/api/devices/commands/{deviceId}")).StatusCode);

        // Task 15: 404 NotFound for unknown device ID on both GET and POST dispatch
        var missingDevice = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await superAdmin.GetAsync($"/api/devices/commands/{missingDevice}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await superAdmin.PostAsJsonAsync("/api/devices/commands/dispatch",
            new { deviceId = missingDevice, commandType = CommandTypes.GetStatus })).StatusCode);

        // Task 18 (K02): Active session conflicts (409) with disruptive power command, but permits non-disruptive GET_STATUS
        using var startRes = await superAdmin.PostAsJsonAsync("/api/sessions/start", new StartSessionRequestDto
        {
            DeviceId = deviceId, CustomerName = "K02 Guard", DurationMinutes = 30
        });
        startRes.EnsureSuccessStatusCode();
        var session = await startRes.Content.ReadFromJsonAsync<GamingSessionDto>();
        Assert.NotNull(session);
        Assert.Equal(HttpStatusCode.Conflict, (await superAdmin.PostAsJsonAsync("/api/devices/commands/dispatch",
            new { deviceId, commandType = CommandTypes.Restart })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await superAdmin.PostAsJsonAsync("/api/devices/commands/dispatch",
            new { deviceId, commandType = CommandTypes.GetStatus })).StatusCode);

        // End session, then verify Task 16/K02: unresolved RESTART blocks second SHUTDOWN (409) and blocks new session start (400)
        (await superAdmin.PostAsync($"/api/sessions/{session!.Id}/end", null)).EnsureSuccessStatusCode();
        using var restartRes = await superAdmin.PostAsJsonAsync("/api/devices/commands/dispatch",
            new { deviceId, commandType = CommandTypes.Restart, reason = "A02 lifecycle test" });
        restartRes.EnsureSuccessStatusCode();
        using var restartDoc = await restartRes.Content.ReadFromJsonAsync<JsonDocument>();
        var restartId = restartDoc!.RootElement.GetProperty("commandId").GetGuid();
        Assert.Equal("PENDING", restartDoc.RootElement.GetProperty("commandStatus").GetString());

        Assert.Equal(HttpStatusCode.Conflict, (await superAdmin.PostAsJsonAsync("/api/devices/commands/dispatch",
            new { deviceId, commandType = CommandTypes.Shutdown })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await superAdmin.PostAsJsonAsync("/api/sessions/start", new StartSessionRequestDto
        {
            DeviceId = deviceId, CustomerName = "Blocked By Power", DurationMinutes = 30
        })).StatusCode);

        // Task 19 & 20 (K03/R01): Device reconnect replays PENDING -> DISPATCHED -> ACKNOWLEDGED -> SUCCEEDED with JSON payload
        await using var hub = Connect(DeviceToken(deviceId));
        var replayed = new TaskCompletionSource<DeviceCommandDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sub = hub.On<DeviceCommandDto>("ReceiveCommand", cmd =>
        {
            if (cmd.CommandId == restartId) replayed.TrySetResult(cmd);
        });
        await hub.StartAsync();
        var deliveredCmd = await replayed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("RESTART", deliveredCmd.CommandType);

        await hub.InvokeAsync("AcknowledgeCommand", new CommandAckDto
        {
            DeviceId = deviceId,
            CommandId = restartId,
            Status = "ACKNOWLEDGED"
        });
        using (var midHistory = await GetAsync(staff, $"/api/devices/commands/{deviceId}"))
        {
            var midRow = midHistory.RootElement.EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == restartId);
            Assert.Equal("ACKNOWLEDGED", midRow.GetProperty("commandStatus").GetString());
            Assert.NotEqual(JsonValueKind.Null, midRow.GetProperty("acknowledgedAt").ValueKind);
            Assert.Equal(JsonValueKind.Null, midRow.GetProperty("completedAt").ValueKind);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await superAdmin.PostAsJsonAsync("/api/sessions/start", new StartSessionRequestDto
        {
            DeviceId = deviceId, CustomerName = "Still Blocked By Power", DurationMinutes = 30
        })).StatusCode);

        const string payload = "{\"exitCode\":0,\"scheduled\":false}";
        await hub.InvokeAsync("AcknowledgeCommand", new CommandAckDto
        {
            DeviceId = deviceId,
            CommandId = restartId,
            Status = "SUCCEEDED",
            ResultPayload = payload
        });
        using (var doneHistory = await GetAsync(staff, $"/api/devices/commands/{deviceId}"))
        {
            var doneRow = doneHistory.RootElement.EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == restartId);
            Assert.Equal("SUCCEEDED", doneRow.GetProperty("commandStatus").GetString());
            Assert.NotEqual(JsonValueKind.Null, doneRow.GetProperty("completedAt").ValueKind);
            using var parsedPayload = JsonDocument.Parse(doneRow.GetProperty("resultPayload").GetString()!);
            Assert.Equal(0, parsedPayload.RootElement.GetProperty("exitCode").GetInt32());
            Assert.False(parsedPayload.RootElement.GetProperty("scheduled").GetBoolean());
        }
    }

    [Fact]
    public async Task Task25_FailingCommandEndToEndAcceptance_AgentExecutorJournalToPostgresAndDistinctTerminalStatuses()
    {
        var (deviceId, admin) = await SeedAsync(RegistrationStatuses.Approved);
        var staffUser = await SeedUserAsync("STAFF");
        using var adminClient = Client(UserToken(admin, "ADMIN"));
        using var staffClient = Client(UserToken(staffUser, "STAFF"));
        var journalDir = Directory.CreateTempSubdirectory("gcms-t25-journal-");
        try
        {
            // 1. Admin submits LOCK while device is offline (queued as PENDING)
            using var dispatchRes = await adminClient.PostAsJsonAsync("/api/devices/commands/dispatch",
                new { deviceId, commandType = CommandTypes.Lock, reason = "Task 25 acceptance check" });
            dispatchRes.EnsureSuccessStatusCode();
            using var dispatchDoc = await dispatchRes.Content.ReadFromJsonAsync<JsonDocument>();
            var lockId = dispatchDoc!.RootElement.GetProperty("commandId").GetGuid();
            Assert.Equal("PENDING", dispatchDoc.RootElement.GetProperty("commandStatus").GetString());

            // 2. Real Agent journal + CommandExecutor (LockScreen IPC unavailable) + SignalR AgentHub
            var suspendMock = new Moq.Mock<GamingCafe.ClientAgent.Commands.IWindowsSuspend>();
            suspendMock.Setup(s => s.IsAllowed(true)).Returns(false);
            var executor = new GamingCafe.ClientAgent.Commands.CommandExecutor(
                Microsoft.Extensions.Logging.Abstractions.NullLogger<GamingCafe.ClientAgent.Commands.CommandExecutor>.Instance,
                ipcServer: null,
                suspend: suspendMock.Object);
            var journal = new GamingCafe.ClientAgent.Commands.CommandJournal(journalDir.FullName);

            var lockDelivered = new TaskCompletionSource<DeviceCommandDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            var hibernateDelivered = new TaskCompletionSource<DeviceCommandDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var hub = Connect(DeviceToken(deviceId));
            using var sub = hub.On<DeviceCommandDto>("ReceiveCommand", cmd =>
            {
                if (cmd.CommandId == lockId) lockDelivered.TrySetResult(cmd);
                else hibernateDelivered.TrySetResult(cmd);
            });
            await hub.StartAsync();

            var receivedLock = await lockDelivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var executorRuns = 0;

            // 3. Journal acknowledges receipt BEFORE execution; receipt is NOT treated as success
            var releaseExecution = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var receiptSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var runTask = journal.ExecuteOnceAsync(receivedLock, async () =>
            {
                Interlocked.Increment(ref executorRuns);
                await hub.InvokeAsync("AcknowledgeCommand", new CommandAckDto
                {
                    CommandId = receivedLock.CommandId,
                    DeviceId = receivedLock.DeviceId,
                    Status = "ACKNOWLEDGED"
                });
                receiptSent.TrySetResult();
                await releaseExecution.Task;
                return await executor.ExecuteCommandAsync(receivedLock);
            });

            try
            {
                await receiptSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
                using (var midDoc = await GetAsync(staffClient, $"/api/devices/commands/{deviceId}"))
                {
                    var row = midDoc.RootElement.EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == lockId);
                    Assert.Equal("ACKNOWLEDGED", row.GetProperty("commandStatus").GetString());
                    Assert.NotEqual(JsonValueKind.Null, row.GetProperty("acknowledgedAt").ValueKind);
                    Assert.Equal(JsonValueKind.Null, row.GetProperty("completedAt").ValueKind);
                }
            }
            finally
            {
                releaseExecution.TrySetResult();
                await runTask;
            }

            // 4-5. Agent executes failing LOCK and backend persists FAILED + real error details
            var failedAck = await runTask;
            Assert.Equal("FAILED", failedAck.Status);
            Assert.Equal("Lock screen communication is unavailable.", failedAck.ErrorMessage);
            await hub.InvokeAsync("AcknowledgeCommand", failedAck);

            using (var failDoc = await GetAsync(staffClient, $"/api/devices/commands/{deviceId}"))
            {
                var row = failDoc.RootElement.EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == lockId);
                Assert.Equal("FAILED", row.GetProperty("commandStatus").GetString());
                Assert.Equal("Lock screen communication is unavailable.", row.GetProperty("errorMessage").GetString());
                Assert.NotEqual(JsonValueKind.Null, row.GetProperty("acknowledgedAt").ValueKind);
                Assert.NotEqual(JsonValueKind.Null, row.GetProperty("completedAt").ValueKind);
            }

            // 7. Distinct UNSUPPORTED, REJECTED, and EXPIRED statuses in PostgreSQL
            using var unsupRes = await adminClient.PostAsJsonAsync("/api/devices/commands/dispatch",
                new { deviceId, commandType = CommandTypes.Hibernate });
            unsupRes.EnsureSuccessStatusCode();
            using var unsupDoc = await unsupRes.Content.ReadFromJsonAsync<JsonDocument>();
            var unsupId = unsupDoc!.RootElement.GetProperty("commandId").GetGuid();
            var receivedHibernate = await hibernateDelivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var unsupAck = await journal.ExecuteOnceAsync(receivedHibernate, () => executor.ExecuteCommandAsync(receivedHibernate));
            Assert.Equal("UNSUPPORTED", unsupAck.Status);
            await hub.InvokeAsync("AcknowledgeCommand", unsupAck);

            using var rejRes = await adminClient.PostAsJsonAsync("/api/devices/commands/dispatch",
                new { deviceId, commandType = CommandTypes.Unlock });
            rejRes.EnsureSuccessStatusCode();
            using var rejDoc = await rejRes.Content.ReadFromJsonAsync<JsonDocument>();
            var rejId = rejDoc!.RootElement.GetProperty("commandId").GetGuid();
            await hub.InvokeAsync("AcknowledgeCommand", new CommandAckDto
            {
                CommandId = rejId, DeviceId = deviceId, Status = "REJECTED", ErrorMessage = "Policy rejected"
            });

            using var expScope = factory.Services.CreateScope();
            var expDb = expScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var expId = Guid.NewGuid();
            expDb.DeviceCommands.Add(new DeviceCommand
            {
                Id = expId, DeviceId = deviceId, RequestedBy = admin.Id, CommandType = CommandTypes.GetStatus,
                CommandStatus = "DISPATCHED", RequestedAt = DateTime.UtcNow.AddMinutes(-10),
                DispatchedAt = DateTime.UtcNow.AddMinutes(-10), ExpiresAt = DateTime.UtcNow.AddMinutes(1)
            });
            await expDb.SaveChangesAsync();
            using var expAgent = Client(DeviceToken(deviceId));
            // The Agent's non-execution result commits first. A later conflicting success cannot replace it.
            Assert.Equal(HttpStatusCode.OK, (await expAgent.PostAsJsonAsync("/api/devices/commands/ack",
                new CommandAckDto { CommandId = expId, DeviceId = deviceId, Status = "EXPIRED", ErrorMessage = "Expired before execution." })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await expAgent.PostAsJsonAsync("/api/devices/commands/ack",
                new CommandAckDto { CommandId = expId, DeviceId = deviceId, Status = "SUCCEEDED" })).StatusCode);

            using (var distinctDoc = await GetAsync(staffClient, $"/api/devices/commands/{deviceId}"))
            {
                var statuses = distinctDoc.RootElement.EnumerateArray().ToDictionary(
                    r => r.GetProperty("id").GetGuid(),
                    r => r.GetProperty("commandStatus").GetString());
                Assert.Equal("FAILED", statuses[lockId]);
                Assert.Equal("UNSUPPORTED", statuses[unsupId]);
                Assert.Equal("REJECTED", statuses[rejId]);
                Assert.Equal("EXPIRED", statuses[expId]);
            }

            // 8. Reconnect + journal replay does not re-execute or alter FAILED state
            await hub.InvokeAsync("ReplayOutstandingCommands");
            var replayAck = await journal.ExecuteOnceAsync(receivedLock, () =>
            {
                Interlocked.Increment(ref executorRuns);
                return executor.ExecuteCommandAsync(receivedLock);
            });
            Assert.Equal("FAILED", replayAck.Status);
            Assert.Equal(1, executorRuns);
        }
        finally { journalDir.Delete(true); }
    }

    [Fact]
    public async Task RevokedDevice_AuthorizedReenrollment_RestoresCustomStationAssociation_AndReauthenticates()
    {
        using var rsaOld = System.Security.Cryptography.RSA.Create(2048);
        var reqOld = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            "CN=GamingCafe-Device-PC02-REC", rsaOld,
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        using var certOld = reqOld.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(2));
        var oldThumb = certOld.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);

        var code = "PC-02-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        Guid deviceId;
        User admin;
        using (var anon = factory.CreateClient())
        {
            var reg = await RegisterAsync(anon, new DeviceRegistrationRequestDto
            {
                DeviceCode = code,
                DisplayName = "PC-02",
                Hostname = "PC-02-HOST",
                CertificateThumbprint = oldThumb,
                CertificateSerialNumber = certOld.SerialNumber,
                CertificateSubject = certOld.Subject,
                PublicKeyPem = rsaOld.ExportSubjectPublicKeyInfoPem()
            });
            deviceId = reg.BackendDeviceId;
        }

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            admin = new User
            {
                Id = Guid.NewGuid(),
                Username = "adm-" + Guid.NewGuid().ToString("N")[..8],
                PasswordHash = "unused-in-token-test",
                IsActive = true
            };
            db.Users.Add(admin);
            await db.SaveChangesAsync();
        }

        using var adminClient = Client(UserToken(admin));
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsync($"/api/devices/approvals/{deviceId}/approve?enrollmentRevision=1", null)).StatusCode);

        // Replace the auto-provisioned station with an operator-created station. Its
        // ID deliberately differs from the device ID, which is the shape that
        // previously lost its assignment after revoke and re-enrollment.
        var customStationId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var autoStation = await db.Stations.SingleAsync(s => s.Id == deviceId);
            autoStation.DeviceId = null;
            await db.SaveChangesAsync();

            db.Stations.Add(new Station
            {
                Id = customStationId,
                BranchId = autoStation.BranchId,
                Code = "PC02-CUSTOM-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
                DisplayName = "PC-02 Custom Station",
                StationType = "PC_HIGH_END",
                NeedsTypeReview = false,
                IsActive = true,
                DeviceId = deviceId,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsync($"/api/devices/approvals/{deviceId}/revoke", null)).StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            Assert.Null((await db.Stations.SingleAsync(s => s.Id == customStationId)).DeviceId);
        }

        // Old key cannot challenge/login or re-register while REVOKED
        using (var anon = factory.CreateClient())
        {
            using var revokedChal = await anon.PostAsJsonAsync("/api/auth/device/challenge", new DeviceAuthChallengeRequestDto
            {
                DeviceId = deviceId,
                DeviceCode = code,
                CertificateThumbprint = oldThumb
            });
            Assert.Equal(HttpStatusCode.Unauthorized, revokedChal.StatusCode);

            using var blockedReg = await anon.PostAsJsonAsync("/api/devices/register", new DeviceRegistrationRequestDto
            {
                DeviceCode = code,
                DisplayName = "PC-02",
                CertificateThumbprint = oldThumb,
                CertificateSubject = certOld.Subject
            });
            Assert.Equal(HttpStatusCode.Conflict, blockedReg.StatusCode);
        }

        // 1. Admin authorizes controlled re-enrollment
        using var unlockRes = await adminClient.PostAsync($"/api/devices/approvals/{deviceId}/authorize-reenroll", null);
        Assert.Equal(HttpStatusCode.OK, unlockRes.StatusCode);
        var unlockDto = await unlockRes.Content.ReadFromJsonAsync<DeviceReenrollmentAuthorizeResponseDto>();
        Assert.Equal(RegistrationStatuses.Pending, unlockDto!.RegistrationStatus);
        Assert.Equal(2, unlockDto.EnrollmentRevision);

        using (var anon = factory.CreateClient())
        {
            // Poll explicitly reports ReenrollmentAuthorized
            var pollBeforeSubmit = await anon.GetFromJsonAsync<DeviceApprovalStatusDto>(
                $"/api/devices/status/poll?deviceId={deviceId}&deviceCode={Uri.EscapeDataString(code)}");
            Assert.Equal(RegistrationStatuses.Pending, pollBeforeSubmit!.RegistrationStatus);
            Assert.Equal(CredentialStatuses.Revoked, pollBeforeSubmit.CredentialStatus);
            Assert.Equal(2, pollBeforeSubmit.EnrollmentRevision);
            Assert.True(pollBeforeSubmit.ReenrollmentAuthorized);

            // Reusing the old revoked thumbprint is rejected cleanly (never bypasses rotation)
            using var reusedKeyReg = await anon.PostAsJsonAsync("/api/devices/register", new DeviceRegistrationRequestDto
            {
                DeviceCode = code,
                DisplayName = "PC-02",
                CertificateThumbprint = oldThumb,
                CertificateSubject = certOld.Subject
            });
            Assert.Equal(HttpStatusCode.Conflict, reusedKeyReg.StatusCode);
        }

        // Premature approval before client replacement key arrives must not auto-approve
        using var prematureApprove = await adminClient.PostAsync($"/api/devices/approvals/{deviceId}/approve?enrollmentRevision=2", null);
        Assert.Equal(HttpStatusCode.Conflict, prematureApprove.StatusCode);
        var prematureBody = await prematureApprove.Content.ReadAsStringAsync();
        Assert.Contains("replacement certificate", prematureBody, StringComparison.OrdinalIgnoreCase);

        // 2. Existing Client rotates keypair (keeping same DeviceCode) and submits re-enrollment
        using var rsaNew = System.Security.Cryptography.RSA.Create(2048);
        var reqNew = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            $"CN=GamingCafe-Device-{code}", rsaNew,
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        using var certNew = reqNew.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(2));
        var newThumb = certNew.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);

        await using var dashboard = Connect(UserToken(admin));
        var changed = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        dashboard.On<JsonElement>("DeviceEnrollmentChanged", evt =>
        {
            if (evt.TryGetProperty("deviceId", out var did) && did.GetGuid() == deviceId)
                changed.TrySetResult(deviceId);
        });
        await dashboard.StartAsync();

        using (var anon = factory.CreateClient())
        {
            var reReg = await RegisterAsync(anon, new DeviceRegistrationRequestDto
            {
                DeviceCode = code,
                DisplayName = "PC-02 Recovered",
                Hostname = "PC-02-HOST",
                CertificateThumbprint = newThumb,
                CertificateSerialNumber = certNew.SerialNumber,
                CertificateSubject = certNew.Subject,
                PublicKeyPem = rsaNew.ExportSubjectPublicKeyInfoPem()
            });
            Assert.Equal(deviceId, reReg.BackendDeviceId);
            Assert.Equal(RegistrationStatuses.Pending, reReg.RegistrationStatus);

            var pollPending = await anon.GetFromJsonAsync<DeviceApprovalStatusDto>(
                $"/api/devices/status/poll?deviceId={deviceId}&deviceCode={Uri.EscapeDataString(code)}");
            Assert.Equal(RegistrationStatuses.Pending, pollPending!.RegistrationStatus);
            Assert.Equal(CredentialStatuses.Pending, pollPending.CredentialStatus);
            Assert.False(pollPending.ReenrollmentAuthorized);
        }

        Assert.Equal(deviceId, await changed.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        using var pendingList = await GetAsync(adminClient, "/api/devices/approvals/pending");
        var pendingItem = Assert.Single(pendingList.RootElement.EnumerateArray(), row => row.GetProperty("id").GetGuid() == deviceId);
        Assert.False(pendingItem.GetProperty("awaitingClientReenrollment").GetBoolean());
        Assert.Equal(newThumb, pendingItem.GetProperty("thumbprint").GetString());

        // 3. Admin approves revision 2 -> Credential issuance + Device authentication + Station history intact
        Assert.Equal(HttpStatusCode.OK,
            (await adminClient.PostAsync($"/api/devices/approvals/{deviceId}/approve?enrollmentRevision=2", null)).StatusCode);

        string accessToken;
        using (var anon = factory.CreateClient())
        {
            using var chalRes = await anon.PostAsJsonAsync("/api/auth/device/challenge", new DeviceAuthChallengeRequestDto
            {
                DeviceId = deviceId,
                DeviceCode = code,
                CertificateThumbprint = newThumb
            });
            chalRes.EnsureSuccessStatusCode();
            var chalDto = await chalRes.Content.ReadFromJsonAsync<DeviceAuthChallengeResponseDto>();

            var sig = Convert.ToHexString(rsaNew.SignData(
                System.Text.Encoding.UTF8.GetBytes(chalDto!.Challenge),
                System.Security.Cryptography.HashAlgorithmName.SHA256,
                System.Security.Cryptography.RSASignaturePadding.Pkcs1));
            using var loginRes = await anon.PostAsJsonAsync("/api/auth/device/login", new DeviceAuthRequestDto
            {
                DeviceId = deviceId,
                DeviceCode = code,
                CertificateThumbprint = newThumb,
                Challenge = chalDto.Challenge,
                ChallengeSignature = sig,
                CertificateBase64 = Convert.ToBase64String(certNew.RawData)
            });
            loginRes.EnsureSuccessStatusCode();
            var authDto = await loginRes.Content.ReadFromJsonAsync<DeviceAuthResponseDto>();
            accessToken = authDto!.AccessToken;
            Assert.False(string.IsNullOrWhiteSpace(accessToken));
        }

        await using var agentHub = Connect(accessToken);
        await agentHub.StartAsync();
        Assert.Equal(HubConnectionState.Connected, agentHub.State);

        using (var verifyScope = factory.Services.CreateScope())
        {
            var verifyDb = verifyScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var station = await verifyDb.Stations.AsNoTracking().SingleAsync(s => s.Id == customStationId);
            Assert.Equal(deviceId, station.DeviceId);
            Assert.Equal("PC_HIGH_END", station.StationType);
            Assert.False(station.NeedsTypeReview);
            Assert.Contains(await verifyDb.AuditLogs.AsNoTracking().ToListAsync(), log =>
                log.Action == "STATION_ASSIGNMENT_RESTORED_AFTER_REENROLLMENT" && log.TargetId == customStationId);
            var creds = await verifyDb.DeviceCredentials.AsNoTracking().Where(c => c.DeviceId == deviceId).ToListAsync();
            Assert.Contains(creds, c => c.CertificateThumbprint == oldThumb && c.CredentialStatus == CredentialStatuses.Revoked);
            Assert.Contains(creds, c => c.CertificateThumbprint == newThumb && c.CredentialStatus == CredentialStatuses.Active);
        }

        // The restored custom station must satisfy the production session-start
        // guard, then remain usable through a normal end operation.
        using var start = await adminClient.PostAsJsonAsync("/api/sessions/start", new
        {
            deviceId,
            customerName = "Re-enrollment regression guest",
            durationMinutes = 30
        });
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        using var started = await start.Content.ReadFromJsonAsync<JsonDocument>();
        var sessionId = started!.RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsync($"/api/sessions/{sessionId}/end", null)).StatusCode);
    }

    private static async Task<JsonDocument> GetAsync(HttpClient client, string route)
        => (await client.GetFromJsonAsync<JsonDocument>(route))!;

    private HubConnection Connect(string token, bool negotiate = false) => new HubConnectionBuilder()
        .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/agent"), options =>
        {
            options.Transports = HttpTransportType.WebSockets;
            options.SkipNegotiation = !negotiate;
            if (negotiate)
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            }
            options.WebSocketFactory = async (context, ct) =>
            {
                var socket = factory.Server.CreateWebSocketClient();
                socket.ConfigureRequest = request => request.Headers.Authorization = $"Bearer {token}";
                return await socket.ConnectAsync(context.Uri, ct);
            };
        }).Build();

    private HttpClient Client(string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private IJwtTokenService Tokens => factory.Services.GetRequiredService<IJwtTokenService>();
    private string UserToken(User user, string role = "ADMIN")
    {
        // Roles are authoritative from the database, so align the stored role with the one being exercised.
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        return IntegrationTestUser.TokenAsync(db, Tokens, user, role).GetAwaiter().GetResult();
    }
    private string DeviceToken(Guid id) => Tokens.GenerateDeviceToken(new Device { Id = id, DeviceCode = id.ToString("N") }, Thumbprint(id));

    private async Task<User> SeedUserAsync(string role)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        return await IntegrationTestUser.CreateAsync(db, role);
    }

    private async Task<(Guid Id, User Admin)> SeedAsync(string status, string adminRole = "ADMIN")
    {
        var id = Guid.NewGuid();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var admin = new User
        {
            Id = Guid.NewGuid(), Username = id.ToString("N"),
            PasswordHash = "unused-in-token-test", IsActive = true
        };
        db.Users.Add(admin);
        db.Devices.Add(new Device
        {
            Id = id, DeviceCode = id.ToString("N"), DisplayName = "Test station", RegistrationStatus = status
        });
        db.DeviceCredentials.Add(new DeviceCredential
        {
            DeviceId = id, CertificateThumbprint = Thumbprint(id), CertificateSerialNumber = id.ToString("N"),
            CredentialStatus = status == RegistrationStatuses.Approved ? CredentialStatuses.Active : CredentialStatuses.Pending
        });
        await db.SaveChangesAsync();
        await IntegrationTestUser.AttachRoleAsync(db, admin, adminRole);
        return (id, admin);
    }
}
