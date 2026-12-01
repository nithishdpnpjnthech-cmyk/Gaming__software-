using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using GamingCafe.ClientAgent.Agent;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.Hardware;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.ClientAgent.Security;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.Agent.Tests;

public class Phase2To7Tests
{
    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;
        public int CallCount { get; private set; }

        public StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return _handler(request, cancellationToken);
        }
    }

    private static IAgentConfigurationStore CreateMemoryConfigStore()
    {
        var mock = new Mock<IAgentConfigurationStore>();
        mock.Setup(c => c.Config).Returns(new AgentConfig { ServerHost = "127.0.0.1", ServerPort = 5022 });
        return mock.Object;
    }

    // --- Phase 2: AgentWorkerService safe extension handler ---
    [Fact]
    public async Task Worker_HandleExtensionRequested_SafelyHandlesInvalidSessionDisconnectedAndCancelled()
    {
        var ipcMock = new Mock<ILockScreenIpcServer>();
        var worker = new AgentWorkerService(
            CreateMemoryConfigStore(),
            new Mock<IDeviceIdentityManager>().Object,
            new Mock<IApiClient>().Object,
            new Mock<IHardwareMonitor>().Object,
            new Mock<ICommandExecutor>().Object,
            ipcMock.Object,
            NullLogger<AgentWorkerService>.Instance);

        (await worker.HandleExtensionRequestedAsync(0)).Should().BeFalse();
        (await worker.HandleExtensionRequestedAsync(30)).Should().BeFalse();

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        (await worker.HandleExtensionRequestedAsync(30, cts.Token)).Should().BeFalse();
    }

    // --- Phase 3: ApiClient HTTP status codes, timeout, network error, cancellation ---
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task ApiClient_DoesNotRetryPermanentClientErrors(HttpStatusCode code)
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(code)
        {
            Content = new StringContent("{\"message\":\"error\"}", Encoding.UTF8, "application/json")
        }));
        var client = new ApiClient(new HttpClient(handler), CreateMemoryConfigStore(), NullLogger<ApiClient>.Instance);

        var res = await client.PollApprovalStatusAsync(Guid.NewGuid(), "PC-1");
        res.Should().BeNull();
        handler.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task ApiClient_RetriesTransient500OnGetAndReturns200OnRecovery()
    {
        int calls = 0;
        var handler = new StubHttpHandler((_, _) =>
        {
            calls++;
            if (calls == 1)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));

            var dto = new ServerHealthResponseDto { Status = "Healthy", DatabaseConnected = true };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(dto), Encoding.UTF8, "application/json")
            });
        });

        var client = new ApiClient(new HttpClient(handler), CreateMemoryConfigStore(), NullLogger<ApiClient>.Instance);
        var res = await client.TestConnectionAsync("http://127.0.0.1:5022");

        res.Should().NotBeNull();
        res!.Status.Should().Be("Healthy");
        handler.CallCount.Should().Be(2);
    }

    [Fact]
    public async Task ApiClient_HandlesNetworkFailureTimeoutAndCancellation()
    {
        var netHandler = new StubHttpHandler((_, _) => throw new HttpRequestException("Connection refused"));
        var netClient = new ApiClient(new HttpClient(netHandler), CreateMemoryConfigStore(), NullLogger<ApiClient>.Instance);
        (await netClient.RegisterDeviceAsync(new DeviceRegistrationRequestDto())).Should().BeNull();

        var timeoutHandler = new StubHttpHandler((_, _) => throw new TaskCanceledException("Request timed out"));
        var timeoutClient = new ApiClient(new HttpClient(timeoutHandler), CreateMemoryConfigStore(), NullLogger<ApiClient>.Instance);
        (await timeoutClient.RegisterDeviceAsync(new DeviceRegistrationRequestDto())).Should().BeNull();

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            netClient.TestConnectionAsync("http://127.0.0.1:5022", cts.Token));
    }

    // --- Phase 4: SessionStateStore ---
    [Fact]
    public async Task SessionStateStore_PersistsActiveClearsExpiredAndHandlesCorrupt()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gcms_sess_{Guid.NewGuid():N}.json");
        try
        {
            var store = new SessionStateStore(NullLogger<SessionStateStore>.Instance, path);
            (await store.LoadValidAsync()).Should().BeNull();

            var sid = Guid.NewGuid();
            await store.SaveAsync(new PersistedSessionState
            {
                SessionId = sid,
                SessionStatus = "ACTIVE",
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(30)
            });

            var loaded = await store.LoadValidAsync();
            loaded.Should().NotBeNull();
            loaded!.SessionId.Should().Be(sid);

            // Expired session must be cleared
            (await store.LoadValidAsync(DateTime.UtcNow.AddHours(2))).Should().BeNull();
            File.Exists(path).Should().BeFalse();

            // Corrupt JSON must be cleared safely
            await File.WriteAllTextAsync(path, "{corrupt_json");
            (await store.LoadValidAsync()).Should().BeNull();
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // --- Phase 5: AgentConfigurationStore ---
    [Fact]
    public async Task AgentConfigStore_AtomicSaveValidationAndCorruptRecovery()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gcms_cfg_{Guid.NewGuid():N}.json");
        try
        {
            var store = new AgentConfigurationStore(NullLogger<AgentConfigurationStore>.Instance, path);
            await store.LoadAsync();
            store.Config.ServerPort.Should().Be(5022);

            await Assert.ThrowsAsync<ArgumentException>(() =>
                store.SaveAsync(new AgentConfig { ServerHost = "", ServerPort = 99999 }));

            await store.SaveAsync(new AgentConfig { ServerHost = "10.0.0.5", ServerPort = 5055, HeartbeatIntervalSeconds = 10 });
            var store2 = new AgentConfigurationStore(NullLogger<AgentConfigurationStore>.Instance, path);
            await store2.LoadAsync();
            store2.Config.ServerHost.Should().Be("10.0.0.5");
            store2.Config.ServerPort.Should().Be(5055);

            await File.WriteAllTextAsync(path, "{bad");
            await store2.LoadAsync();
            store2.Config.ServerPort.Should().Be(5022);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // --- Phase 6: HardwareMonitor ---
    [Fact]
    public void HardwareMonitor_DoesNotFabricateGpuOrSystemUser_AndHandlesResolverErrors()
    {
        var monitor = new HardwareMonitor(
            activeUserResolver: () => null,
            systemCpuResolver: () => throw new InvalidOperationException("Counter unavailable"));

        var hb = monitor.CollectTelemetry(Guid.NewGuid(), "1.0.0");
        hb.GpuName.Should().BeNull();
        hb.GpuUsagePercent.Should().BeNull();
        hb.ActiveWindowsUser.Should().BeNull();
        hb.CpuUsagePercent.Should().BeNull();
    }

    // --- Phase 7: Agent ACK validation ---
    [Fact]
    public void Worker_ValidateHeartbeatAck_RejectsNullMismatchedAndRejected()
    {
        var worker = new AgentWorkerService(
            CreateMemoryConfigStore(),
            new Mock<IDeviceIdentityManager>().Object,
            new Mock<IApiClient>().Object,
            new Mock<IHardwareMonitor>().Object,
            new Mock<ICommandExecutor>().Object,
            new Mock<ILockScreenIpcServer>().Object,
            NullLogger<AgentWorkerService>.Instance);

        var devId = Guid.NewGuid();
        var sent = new HeartbeatDto { DeviceId = devId, SequenceNumber = 5 };

        worker.ValidateHeartbeatAck(sent, null).Should().BeFalse();
        worker.ValidateHeartbeatAck(sent, new HeartbeatAckDto { DeviceId = Guid.NewGuid(), SequenceNumber = 5, Accepted = true }).Should().BeFalse();
        worker.ValidateHeartbeatAck(sent, new HeartbeatAckDto { DeviceId = devId, SequenceNumber = 4, Accepted = true }).Should().BeFalse();
        worker.ValidateHeartbeatAck(sent, new HeartbeatAckDto { DeviceId = devId, SequenceNumber = 5, Accepted = false, Status = "DUPLICATE" }).Should().BeFalse();
        worker.ValidateHeartbeatAck(sent, new HeartbeatAckDto { DeviceId = devId, SequenceNumber = 5, Accepted = true, Status = "ACCEPTED" }).Should().BeTrue();
    }
}
