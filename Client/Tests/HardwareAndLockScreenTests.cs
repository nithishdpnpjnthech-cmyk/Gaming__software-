using System;
using System.Text.Json;
using System.Threading;
using FluentAssertions;
using GamingCafe.ClientAgent.Hardware;
using GamingCafe.LockScreen.Services;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.Agent.Tests;

public class HardwareAndLockScreenTests
{
    [Fact]
    public void LockScreen_PlayerMessage_SanitizesBoundsAndNeverUnlocksOrExtendsTime()
    {
        var sm = new LockScreenStateMachine("PC-01");
        sm.UiState.Should().Be(CompanionUiState.Locked);

        // Invalid / empty payloads rejected
        sm.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "PLAYER_MESSAGE", PayloadJson = "{}" }).Should().BeFalse();
        sm.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "PLAYER_MESSAGE", PayloadJson = "{\"message\":\"   \"}" }).Should().BeFalse();

        // Valid message updates NotificationMessage, strips control chars, bounds to 500, and keeps station Locked
        var longText = "Hello\n\t" + new string('A', 600);
        sm.ApplyIpcMessage(new LockScreenIpcMessage
        {
            MessageType = "PLAYER_MESSAGE",
            PayloadJson = JsonSerializer.Serialize(new { message = longText })
        }).Should().BeTrue();

        sm.UiState.Should().Be(CompanionUiState.Locked);
        sm.RemainingSeconds.Should().Be(0);
        sm.NotificationMessage.Should().StartWith("Counter message: Hello  ");
        sm.NotificationMessage.Length.Should().BeLessThanOrEqualTo("Counter message: ".Length + 500);

        // Active session: PLAYER_MESSAGE updates banner without changing RemainingSeconds or UiState
        sm.SetConnectionState(true);
        sm.ApplyIpcMessage(new LockScreenIpcMessage
        {
            MessageType = "UNLOCK",
            PayloadJson = JsonSerializer.Serialize(new LockScreenTimeSyncPayload
            {
                SessionId = Guid.NewGuid(),
                CustomerName = "Player1",
                SessionStatus = "ACTIVE",
                RemainingSeconds = 1800
            })
        }).Should().BeTrue();
        var beforeSeconds = sm.RemainingSeconds;
        sm.ApplyIpcMessage(new LockScreenIpcMessage
        {
            MessageType = "PLAYER_MESSAGE",
            PayloadJson = "{\"message\":\"15 mins left\"}"
        }).Should().BeTrue();
        sm.UiState.Should().Be(CompanionUiState.Active);
        sm.RemainingSeconds.Should().Be(beforeSeconds);
        sm.NotificationMessage.Should().Be("Counter message: 15 mins left");
    }

    [Fact]
    public void HardwareMonitor_CollectTelemetry_SamplesCpuAndGpuWithoutBlockingAndHandlesMissingCounters()
    {
        var monitor = new HardwareMonitor();
        var deviceId = Guid.NewGuid();

        var first = monitor.CollectTelemetry(deviceId, "1.0.0");
        first.DeviceId.Should().Be(deviceId);
        first.CpuUsagePercent.Should().BeNull(); // Baseline sample only
        first.GpuUsagePercent.Should().BeNull(); // Baseline sample only

        Thread.Sleep(50);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var second = monitor.CollectTelemetry(deviceId, "1.0.0");
        for (int i = 0; i < 5; i++)
            _ = monitor.CollectTelemetry(deviceId, "1.0.0");
        sw.Stop();
        sw.ElapsedMilliseconds.Should().BeLessThan(1000, "Telemetry collection must remain non-blocking for gaming performance.");

        if (second.CpuUsagePercent.HasValue)
            second.CpuUsagePercent.Value.Should().BeInRange(0.0, 100.0);
        if (second.RamUsagePercent.HasValue)
            second.RamUsagePercent.Value.Should().BeInRange(0.0, 100.0);
        if (second.DiskUsagePercent.HasValue)
            second.DiskUsagePercent.Value.Should().BeInRange(0.0, 100.0);
        if (second.GpuUsagePercent.HasValue)
            second.GpuUsagePercent.Value.Should().BeInRange(0.0, 100.0);
    }
}
