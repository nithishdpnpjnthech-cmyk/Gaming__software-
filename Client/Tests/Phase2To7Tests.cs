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
    public async Task Worker_ExtensionEventSafelyHandlesDisconnectedSession()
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

        var handler = (Func<int, Task>)Delegate.CreateDelegate(typeof(Func<int, Task>), worker,
            typeof(AgentWorkerService).GetMethod("HandleExtensionRequestAsync",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!);
        await handler(0);
        await handler(30);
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
    public async Task ApiClient_ReturnsNullOnTransientHealthFailureAndReadsOnNextProbe()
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
        (await client.TestConnectionAsync("https://127.0.0.1:5022")).Should().BeNull();
        var res = await client.TestConnectionAsync("https://127.0.0.1:5022");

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

    // Session recovery uses an authenticated server response.
    [Fact]
    public void SessionRecovery_UnlocksOnlyForActiveSessionsWithRemainingTime()
    {
        AgentWorkerService.GetRecoveryAction(null).Should().Be("LOCK");
        AgentWorkerService.GetRecoveryAction(new ClientSessionNotificationDto
            { SessionStatus = "ACTIVE", RemainingSeconds = 60 }).Should().Be("UNLOCK");
        AgentWorkerService.GetRecoveryAction(new ClientSessionNotificationDto
            { SessionStatus = "ACTIVE", RemainingSeconds = 0 }).Should().Be("LOCK");
        AgentWorkerService.GetRecoveryAction(new ClientSessionNotificationDto
            { SessionStatus = "PAUSED", RemainingSeconds = 60 }).Should().Be("PAUSE");
    }

    // --- Phase 5: AgentConfigurationStore ---
    [Fact]
    public async Task AgentConfigStore_AtomicSaveValidationAndCorruptRecovery()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gcms_cfg_{Guid.NewGuid():N}.json");
        try
        {
            var store = new AgentConfigurationStore(path);
            await store.LoadAsync();
            store.Config.ServerPort.Should().Be(5022);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                store.SaveAsync(new AgentConfig { ServerHost = "", ServerPort = 99999 }));

            await store.SaveAsync(new AgentConfig { ServerHost = "10.0.0.5", ServerPort = 5055, HeartbeatIntervalSeconds = 10 });
            var store2 = new AgentConfigurationStore(path);
            await store2.LoadAsync();
            store2.Config.ServerHost.Should().Be("10.0.0.5");
            store2.Config.ServerPort.Should().Be(5055);

            await File.WriteAllTextAsync(path, "{bad");
            await Assert.ThrowsAsync<InvalidOperationException>(() => store2.LoadAsync());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // --- Phase 6: HardwareMonitor ---
    [Fact]
    public void HardwareMonitor_LeavesUnsupportedMeasurementsUnavailable()
    {
        // The monitor reads real hardware on Windows, so the contract is: a measurement is either
        // genuinely reported (valid range, non-empty text) or null. It is never a placeholder such as
        // 0, "" or "Unknown". Where the platform cannot supply it (non-Windows) every measurement is null.
        var monitor = new HardwareMonitor();

        var hb = monitor.CollectTelemetry(Guid.NewGuid(), "1.0.0");
        if (!OperatingSystem.IsWindows())
        {
            hb.GpuName.Should().BeNull();
            hb.GpuUsagePercent.Should().BeNull();
            hb.ActiveWindowsUser.Should().BeNull();
            hb.CpuUsagePercent.Should().BeNull();
            return;
        }

        if (hb.GpuName is not null) hb.GpuName.Should().NotBeNullOrWhiteSpace();
        if (hb.ActiveWindowsUser is not null) hb.ActiveWindowsUser.Should().NotBeNullOrWhiteSpace();
        if (hb.GpuUsagePercent is { } gpu) gpu.Should().BeInRange(0, 100);
        if (hb.CpuUsagePercent is { } cpu) cpu.Should().BeInRange(0, 100);
    }

    // --- Phase 7: Agent ACK validation ---
    [Fact]
    public void Worker_ValidateHeartbeatAck_RejectsNullMismatchedAndRejected()
    {
        AgentWorkerService.IsAcceptedHeartbeat(5, null).Should().BeFalse();
        AgentWorkerService.IsAcceptedHeartbeat(5, new HeartbeatAckDto { SequenceNumber = 4, Accepted = true }).Should().BeFalse();
        AgentWorkerService.IsAcceptedHeartbeat(5, new HeartbeatAckDto { SequenceNumber = 5, Accepted = false }).Should().BeFalse();
        AgentWorkerService.IsAcceptedHeartbeat(5, new HeartbeatAckDto { SequenceNumber = 5, Accepted = true }).Should().BeTrue();
    }
}
