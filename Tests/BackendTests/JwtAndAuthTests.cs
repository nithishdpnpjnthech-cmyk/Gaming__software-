using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.Api.Tests;

public class JwtAndAuthTests
{
    private IConfiguration CreateTestConfig()
    {
        var dict = new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = "GamingCafeUnitTestSecretKeyWithAtLeast32BytesLength!",
            ["Jwt:Issuer"] = "GamingCafeServerTest",
            ["Jwt:Audience"] = "GamingCafeClientsTest",
            ["Jwt:UserTokenExpiryMinutes"] = "60",
            ["Jwt:DeviceTokenExpiryMinutes"] = "15"
        };
        return new ConfigurationBuilder().AddInMemoryCollection(dict).Build();
    }

    [Fact]
    public void GenerateUserToken_ProducesValidPrincipalWithRolesAndPermissions()
    {
        // Arrange
        var config = CreateTestConfig();
        var jwtService = new JwtTokenService(config);

        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = "superadmin",
            Email = "admin@cafe.lan"
        };

        var roles = new[] { "SUPER_ADMIN" };
        var perms = new[] { "devices:approve", "commands:dispatch" };

        // Act
        var token = jwtService.GenerateUserToken(user, roles, perms);

        // Assert
        token.Should().NotBeNullOrEmpty();

        var principal = jwtService.ValidateToken(token);
        principal.Should().NotBeNull();
        principal!.FindFirst(ClaimTypes.Name)?.Value.Should().Be("superadmin");
        principal.FindFirst(ClaimTypes.Role)?.Value.Should().Be("SUPER_ADMIN");
        principal.FindFirst("token_type")?.Value.Should().Be("user");
        principal.FindAll("permission").Select(c => c.Value).Should().Contain("devices:approve");
    }

    [Fact]
    public void GenerateDeviceToken_ProducesDeviceRole_AndDoesNotGrantAdmin()
    {
        // Arrange
        var config = CreateTestConfig();
        var jwtService = new JwtTokenService(config);

        var device = new Device
        {
            Id = Guid.NewGuid(),
            DeviceCode = "PC-001"
        };

        // Act
        var token = jwtService.GenerateDeviceToken(device, "THUMBPRINT_HEX");

        // Assert
        var principal = jwtService.ValidateToken(token);
        principal.Should().NotBeNull();
        principal!.FindFirst("token_type")?.Value.Should().Be("device");
        principal.FindFirst("device_id")?.Value.Should().Be(device.Id.ToString());
        principal.FindFirst("device_code")?.Value.Should().Be("PC-001");
        principal.FindFirst("thumbprint")?.Value.Should().Be("THUMBPRINT_HEX");
        principal.FindFirst(ClaimTypes.Role)?.Value.Should().Be("Device");
        principal.IsInRole("SUPER_ADMIN").Should().BeFalse();
        principal.IsInRole("ADMIN").Should().BeFalse();
    }

    [Fact]
    public async Task ConcurrentCommandStatusUpdates_RejectStaleWriter()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var id = Guid.NewGuid();
        await using (var seed = new GamingCafeDbContext(options))
        {
            seed.DeviceCommands.Add(new DeviceCommand { Id = id, DeviceId = Guid.NewGuid(), RequestedBy = Guid.NewGuid(), CommandType = "LOCK", CommandStatus = "DISPATCHED", ExpiresAt = DateTime.UtcNow.AddMinutes(1) });
            await seed.SaveChangesAsync();
        }
        await using var first = new GamingCafeDbContext(options);
        await using var second = new GamingCafeDbContext(options);
        var a = await first.DeviceCommands.FindAsync(id);
        var b = await second.DeviceCommands.FindAsync(id);
        a!.CommandStatus = "SUCCEEDED";
        b!.CommandStatus = "FAILED";
        await first.SaveChangesAsync();
        await FluentActions.Invoking(() => second.SaveChangesAsync()).Should().ThrowAsync<DbUpdateConcurrencyException>();
    }

    [Fact]
    public async Task CommandAcknowledgement_ValidatesDeviceAndPreservesTerminalResult()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        using var db = new GamingCafeDbContext(options);
        var id = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        db.Devices.Add(new Device { Id = deviceId, DeviceCode = "TEST", DisplayName = "Test" });
        db.Users.Add(new User { Id = userId, Username = "admin", PasswordHash = "test" });
        db.DeviceCommands.Add(new DeviceCommand
        {
            Id = id, DeviceId = deviceId, RequestedBy = userId, CommandType = "LOCK", CommandStatus = "DISPATCHED",
            DispatchedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddMinutes(1)
        });
        await db.SaveChangesAsync();
        var service = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db));
        var ack = new CommandAckDto { CommandId = id, DeviceId = deviceId, Status = "SUCCEEDED" };
        (await service.AcknowledgeCommandAsync(new CommandAckDto { CommandId = id, DeviceId = Guid.NewGuid(), Status = "SUCCEEDED" })).Should().BeFalse();
        (await service.AcknowledgeCommandAsync(new CommandAckDto { CommandId = id, DeviceId = deviceId, Status = "DISPATCHED" })).Should().BeFalse();
        (await service.AcknowledgeCommandAsync(ack)).Should().BeTrue();
        (await service.AcknowledgeCommandAsync(ack)).Should().BeTrue();
        (await service.AcknowledgeCommandAsync(new CommandAckDto { CommandId = id, DeviceId = deviceId, Status = "FAILED" })).Should().BeFalse();
        (await db.DeviceCommandLogs.CountAsync()).Should().Be(1);
        (await db.DeviceCommands.FindAsync(id))!.CommandStatus.Should().Be("SUCCEEDED");
    }

    [Fact]
    public async Task CommandAcknowledgement_PreservesExpiredStatus()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var commandId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        db.Devices.Add(new Device { Id = deviceId, DeviceCode = "TEST", DisplayName = "Test" });
        db.Users.Add(new User { Id = Guid.NewGuid(), Username = "admin", PasswordHash = "test" });
        db.DeviceCommands.Add(new DeviceCommand
        {
            Id = commandId, DeviceId = deviceId, RequestedBy = db.Users.Local.Single().Id,
            CommandType = "LOCK", CommandStatus = "DISPATCHED", DispatchedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddMinutes(-1)
        });
        await db.SaveChangesAsync();

        var service = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db));
        (await service.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = commandId, DeviceId = deviceId, Status = "EXPIRED", ErrorMessage = "Command expired before execution."
        })).Should().BeTrue();
        (await db.DeviceCommands.FindAsync(commandId))!.CommandStatus.Should().Be("EXPIRED");
    }

    [Fact]
    public async Task CommandAcknowledgement_RejectsInvalidOrOversizedJsonWithoutChangingStatus()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var deviceId = Guid.NewGuid();
        var requesterId = Guid.NewGuid();
        db.Devices.Add(new Device { Id = deviceId, DeviceCode = "JSON-TEST", DisplayName = "JSON test" });
        db.Users.Add(new User { Id = requesterId, Username = "json-admin", PasswordHash = "test" });
        var command = new DeviceCommand { Id = Guid.NewGuid(), DeviceId = deviceId, RequestedBy = requesterId,
            CommandType = "GET_STATUS", CommandStatus = "DISPATCHED", DispatchedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddMinutes(1) };
        db.DeviceCommands.Add(command);
        await db.SaveChangesAsync();
        var service = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db));
        var ack = new CommandAckDto { CommandId = command.Id, DeviceId = deviceId, Status = "SUCCEEDED", ResultPayload = "{" };
        (await service.AcknowledgeCommandAsync(ack)).Should().BeFalse();
        ack.ResultPayload = "\"" + new string('x', 16000) + "\"";
        (await service.AcknowledgeCommandAsync(ack)).Should().BeFalse();
        command.CommandStatus.Should().Be("DISPATCHED");
        ack.ResultPayload = "{\"state\":\"UNKNOWN\"}";
        (await service.AcknowledgeCommandAsync(ack)).Should().BeTrue();
        command.ResultPayload.Should().Be(ack.ResultPayload);
    }

    [Fact]
    public async Task ScheduledPowerAcknowledgement_IsBoundToDeviceAndCannotOverwriteTerminalResult()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var deviceId = Guid.NewGuid();
        var commandId = Guid.NewGuid();
        var requesterId = Guid.NewGuid();
        db.Devices.Add(new Device { Id = deviceId, DeviceCode = "POWER-TEST", DisplayName = "Power test" });
        db.Users.Add(new User { Id = requesterId, Username = "power-test", PasswordHash = "test" });
        db.DeviceCommands.Add(new DeviceCommand { Id = commandId, DeviceId = deviceId, RequestedBy = requesterId,
            CommandType = "RESTART", CommandStatus = "DISPATCHED", DispatchedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddMinutes(1) });
        await db.SaveChangesAsync();
        var service = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db));
        (await service.AcknowledgeCommandAsync(new CommandAckDto { CommandId = commandId, DeviceId = Guid.NewGuid(), Status = "SCHEDULED" })).Should().BeFalse();
        (await service.AcknowledgeCommandAsync(new CommandAckDto { CommandId = commandId, DeviceId = deviceId, Status = "SCHEDULED" })).Should().BeTrue();
        (await service.AcknowledgeCommandAsync(new CommandAckDto { CommandId = commandId, DeviceId = deviceId, Status = "SUCCEEDED" })).Should().BeFalse();
        (await db.DeviceCommands.FindAsync(commandId))!.CommandStatus.Should().Be("SCHEDULED");
    }

    [Theory]
    [InlineData("SHUTDOWN", "ACTIVE")]
    [InlineData("RESTART", "ACTIVE")]
    [InlineData("SLEEP", "ACTIVE")]
    [InlineData("HIBERNATE", "ACTIVE")]
    [InlineData("SHUTDOWN", "PAUSED")]
    [InlineData("RESTART", "PAUSED")]
    [InlineData("SLEEP", "PAUSED")]
    [InlineData("HIBERNATE", "PAUSED")]
    public async Task PowerCommands_RejectUnavailableOrActiveSessionState(string type, string sessionStatus)
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var deviceId = Guid.NewGuid();
        db.Devices.Add(new Device { Id = deviceId, DeviceCode = "TEST", DisplayName = "Test", RegistrationStatus = "APPROVED" });
        db.GamingSessions.Add(new GamingSession { Id = Guid.NewGuid(), DeviceId = deviceId, SessionStatus = sessionStatus, CustomerName = "Test" });
        await db.SaveChangesAsync();
        var commandRepo = new CommandRepository(db);
        var deviceRepo = new DeviceRepository(db);
        var logRepo = new LogRepository(db);
        var missing = new DeviceCommandService(commandRepo, deviceRepo, logRepo);
        await FluentActions.Invoking(() => missing.DispatchCommandAsync(deviceId, Guid.NewGuid(), type, null))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*unavailable*");
        var protectedService = new DeviceCommandService(commandRepo, deviceRepo, logRepo, sessions: new SessionRepository(db));
        await FluentActions.Invoking(() => protectedService.DispatchCommandAsync(deviceId, Guid.NewGuid(), type, null))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*session*");
        db.DeviceCommands.Should().BeEmpty();
    }

    [Theory]
    [InlineData("SHUTDOWN")]
    [InlineData("RESTART")]
    [InlineData("SLEEP")]
    [InlineData("HIBERNATE")]
    public async Task UnknownPowerOutcome_ReservesDeviceUntilCommandDeadline(string type)
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var deviceId = Guid.NewGuid();
        var command = new DeviceCommand { Id = Guid.NewGuid(), DeviceId = deviceId, RequestedBy = Guid.NewGuid(),
            CommandType = type, CommandStatus = "UNKNOWN", ExpiresAt = DateTime.UtcNow.AddMinutes(1) };
        db.DeviceCommands.Add(command);
        await db.SaveChangesAsync();
        var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = deviceId, SessionStatus = "ACTIVE", CustomerName = "Test" };
        var repo = new SessionRepository(db);
        await FluentActions.Invoking(() => repo.CreateSessionWithPowerCommandGuardAsync(session, new AuditLog()))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*power command*");
        command.ExpiresAt = DateTime.UtcNow.AddSeconds(-1);
        await db.SaveChangesAsync();
        await repo.CreateSessionWithPowerCommandGuardAsync(session, new AuditLog());
        (await db.GamingSessions.CountAsync()).Should().Be(1);
    }

    [Theory]
    [InlineData("PENDING", "EXPIRED")]
    [InlineData("DISPATCHED", "UNKNOWN")]
    [InlineData("SCHEDULED", "UNKNOWN")]
    public async Task ExpiredReservation_DoesNotAssumeDispatchedCommandWasUnexecuted(string prior, string expected)
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var deviceId = Guid.NewGuid();
        var previous = new DeviceCommand { Id = Guid.NewGuid(), DeviceId = deviceId, RequestedBy = Guid.NewGuid(),
            CommandType = "RESTART", CommandStatus = prior, ExpiresAt = DateTime.UtcNow.AddSeconds(-1) };
        db.DeviceCommands.Add(previous);
        await db.SaveChangesAsync();
        var next = new DeviceCommand { Id = Guid.NewGuid(), DeviceId = deviceId, RequestedBy = Guid.NewGuid(),
            CommandType = "RESTART", CommandStatus = "PENDING", ExpiresAt = DateTime.UtcNow.AddMinutes(1) };
        await new CommandRepository(db).AddPowerCommandReservationAsync(next,
            new DeviceCommandLog { CommandId = next.Id, EventType = "CREATED" }, new AuditLog());
        previous.CommandStatus.Should().Be(expected);
        (await db.DeviceCommandLogs.SingleAsync(log => log.CommandId == previous.Id)).EventType.Should().Be(expected);
    }

    [Fact]
    public async Task WakePacketSent_RemainsDispatchedUntilObservedAndCannotBeAgentAcknowledged()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        db.Devices.Add(new Device { Id = deviceId, DeviceCode = "WAKE-TEST", DisplayName = "Wake test", RegistrationStatus = "APPROVED" });
        await db.SaveChangesAsync();
        var calls = 0;
        var service = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db))
        {
            WakeSender = (device, _) => { device.Id.Should().Be(deviceId); calls++; return Task.FromResult<string?>(null); }
        };
        var command = await service.DispatchCommandAsync(deviceId, adminId, CommandTypes.Wake, null);
        calls.Should().Be(1);
        command!.CommandStatus.Should().Be("DISPATCHED");
        command.CompletedAt.Should().BeNull();
        command.ErrorMessage.Should().Contain("awaiting device reconnection");
        (await service.AcknowledgeCommandAsync(new CommandAckDto { DeviceId = deviceId, CommandId = command.Id, Status = "SUCCEEDED" })).Should().BeFalse();
        (await db.DeviceCommands.FindAsync(command.Id))!.CommandStatus.Should().Be("DISPATCHED");
        db.AuditLogs.Should().ContainSingle(x => x.TargetId == command.Id && x.Action == "COMMAND_DISPATCHED");
    }

    [Fact]
    public async Task DispatchCommand_WithDisallowedCommand_ThrowsArgumentException()
    {
        // Arrange
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var db = new GamingCafeDbContext(options);
        var cmdRepo = new CommandRepository(db);
        var deviceRepo = new DeviceRepository(db);
        var logRepo = new LogRepository(db);

        var service = new DeviceCommandService(cmdRepo, deviceRepo, logRepo);

        // Act
        Func<Task> act = async () =>
        {
            await service.DispatchCommandAsync(Guid.NewGuid(), Guid.NewGuid(), "FORMAT_C_DRIVE", "Malicious command");
        };

        // Assert
        await act.Should().ThrowAsync<ArgumentException>()
            .WithMessage("*allowed command allowlist*");
    }

    [Fact]
    public async Task AcknowledgeCommand_EnforcesWakeScheduledAndDistinctFailureRejectedUnsupportedRules()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        db.Devices.Add(new Device { Id = deviceId, DeviceCode = "ACK-UNIT", DisplayName = "ACK Unit" });
        db.Users.Add(new User { Id = adminId, Username = "ack-admin", PasswordHash = "hash" });

        var wakeCmd = new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, RequestedBy = adminId,
            CommandType = CommandTypes.Wake, CommandStatus = "DISPATCHED",
            DispatchedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddMinutes(2)
        };
        var lockCmd = new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, RequestedBy = adminId,
            CommandType = CommandTypes.Lock, CommandStatus = "DISPATCHED",
            DispatchedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddMinutes(2)
        };
        var rejectCmd = new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, RequestedBy = adminId,
            CommandType = CommandTypes.Unlock, CommandStatus = "DISPATCHED",
            DispatchedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddMinutes(2)
        };
        var unsupCmd = new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, RequestedBy = adminId,
            CommandType = CommandTypes.Hibernate, CommandStatus = "DISPATCHED",
            DispatchedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddMinutes(2)
        };
        db.DeviceCommands.AddRange(wakeCmd, lockCmd, rejectCmd, unsupCmd);
        await db.SaveChangesAsync();

        var service = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db));

        (await service.AcknowledgeCommandAsync(new CommandAckDto { CommandId = wakeCmd.Id, DeviceId = deviceId, Status = "SUCCEEDED" })).Should().BeFalse();
        (await service.AcknowledgeCommandAsync(new CommandAckDto { CommandId = lockCmd.Id, DeviceId = deviceId, Status = "SCHEDULED" })).Should().BeFalse();

        (await service.AcknowledgeCommandAsync(new CommandAckDto { CommandId = lockCmd.Id, DeviceId = deviceId, Status = "ACKNOWLEDGED" })).Should().BeTrue();
        (await db.DeviceCommands.FindAsync(lockCmd.Id))!.CompletedAt.Should().BeNull();
        (await service.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = lockCmd.Id, DeviceId = deviceId, Status = "FAILED", ErrorMessage = "Lock IPC failed"
        })).Should().BeTrue();
        var failed = (await db.DeviceCommands.FindAsync(lockCmd.Id))!;
        failed.CommandStatus.Should().Be("FAILED");
        failed.ErrorMessage.Should().Be("Lock IPC failed");
        failed.CompletedAt.Should().NotBeNull();
        (await service.AcknowledgeCommandAsync(new CommandAckDto { CommandId = lockCmd.Id, DeviceId = deviceId, Status = "SUCCEEDED" })).Should().BeFalse();

        (await service.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = rejectCmd.Id, DeviceId = deviceId, Status = "REJECTED", ErrorMessage = "Policy rejected"
        })).Should().BeTrue();
        (await service.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = unsupCmd.Id, DeviceId = deviceId, Status = "UNSUPPORTED", ErrorMessage = "Power state disabled"
        })).Should().BeTrue();
        (await db.DeviceCommands.FindAsync(rejectCmd.Id))!.CommandStatus.Should().Be("REJECTED");
        (await db.DeviceCommands.FindAsync(unsupCmd.Id))!.CommandStatus.Should().Be("UNSUPPORTED");
    }

    [Fact]
    public async Task UnknownPowerOutcome_ClearedByGetStatus_RestoresSessionStart()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        db.Devices.Add(new Device { Id = deviceId, DeviceCode = "SLEEP-CLR", DisplayName = "Sleep Clear", RegistrationStatus = RegistrationStatuses.Approved });

        var sleepCmd = new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, RequestedBy = adminId,
            CommandType = CommandTypes.Sleep, CommandStatus = "UNKNOWN",
            RequestedAt = DateTime.UtcNow.AddSeconds(-30),
            DispatchedAt = DateTime.UtcNow.AddSeconds(-29),
            CompletedAt = DateTime.UtcNow.AddSeconds(-25),
            ExpiresAt = DateTime.UtcNow.AddMinutes(4)
        };
        var getStatusCmd = new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, RequestedBy = adminId,
            CommandType = CommandTypes.GetStatus, CommandStatus = "DISPATCHED",
            RequestedAt = DateTime.UtcNow.AddSeconds(-2),
            DispatchedAt = DateTime.UtcNow.AddSeconds(-2),
            ExpiresAt = DateTime.UtcNow.AddMinutes(4)
        };
        db.DeviceCommands.AddRange(sleepCmd, getStatusCmd);
        await db.SaveChangesAsync();

        var cmdService = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db), db: db);
        var sessionRepo = new SessionRepository(db);

        // Before GET_STATUS confirmation, UNKNOWN still blocks
        await FluentActions.Invoking(() => sessionRepo.CreateSessionWithPowerCommandGuardAsync(
            new GamingSession { Id = Guid.NewGuid(), DeviceId = deviceId, SessionStatus = "ACTIVE", CustomerName = "Waiter" },
            new AuditLog())).Should().ThrowAsync<InvalidOperationException>();

        // Live GET_STATUS SUCCEEDED clears the stale UNKNOWN power reservation
        (await cmdService.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = getStatusCmd.Id, DeviceId = deviceId, Status = "SUCCEEDED", ExecutedAtUtc = DateTime.UtcNow
        })).Should().BeTrue();

        (await db.DeviceCommands.FindAsync(sleepCmd.Id))!.CommandStatus.Should().Be("CANCELLED");

        await sessionRepo.CreateSessionWithPowerCommandGuardAsync(
            new GamingSession { Id = Guid.NewGuid(), DeviceId = deviceId, SessionStatus = "ACTIVE", CustomerName = "Player" },
            new AuditLog());
        (await db.GamingSessions.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task EnterAndExitMaintenanceCommands_SyncDeviceMaintenanceState()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        db.Devices.Add(new Device { Id = deviceId, DeviceCode = "MAINT-CMD", DisplayName = "Maint Cmd", RegistrationStatus = RegistrationStatuses.Approved });

        var enterCmd = new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, RequestedBy = adminId,
            CommandType = CommandTypes.EnterMaintenance, CommandStatus = "DISPATCHED",
            Reason = "GPU driver update", DispatchedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddMinutes(5)
        };
        var exitCmd = new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, RequestedBy = adminId,
            CommandType = CommandTypes.ExitMaintenance, CommandStatus = "DISPATCHED",
            Reason = "Done", DispatchedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddMinutes(5)
        };
        db.DeviceCommands.AddRange(enterCmd, exitCmd);
        await db.SaveChangesAsync();

        var cmdService = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db), db: db);
        (await cmdService.AcknowledgeCommandAsync(new CommandAckDto { CommandId = enterCmd.Id, DeviceId = deviceId, Status = "SUCCEEDED" })).Should().BeTrue();
        (await db.Devices.FindAsync(deviceId))!.IsMaintenance.Should().BeTrue();

        (await cmdService.AcknowledgeCommandAsync(new CommandAckDto { CommandId = exitCmd.Id, DeviceId = deviceId, Status = "SUCCEEDED" })).Should().BeTrue();
        var after = (await db.Devices.FindAsync(deviceId))!;
        after.IsMaintenance.Should().BeFalse();
        after.DesiredKioskState.Should().Be("LOCKED");
    }

    [Fact]
    public async Task ApproveDevice_RelinksInactiveUnlinkedStation_AfterRevocation()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var branchId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        db.Branches.Add(new Branch { Id = branchId, Code = "MAIN", Name = "Main" });
        db.Devices.Add(new Device
        {
            Id = deviceId, BranchId = branchId, DeviceCode = "PC-02", DisplayName = "PC-02",
            RegistrationStatus = RegistrationStatuses.Pending, EnrollmentRevision = 2
        });
        db.DeviceCredentials.Add(new DeviceCredential
        {
            Id = Guid.NewGuid(), DeviceId = deviceId,
            CertificateThumbprint = new string('A', 64), CredentialStatus = CredentialStatuses.Pending, CreatedAt = DateTime.UtcNow
        });
        db.Stations.Add(new Station
        {
            Id = deviceId, BranchId = branchId, Code = "PC-02", DisplayName = "PC-02",
            StationType = "PC_STANDARD", IsActive = false, DeviceId = null
        });
        await db.SaveChangesAsync();

        var deviceService = new DeviceService(new DeviceRepository(db), new LogRepository(db), db);
        (await deviceService.ApproveDeviceAsync(deviceId, adminId, enrollmentRevision: 2)).Should().BeTrue();

        var station = await db.Stations.SingleAsync(s => s.Id == deviceId);
        station.DeviceId.Should().Be(deviceId);
        station.IsActive.Should().BeTrue();
    }
}
