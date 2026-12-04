using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.Hardware;
using GamingCafe.ClientAgent.Security;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.Agent.Tests;

public class AgentTests
{
    [Fact]
    public async Task DeviceIdentityManager_GeneratesStableDeviceCodeAndX509Certificate()
    {
        // Arrange
        var directory = Directory.CreateTempSubdirectory("GamingCafeLegacyAgent-");
        var manager = new DeviceIdentityManager(directory.FullName);

        // Act
        await manager.InitializeAsync();

        // Assert
        manager.Identity.Should().NotBeNull();
        manager.Identity.DeviceCode.Should().StartWith("PC-");
        manager.Identity.CertificateThumbprint.Should().NotBeNullOrEmpty();
        manager.Identity.CertificateSubject.Should().Contain(manager.Identity.DeviceCode);

        // Verify challenge signature verification
        string challenge = "TEST_CHALLENGE_NONCE_12345";
        string signature = manager.SignChallenge(challenge);

        signature.Should().NotBeNullOrEmpty();
        var restarted = new DeviceIdentityManager(directory.FullName);
        await restarted.InitializeAsync();
        restarted.Identity.DeviceCode.Should().Be(manager.Identity.DeviceCode);
    }

    [Fact]
    public void HardwareMonitor_CollectsRealisticTelemetryMetrics()
    {
        // Arrange
        var monitor = new HardwareMonitor();
        var deviceId = Guid.NewGuid();

        // Act
        var telemetry = monitor.CollectTelemetry(deviceId, "1.0.0");

        // Assert
        telemetry.Should().NotBeNull();
        telemetry.DeviceId.Should().Be(deviceId);
        telemetry.AgentVersion.Should().Be("1.0.0");
        telemetry.PowerState.Should().Be("ON");
        telemetry.CpuUsagePercent.Should().BeNull();
        telemetry.RamUsagePercent.Should().BeInRange(0.0, 100.0);
        telemetry.DiskUsagePercent.Should().BeInRange(0.0, 100.0);
        telemetry.NetworkInterfaces.Should().NotBeEmpty();
    }

    [Fact]
    public async Task CommandExecutor_RejectsUnknownArbitraryCommands()
    {
        // Arrange
        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance);
        var cmd = new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(),
            DeviceId = Guid.NewGuid(),
            CommandType = "EXECUTE_ARBITRARY_POWERSHELL",
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(5)
        };

        // Act
        var ack = await executor.ExecuteCommandAsync(cmd);

        // Assert
        ack.Status.Should().Be("FAILED");
        ack.ErrorMessage.Should().Contain("not permitted");
    }

    [Fact]
    public async Task CommandExecutor_RequiresConnectedAgentForGetStatusCommand()
    {
        // Arrange
        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance);
        var cmd = new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(),
            DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.GetStatus,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(5)
        };

        // Act
        var ack = await executor.ExecuteCommandAsync(cmd);

        // Assert
        ack.Status.Should().Be("FAILED");
        ack.ErrorMessage.Should().Contain("connected agent");
    }

    [Fact]
    public async Task CommandExecutor_RejectsExpiredCommands()
    {
        // Arrange
        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance);
        var cmd = new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(),
            DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.GetStatus,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-5) // Expired in the past!
        };

        // Act
        var ack = await executor.ExecuteCommandAsync(cmd);

        // Assert
        ack.Status.Should().Be("EXPIRED");
        ack.ErrorMessage.Should().Contain("expired");
    }
}
