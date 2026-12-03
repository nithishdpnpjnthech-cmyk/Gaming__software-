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
}
