using System.Text.Json;
using FluentAssertions;
using GamingCafe.ClientAgent.Agent;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.LockScreen.Services;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace GamingCafe.Agent.Tests;

public class BatchBCommandExecutionTests
{
    [Fact]
    public async Task CommandExecutor_ConfirmsLockAndUnlockWhenVerifiedOverlayObservationMatches()
    {
        var observedAt = DateTime.UtcNow;
        var ipc = new Mock<ILockScreenIpcServer>();
        ipc.Setup(x => x.RequestCommandAsync("LOCK", It.IsAny<object?>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        ipc.Setup(x => x.RequestCommandAsync("UNLOCK", It.IsAny<object?>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        ipc.SetupSequence(x => x.GetObservation())
            .Returns(new LockScreenObservationSnapshot("LOCKED", false, true, observedAt, OverlayVerified: true, Source: "LOCKSCREEN_UI"))
            .Returns(new LockScreenObservationSnapshot("UNLOCKED", false, true, observedAt.AddSeconds(1), OverlayVerified: true, Source: "LOCKSCREEN_UI"));

        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance, ipcServer: ipc.Object);

        var lockAck = await executor.ExecuteCommandAsync(new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.Lock, ExpiresAtUtc = DateTime.UtcNow.AddMinutes(2)
        });
        lockAck.Status.Should().Be("SUCCEEDED");
        lockAck.ObservedKioskState.Should().Be("LOCKED");
        lockAck.ObservedAtUtc.Should().Be(observedAt);
        lockAck.ResultPayload.Should().Contain("\"overlayVerified\":true");

        var unlockAck = await executor.ExecuteCommandAsync(new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.Unlock, ExpiresAtUtc = DateTime.UtcNow.AddMinutes(2)
        });
        unlockAck.Status.Should().Be("SUCCEEDED");
        unlockAck.ObservedKioskState.Should().Be("UNLOCKED");
    }

    [Fact]
    public async Task CommandExecutor_PlayerMessageDisplaysOverNamedPipeAndConfirms()
    {
        var pipeName = $"gcms-msg-{Guid.NewGuid():N}";
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipeName, serviceSession: false);
        using var client = new LockScreenIpcClient(pipeName);
        var stateMachine = new LockScreenStateMachine("PC-MSG");
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        client.OnConnectionChanged += up =>
        {
            stateMachine.SetConnectionState(up);
            if (up) connected.TrySetResult();
        };
        client.OnCommandReceived += msg => Task.FromResult(stateMachine.ApplyIpcMessage(msg));

        server.Start();
        client.Start();
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);

        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance, ipcServer: server);
        var ack = await executor.ExecuteCommandAsync(new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(),
            DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.PlayerMessage,
            PayloadJson = "{\"message\":\"Match begins in 2 minutes\"}",
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(2)
        });

        ack.Status.Should().Be("SUCCEEDED");
        stateMachine.NotificationMessage.Should().Contain("Match begins in 2 minutes");
    }

    [Fact]
    public async Task CommandExecutor_RemoteMaintenanceBlocksDuringActiveCustomerSessionAndRestoresOnExit()
    {
        var pipeName = $"gcms-maint-{Guid.NewGuid():N}";
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipeName, serviceSession: false);
        using var client = new LockScreenIpcClient(pipeName);
        var stateMachine = new LockScreenStateMachine("PC-MAINT");
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        client.OnConnectionChanged += up =>
        {
            stateMachine.SetConnectionState(up);
            if (up) connected.TrySetResult();
        };
        client.OnCommandReceived += msg => Task.FromResult(stateMachine.ApplyIpcMessage(msg));
        client.OnMessageReceived += msg => stateMachine.ApplyIpcMessage(msg);

        server.Start();
        client.Start();
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);

        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance, ipcServer: server);

        // Idle -> ENTER_MAINTENANCE succeeds
        var enterAck = await executor.ExecuteCommandAsync(new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.EnterMaintenance, Reason = "Driver update", ExpiresAtUtc = DateTime.UtcNow.AddMinutes(2)
        });
        enterAck.Status.Should().Be("SUCCEEDED");
        using (var entered = System.Text.Json.JsonDocument.Parse(enterAck.ResultPayload!))
        {
            entered.RootElement.GetProperty("confirmedByLockScreen").GetBoolean().Should().BeTrue();
            entered.RootElement.GetProperty("expiresAtUtc").GetDateTimeOffset().Should().BeAfter(DateTimeOffset.UtcNow,
                "the server needs the lease end so that maintenance cannot last forever");
        }
        await Task.Delay(100);
        stateMachine.UiState.Should().Be(CompanionUiState.Maintenance);

        // EXIT_MAINTENANCE restores LOCK state
        var exitAck = await executor.ExecuteCommandAsync(new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.ExitMaintenance, Reason = "Done", ExpiresAtUtc = DateTime.UtcNow.AddMinutes(2)
        });
        exitAck.Status.Should().Be("SUCCEEDED");
        await Task.Delay(100);
        stateMachine.UiState.Should().Be(CompanionUiState.Locked);

        // Start customer session -> ENTER_MAINTENANCE must fail safely
        (await server.TryBroadcastMessageAsync("UNLOCK", new LockScreenTimeSyncPayload
        {
            SessionId = Guid.NewGuid(), CustomerName = "Alex", RemainingSeconds = 600, AllocatedDurationMinutes = 10, SessionStatus = "ACTIVE"
        })).Should().BeTrue();
        await Task.Delay(100);
        stateMachine.UiState.Should().Be(CompanionUiState.Active);

        var blockedAck = await executor.ExecuteCommandAsync(new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.EnterMaintenance, Reason = "Should fail", ExpiresAtUtc = DateTime.UtcNow.AddMinutes(2)
        });
        blockedAck.Status.Should().Be("FAILED");
        stateMachine.UiState.Should().Be(CompanionUiState.Active);
    }

    [Fact]
    public async Task CommandExecutionExtensions_CloseApprovedApplicationOnlyClosesCatalogEntries()
    {
        var approvedExe = @"C:\Games\Valorant\VALORANT.exe";
        var gameId = Guid.NewGuid();
        var closedPaths = new List<string>();
        var terminator = new Mock<IApprovedProcessTerminator>();
        terminator.Setup(t => t.CloseByExecutablePathAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, CancellationToken>((path, _) => closedPaths.Add(path))
            .ReturnsAsync([4242]);

        var store = new GameCatalogStore(NullLogger<GameCatalogStore>.Instance, terminator.Object);
        store.Replace([new ApprovedGameLaunchDto { GameId = gameId, Title = "Valorant", ExecutablePath = approvedExe }]);

        var config = new Mock<IAgentConfigurationStore>();
        config.SetupGet(x => x.Config).Returns(new AgentConfig { BackendDeviceId = Guid.NewGuid(), ServerHost = "cafe.local", ServerPort = 5022 });
        var auth = new Mock<IDeviceAuthenticationService>();
        var api = new Mock<IApiClient>();
        var ipc = new Mock<ILockScreenIpcServer>();

        var extensions = new CommandExecutionExtensions(
            config.Object, auth.Object, api.Object, store, ipc.Object, NullLogger<CommandExecutionExtensions>.Instance);
        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance, ipcServer: ipc.Object, extensions: extensions);

        var disallowedAck = await executor.ExecuteCommandAsync(new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.CloseApprovedApplication,
            PayloadJson = "{\"executablePath\":\"C:\\\\Windows\\\\System32\\\\cmd.exe\"}",
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(2)
        });
        disallowedAck.Status.Should().Be("FAILED");
        closedPaths.Should().BeEmpty();

        var allowedAck = await executor.ExecuteCommandAsync(new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.CloseApprovedApplication,
            PayloadJson = JsonSerializer.Serialize(new { gameId }),
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(2)
        });
        allowedAck.Status.Should().Be("SUCCEEDED");
        closedPaths.Should().ContainSingle(p => string.Equals(p, approvedExe, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CommandExecutionExtensions_RejectsInsecureUpdateOrActiveSessionUpdate()
    {
        var config = new Mock<IAgentConfigurationStore>();
        config.SetupGet(x => x.Config).Returns(new AgentConfig { BackendDeviceId = Guid.NewGuid() });
        var auth = new Mock<IDeviceAuthenticationService>();
        var api = new Mock<IApiClient>();
        var store = new GameCatalogStore(NullLogger<GameCatalogStore>.Instance);
        var ipc = new Mock<ILockScreenIpcServer>();
        ipc.SetupGet(x => x.HasActiveCustomerSession).Returns(false);

        var extensions = new CommandExecutionExtensions(
            config.Object, auth.Object, api.Object, store, ipc.Object, NullLogger<CommandExecutionExtensions>.Instance);
        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance, ipcServer: ipc.Object, extensions: extensions);

        var httpAck = await executor.ExecuteCommandAsync(new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.UpdateClient,
            PayloadJson = "{\"version\":\"2.0.0\",\"packageUrl\":\"http://insecure.local/setup.exe\",\"sha256\":\"" + new string('B', 64) + "\"}",
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(2)
        });
        httpAck.Status.Should().Be("FAILED");
        httpAck.ErrorMessage.Should().Contain("HTTPS");

        ipc.SetupGet(x => x.HasActiveCustomerSession).Returns(true);
        var activeAck = await executor.ExecuteCommandAsync(new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.UpdateClient,
            PayloadJson = "{\"version\":\"2.0.0\",\"packageUrl\":\"https://cafe.local/setup.exe\",\"sha256\":\"" + new string('B', 64) + "\"}",
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(2)
        });
        activeAck.Status.Should().Be("FAILED");
        activeAck.ErrorMessage.Should().Contain("customer session");
    }

    [Fact]
    public async Task CommandExecutionExtensions_RefreshConfigurationUpdatesCatalogAndBroadcasts()
    {
        var deviceId = Guid.NewGuid();
        var games = new List<ApprovedGameLaunchDto>
        {
            new() { GameId = Guid.NewGuid(), Title = "Dota 2", ExecutablePath = @"C:\Games\Dota2\dota2.exe" }
        };

        var config = new Mock<IAgentConfigurationStore>();
        config.SetupGet(x => x.Config).Returns(new AgentConfig { BackendDeviceId = deviceId, DisplayName = "Station 01", ServerHost = "cafe.local", ServerPort = 5022 });
        config.Setup(x => x.LoadAsync()).Returns(Task.CompletedTask);

        var auth = new Mock<IDeviceAuthenticationService>();
        auth.SetupGet(x => x.CurrentToken).Returns("jwt-token");
        auth.Setup(x => x.EnsureAuthenticatedAsync(deviceId, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var api = new Mock<IApiClient>();
        api.Setup(x => x.GetApprovedGamesAsync("jwt-token", It.IsAny<CancellationToken>())).ReturnsAsync(games);

        var ipc = new Mock<ILockScreenIpcServer>();
        var store = new GameCatalogStore(NullLogger<GameCatalogStore>.Instance);

        var extensions = new CommandExecutionExtensions(
            config.Object, auth.Object, api.Object, store, ipc.Object, NullLogger<CommandExecutionExtensions>.Instance);
        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance, ipcServer: ipc.Object, extensions: extensions);

        var ack = await executor.ExecuteCommandAsync(new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(), DeviceId = deviceId,
            CommandType = CommandTypes.RefreshConfiguration,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(2)
        });

        ack.Status.Should().Be("SUCCEEDED");
        store.GetAll().Should().ContainSingle(g => g.Title == "Dota 2");
        ipc.Verify(x => x.BroadcastMessageAsync("GAME_CATALOG", games), Times.Once);
        ipc.Verify(x => x.BroadcastMessageAsync("CONFIG_REFRESHED", It.IsAny<object?>()), Times.Once);

        // The operator is told what the refresh changed, not only how many entries there are.
        ack.ErrorMessage.Should().Contain("1 added").And.Contain("0 removed").And.Contain("0 updated");

        games =
        [
            new() { GameId = games[0].GameId, Title = "Dota 2", ExecutablePath = @"D:\Games\Dota2\dota2.exe" },
            new() { GameId = Guid.NewGuid(), Title = "Valorant", ExecutablePath = @"C:\Games\Valorant\valorant.exe" }
        ];
        api.Setup(x => x.GetApprovedGamesAsync("jwt-token", It.IsAny<CancellationToken>())).ReturnsAsync(games);
        var second = await executor.ExecuteCommandAsync(new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(), DeviceId = deviceId,
            CommandType = CommandTypes.RefreshConfiguration,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(2)
        });

        second.ErrorMessage.Should().Contain("2 approved games").And.Contain("1 added").And.Contain("0 removed").And.Contain("1 updated");
        second.ResultPayload.Should().Contain("Valorant");
    }
}
