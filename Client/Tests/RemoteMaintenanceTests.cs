using FluentAssertions;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.LockScreen.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Logging.Abstractions;

namespace GamingCafe.Agent.Tests;

/// <summary>Agent + Lock Screen behaviour over the real local pipe, with the Lock Screen's state machine.</summary>
public class RemoteMaintenanceTests
{
    [Fact]
    public async Task EnterMaintenance_IsConfirmedByTheLockScreen_AndExitLocksItAgain()
    {
        await using var station = await Station.StartAsync();

        (await station.Server.TryEnterRemoteMaintenanceAsync("Driver update")).Should().BeTrue();
        station.Ui.UiState.Should().Be(CompanionUiState.Maintenance, "success is reported only after the screen entered maintenance");
        station.Server.RemoteMaintenanceExpiresAtUtc.Should().NotBeNull("the heartbeat reports when the lease ends");

        (await station.Server.ExitRemoteMaintenanceAsync("Done")).Should().BeTrue();
        station.Ui.UiState.Should().Be(CompanionUiState.Locked);
        station.Server.RemoteMaintenanceExpiresAtUtc.Should().BeNull();
    }

    [Fact]
    public async Task EnterMaintenance_WithoutALockScreen_IsReportedAsFailed()
    {
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance,
            $"gcms-maint-{Guid.NewGuid():N}", serviceSession: false);
        server.Start();

        (await server.TryEnterRemoteMaintenanceAsync("Driver update")).Should().BeFalse();
    }

    [Fact]
    public async Task RoutineIdleStateSync_DoesNotEndMaintenance()
    {
        await using var station = await Station.StartAsync();
        (await station.Server.TryEnterRemoteMaintenanceAsync("Driver update")).Should().BeTrue();

        // Sent by the Agent with every heartbeat while no session exists.
        await station.Server.BroadcastMessageAsync("LOCK", new RoutineLockSync("No active session"));
        await station.Server.BroadcastMessageAsync("LOCK", new RoutineLockSync("Session state unavailable"));
        await station.SettleAsync();

        station.Ui.UiState.Should().Be(CompanionUiState.Maintenance);
    }

    [Fact]
    public async Task RoutineIdleStateSync_StillLocksAStationThatIsNotInMaintenance()
    {
        await using var station = await Station.StartAsync();
        await station.Server.TryBroadcastMessageAsync("UNLOCK", ActiveSession());
        await station.SettleAsync();
        station.Ui.UiState.Should().Be(CompanionUiState.Active);

        await station.Server.BroadcastMessageAsync("LOCK", new RoutineLockSync("No active session"));
        await station.SettleAsync();

        station.Ui.UiState.Should().Be(CompanionUiState.Locked);
    }

    [Fact]
    public async Task RevocationLock_StillEndsMaintenance()
    {
        await using var station = await Station.StartAsync();
        (await station.Server.TryEnterRemoteMaintenanceAsync("Driver update")).Should().BeTrue();

        await station.Server.BroadcastMessageAsync("LOCK", new { reason = "Device credential revoked" });
        await station.SettleAsync();

        station.Ui.UiState.Should().Be(CompanionUiState.Locked);
    }

    [Fact]
    public async Task EnterMaintenance_AfterAnAdministratorLock_UnlocksForTheTechnician()
    {
        await using var station = await Station.StartAsync();
        (await station.Server.RequestCommandOutcomeAsync("LOCK", null, TimeSpan.FromSeconds(3))).Accepted.Should().BeTrue();

        (await station.Server.TryEnterRemoteMaintenanceAsync("Driver update")).Should().BeTrue();

        station.Ui.UiState.Should().Be(CompanionUiState.Maintenance);
    }

    [Fact]
    public async Task AdministratorLock_DuringMaintenance_EndsItCompletely()
    {
        await using var station = await Station.StartAsync();
        (await station.Server.TryEnterRemoteMaintenanceAsync("Driver update")).Should().BeTrue();

        (await station.Server.RequestCommandOutcomeAsync("LOCK", null, TimeSpan.FromSeconds(3))).Accepted.Should().BeTrue();
        station.Ui.UiState.Should().Be(CompanionUiState.Locked);

        // The next paid session must reach the station (held behind the administrator lock until UNLOCK).
        (await station.Server.TryBroadcastMessageAsync("UNLOCK", ActiveSession())).Should().BeTrue();
    }

    [Fact]
    public async Task EnterMaintenance_IsRefusedWhileAPaidSessionIsPaused()
    {
        await using var station = await Station.StartAsync();
        var session = ActiveSession();
        await station.Server.TryBroadcastMessageAsync("UNLOCK", session);
        session.SessionStatus = "PAUSED";
        await station.Server.TryBroadcastMessageAsync("PAUSE", session);

        (await station.Server.TryEnterRemoteMaintenanceAsync("Driver update")).Should().BeFalse();
    }

    [Fact]
    public async Task CommandResult_IsNotBlockedByAnotherMessageThatWaitsForTheCommandToFinish()
    {
        await using var station = await Station.StartAsync();
        // A customer request arrives while a command is in flight. Answering it needs the same state lock the
        // command holds, so it must not stall the pipe reader that delivers the command's result.
        station.Server.OnCustomerRequest += (id, _, _) =>
            station.Server.BroadcastMessageAsync("CUSTOMER_RESULT", new { requestId = id, status = 200, body = "{}" });
        station.BeforeCommandResult = () => station.Client.SendMessageAsync(new LockScreenIpcMessage
        {
            MessageType = "CUSTOMER_REQUEST",
            RequestId = Guid.NewGuid(),
            PayloadJson = """{"operation":"menu","body":{}}"""
        });

        var started = System.Diagnostics.Stopwatch.StartNew();
        var outcome = await station.Server.RequestCommandOutcomeAsync("LOCK", null, TimeSpan.FromSeconds(3));

        outcome.Accepted.Should().BeTrue($"the failure was {outcome.Failure}: {outcome.Detail}");
        started.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    private static LockScreenTimeSyncPayload ActiveSession() => new()
    {
        SessionId = Guid.NewGuid(),
        CustomerName = "Player",
        RemainingSeconds = 600,
        AllocatedDurationMinutes = 10,
        SessionStatus = "ACTIVE"
    };

    private sealed class Station : IAsyncDisposable
    {
        public required LockScreenIpcServer Server { get; init; }
        public required LockScreenIpcClient Client { get; init; }
        public LockScreenStateMachine Ui { get; } = new("PC-MAINT");
        public Func<Task>? BeforeCommandResult { get; set; }

        public static async Task<Station> StartAsync()
        {
            var pipe = $"gcms-maint-{Guid.NewGuid():N}";
            var station = new Station
            {
                Server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipe, serviceSession: false),
                Client = new LockScreenIpcClient(pipe)
            };
            var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            station.Client.OnConnectionChanged += up =>
            {
                station.Ui.SetConnectionState(up);
                if (up) connected.TrySetResult();
            };
            station.Client.OnMessageReceived += msg => station.Ui.ApplyIpcMessage(msg);
            station.Client.OnCommandReceived += async msg =>
            {
                var applied = station.Ui.ApplyIpcMessage(msg);
                if (station.BeforeCommandResult is { } hook) await hook();
                return applied;
            };
            station.Server.Start();
            station.Client.Start();
            await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await station.SettleAsync();
            return station;
        }

        /// <summary>Uncorrelated messages have no reply; give the pipe a moment to deliver them.</summary>
        public Task SettleAsync() => Task.Delay(200);

        public ValueTask DisposeAsync()
        {
            Client.Dispose();
            Server.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
