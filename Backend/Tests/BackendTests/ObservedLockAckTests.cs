using System.Security.Claims;
using FluentAssertions;
using GamingCafe.Api.Controllers;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GamingCafe.Api.Tests;

public class ObservedLockAckTests
{
    [Fact]
    public async Task AcknowledgeCommand_RejectsMalformedCorrelationAndUnobservedCompletionSuccess()
    {
        var deviceId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var commandId = Guid.NewGuid();
        var command = new DeviceCommand
        {
            Id = commandId,
            DeviceId = deviceId,
            CommandType = CommandTypes.Lock,
            CommandStatus = "DISPATCHED",
            DispatchedAt = DateTime.UtcNow,
            CompletionSessionId = sessionId,
            CompletionDeviceRevision = 4,
            ExpiresAt = DateTime.UtcNow.AddMinutes(5)
        };
        var commandRepo = new Mock<ICommandRepository>();
        commandRepo.Setup(r => r.GetByIdAsync(commandId, It.IsAny<CancellationToken>())).ReturnsAsync(command);
        commandRepo.Setup(r => r.CompleteCommandAsync(It.IsAny<DeviceCommand>(), It.IsAny<DeviceCommandLog>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var service = new DeviceCommandService(commandRepo.Object, Mock.Of<IDeviceRepository>(), Mock.Of<ILogRepository>());

        // Mismatched SessionId
        (await service.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = commandId, DeviceId = deviceId, SessionId = Guid.NewGuid(), DeviceRevision = 4,
            Status = "SUCCEEDED", ObservedKioskState = "LOCKED"
        })).Should().BeFalse();

        // Mismatched DeviceRevision
        (await service.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = commandId, DeviceId = deviceId, SessionId = sessionId, DeviceRevision = 3,
            Status = "SUCCEEDED", ObservedKioskState = "LOCKED"
        })).Should().BeFalse();

        // Invalid ObservedKioskState
        (await service.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = commandId, DeviceId = deviceId, SessionId = sessionId, DeviceRevision = 4,
            Status = "UNKNOWN", ObservedKioskState = "FREEFORM_BAD"
        })).Should().BeFalse();

        // SUCCEEDED completion lock without observed LOCKED confirmation
        (await service.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = commandId, DeviceId = deviceId, SessionId = sessionId, DeviceRevision = 4,
            Status = "SUCCEEDED", ObservedKioskState = "UNKNOWN"
        })).Should().BeFalse();
        (await service.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = commandId, DeviceId = deviceId, SessionId = sessionId, DeviceRevision = 4,
            Status = "SUCCEEDED"
        })).Should().BeFalse();

        // Malformed JSON payload
        (await service.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = commandId, DeviceId = deviceId, SessionId = sessionId, DeviceRevision = 4,
            Status = "SUCCEEDED", ObservedKioskState = "LOCKED", ResultPayload = "{invalid"
        })).Should().BeFalse();

        // Unverified overlay evidence in ResultPayload rejected even when ObservedKioskState claims LOCKED
        (await service.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = commandId, DeviceId = deviceId, SessionId = sessionId, DeviceRevision = 4,
            Status = "SUCCEEDED", ObservedKioskState = "LOCKED",
            ResultPayload = "{\"observedKioskState\":\"LOCKED\",\"companionConnected\":true,\"overlayVerified\":false}"
        })).Should().BeFalse();

        foreach (var invalidEvidence in new[]
        {
            "[]",
            "{\"companionConnected\":\"true\"}",
            "{\"overlayVerified\":1}",
            "{\"observedKioskState\":false}",
            "{\"observedKioskState\":\"UNLOCKED\"}",
            "{\"overlayVerified\":false,\"overlayVerified\":true}",
            "{\"commandId\":false}",
            "{\"sessionId\":\"00000000-0000-0000-0000-000000000000\"}",
            "{\"deviceRevision\":3}",
            "{\"sessionRevision\":0}"
        })
        {
            (await service.AcknowledgeCommandAsync(new CommandAckDto
            {
                CommandId = commandId, DeviceId = deviceId, SessionId = sessionId, DeviceRevision = 4,
                Status = "SUCCEEDED", ObservedKioskState = "LOCKED", ResultPayload = invalidEvidence
            })).Should().BeFalse();
        }

        // Cross-device attempt
        (await service.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = commandId, DeviceId = Guid.NewGuid(), SessionId = sessionId, DeviceRevision = 4,
            Status = "SUCCEEDED", ObservedKioskState = "LOCKED"
        })).Should().BeFalse();

        // Unknown command
        (await service.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = Guid.NewGuid(), DeviceId = deviceId, SessionId = sessionId, DeviceRevision = 4,
            Status = "SUCCEEDED", ObservedKioskState = "LOCKED"
        })).Should().BeFalse();

        commandRepo.Verify(r => r.CompleteCommandAsync(It.IsAny<DeviceCommand>(), It.IsAny<DeviceCommandLog>(), It.IsAny<CancellationToken>()), Times.Never);

        // Valid correlated observed lock ACK succeeds and duplicate is idempotent
        (await service.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = commandId, DeviceId = deviceId, SessionId = sessionId, DeviceRevision = 4,
            Status = "SUCCEEDED", ObservedKioskState = "LOCKED", ResultPayload = "{\"observedKioskState\":\"LOCKED\"}"
        })).Should().BeTrue();
        (await service.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = commandId, DeviceId = deviceId, SessionId = sessionId, DeviceRevision = 4,
            Status = "SUCCEEDED", ObservedKioskState = "LOCKED"
        })).Should().BeTrue();

        commandRepo.Verify(r => r.CompleteCommandAsync(It.IsAny<DeviceCommand>(), It.IsAny<DeviceCommandLog>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AgentHub_AcknowledgeCommand_RejectsCrossDeviceAndRevokedDevice()
    {
        var deviceId = Guid.NewGuid();
        var thumb = new string('F', 64);
        var device = new Device { Id = deviceId, RegistrationStatus = RegistrationStatuses.Approved };
        device.Credentials.Add(new DeviceCredential { DeviceId = deviceId, CertificateThumbprint = thumb, CredentialStatus = CredentialStatuses.Active });
        var deviceRepo = new Mock<IDeviceRepository>();
        deviceRepo.Setup(r => r.GetByIdAsync(deviceId, It.IsAny<CancellationToken>())).ReturnsAsync(device);
        var commandService = new Mock<IDeviceCommandService>();

        var context = new Mock<HubCallerContext>();
        context.SetupGet(c => c.ConnectionId).Returns("conn-epoch-1");
        context.SetupGet(c => c.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Role, "Device"),
            new Claim("device_id", deviceId.ToString()),
            new Claim("thumbprint", thumb)
        }, "test")));

        var hub = new AgentHub(deviceRepo.Object, Mock.Of<ICommandRepository>(), Mock.Of<ILogRepository>(),
            commandService.Object, NullLogger<AgentHub>.Instance) { Context = context.Object };

        // Cross-device ACK rejected via HubException
        await FluentActions.Invoking(() => hub.AcknowledgeCommand(new CommandAckDto
        {
            CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(), Status = "SUCCEEDED"
        })).Should().ThrowAsync<HubException>();

        // Spoofed/mismatched ObservationEpoch from Agent MUST be overwritten with authenticated Context.ConnectionId
        var validAck = new CommandAckDto
        {
            CommandId = Guid.NewGuid(), DeviceId = deviceId, Status = "SUCCEEDED",
            ObservedKioskState = "LOCKED", ObservationEpoch = "spoofed-epoch"
        };
        commandService.Setup(s => s.AcknowledgeCommandAsync(It.IsAny<CommandAckDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        await hub.AcknowledgeCommand(validAck);
        validAck.ObservationEpoch.Should().Be("conn-epoch-1");

        // Revoked device triggers connection abort and never forwards ACK
        device.RegistrationStatus = RegistrationStatuses.Revoked;
        var revokedAckId = Guid.NewGuid();
        await hub.AcknowledgeCommand(new CommandAckDto
        {
            CommandId = revokedAckId, DeviceId = deviceId, Status = "SUCCEEDED", ObservedKioskState = "LOCKED"
        });
        context.Verify(c => c.Abort(), Times.Once);
        commandService.Verify(s => s.AcknowledgeCommandAsync(
            It.Is<CommandAckDto>(a => a.CommandId == revokedAckId), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void TryApplyObservedKioskState_EnforcesEpochAndMonotonicTimestamps()
    {
        var now = new DateTime(2026, 12, 7, 12, 0, 10, DateTimeKind.Utc);
        var device = new Device
        {
            Id = Guid.NewGuid(),
            DesiredKioskState = "LOCKED",
            ObservedKioskState = "UNLOCKED",
            KioskStateUpdatedAtUtc = now,
            Status = new DeviceStatus { ObservationEpoch = "conn-2" }
        };

        // Missing/null epoch rejected once a connection epoch exists
        DeviceState.TryApplyObservedKioskState(device, "LOCKED", null, now.AddSeconds(5), now.AddSeconds(10), out _)
            .Should().BeFalse();
        device.ObservedKioskState.Should().Be("UNLOCKED");

        // Stale epoch rejected
        DeviceState.TryApplyObservedKioskState(device, "LOCKED", "conn-1", now.AddSeconds(5), now.AddSeconds(10), out _)
            .Should().BeFalse();
        device.ObservedKioskState.Should().Be("UNLOCKED");

        // Older timestamp rejected
        DeviceState.TryApplyObservedKioskState(device, "LOCKED", "conn-2", now.AddSeconds(-1), now.AddSeconds(10), out _)
            .Should().BeFalse();
        device.ObservedKioskState.Should().Be("UNLOCKED");

        // Equal timestamp rejected
        DeviceState.TryApplyObservedKioskState(device, "LOCKED", "conn-2", now, now.AddSeconds(10), out _)
            .Should().BeFalse();

        // Current epoch + newer timestamp accepted
        DeviceState.TryApplyObservedKioskState(device, "LOCKED", "conn-2", now.AddSeconds(2), now.AddSeconds(10), out var changed)
            .Should().BeTrue();
        changed.Should().BeTrue();
        device.ObservedKioskState.Should().Be("LOCKED");
        device.KioskStateUpdatedAtUtc.Should().Be(now.AddSeconds(2));
    }

    [Fact]
    public void ComputeLockVisibilityState_DistinguishesAllRequiredAdminStates()
    {
        var now = new DateTime(2026, 12, 7, 12, 0, 30, DateTimeKind.Utc);
        var cutoff = now.AddSeconds(-15);
        var deviceId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var device = new Device
        {
            Id = deviceId,
            DesiredKioskState = "LOCKED",
            ObservedKioskState = "UNKNOWN",
            KioskStateUpdatedAtUtc = now
        };

        DeviceState.ComputeLockVisibilityState(device, isOnline: true, isMaintenance: true, null, cutoff)
            .Should().Be("MAINTENANCE");

        // Historical LOCKED when offline or stale must NOT report LOCKED -> OBSERVED_UNKNOWN
        device.ObservedKioskState = "LOCKED";
        device.KioskStateUpdatedAtUtc = now;
        DeviceState.ComputeLockVisibilityState(device, isOnline: false, isMaintenance: false, null, cutoff)
            .Should().Be("OBSERVED_UNKNOWN");
        device.KioskStateUpdatedAtUtc = cutoff.AddSeconds(-1);
        DeviceState.ComputeLockVisibilityState(device, isOnline: true, isMaintenance: false, null, cutoff)
            .Should().Be("OBSERVED_UNKNOWN");

        device.ObservedKioskState = "UNKNOWN";
        device.KioskStateUpdatedAtUtc = now;
        DeviceState.ComputeLockVisibilityState(device, isOnline: false, isMaintenance: false, new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, CompletionSessionId = sessionId, CommandStatus = "UNKNOWN", CompletionDispatchAttempts = 5
        }, cutoff).Should().Be("RETRY_EXHAUSTED");

        DeviceState.ComputeLockVisibilityState(device, true, false, new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, CompletionSessionId = sessionId, CommandStatus = "PENDING"
        }, cutoff).Should().Be("LOCK_PENDING");

        DeviceState.ComputeLockVisibilityState(device, true, false, new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, CompletionSessionId = sessionId, CommandStatus = "DISPATCHED",
            CompletionDispatchAttempts = 1, ErrorMessage = "Awaiting Agent acknowledgement; physical lock state is unconfirmed."
        }, cutoff).Should().Be("LOCK_DISPATCHED");

        DeviceState.ComputeLockVisibilityState(device, true, false, new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, CompletionSessionId = sessionId, CommandStatus = "DISPATCHED",
            CompletionDispatchAttempts = 1, ErrorMessage = "Recoverable lock failure on attempt 1: pipe down. Retry scheduled."
        }, cutoff).Should().Be("LOCK_FAILED");

        DeviceState.ComputeLockVisibilityState(device, true, false, new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, CompletionSessionId = sessionId, CommandStatus = "FAILED", CompletionDispatchAttempts = 5
        }, cutoff).Should().Be("RETRY_EXHAUSTED");

        DeviceState.ComputeLockVisibilityState(device, true, false, new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, CompletionSessionId = sessionId, CommandStatus = "FAILED", CompletionDispatchAttempts = 2
        }, cutoff).Should().Be("LOCK_FAILED");

        DeviceState.ComputeLockVisibilityState(device, true, false, new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, CompletionSessionId = sessionId, CommandStatus = "UNKNOWN", CompletionDispatchAttempts = 5
        }, cutoff).Should().Be("RETRY_EXHAUSTED");

        DeviceState.ComputeLockVisibilityState(device, true, false, new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, CompletionSessionId = sessionId, CommandStatus = "UNKNOWN", CompletionDispatchAttempts = 1
        }, cutoff).Should().Be("OBSERVED_UNKNOWN");

        // Superseded completion lock before new unlock observation -> LOCK_SUPERSEDED
        device.DesiredKioskState = "UNLOCKED";
        DeviceState.ComputeLockVisibilityState(device, true, false, new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, CompletionSessionId = sessionId, CommandStatus = "CANCELLED",
            RequestedAt = now.AddSeconds(-2), CompletedAt = now
        }, cutoff).Should().Be("LOCK_SUPERSEDED");

        // Active unlocked workstation
        device.ObservedKioskState = "UNLOCKED";
        device.KioskStateUpdatedAtUtc = now.AddSeconds(1);
        DeviceState.ComputeLockVisibilityState(device, true, false, null, cutoff)
            .Should().Be("UNLOCKED");

        // Desired LOCKED vs fresh observed UNLOCKED -> STATE_MISMATCH
        device.DesiredKioskState = "LOCKED";
        DeviceState.ComputeLockVisibilityState(device, true, false, null, cutoff)
            .Should().Be("STATE_MISMATCH");

        // SUCCEEDED command with UNKNOWN observation -> OBSERVED_UNKNOWN; with fresh LOCKED -> LOCKED
        device.ObservedKioskState = "UNKNOWN";
        DeviceState.ComputeLockVisibilityState(device, true, false, new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, CompletionSessionId = sessionId, CommandStatus = "SUCCEEDED"
        }, cutoff).Should().Be("OBSERVED_UNKNOWN");

        device.ObservedKioskState = "LOCKED";
        DeviceState.ComputeLockVisibilityState(device, true, false, new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, CompletionSessionId = sessionId, CommandStatus = "SUCCEEDED"
        }, cutoff).Should().Be("LOCKED");
    }
}
