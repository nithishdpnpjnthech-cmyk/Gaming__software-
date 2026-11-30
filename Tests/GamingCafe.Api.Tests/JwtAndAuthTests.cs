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
