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

namespace GamingCafe.SecurityTests;

public class SecurityEnforcementTests
{
    private (GamingCafeDbContext, AuthService, DeviceService, DeviceCommandService, JwtTokenService) SetupEnvironment()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var db = new GamingCafeDbContext(options);

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = "GamingCafeStrictSecurityTestingKey_RequiresAtLeast32BytesLength!",
            ["Jwt:Issuer"] = "GamingCafeSecurityTest",
            ["Jwt:Audience"] = "GamingCafeSecurityAudience",
            ["Jwt:UserTokenExpiryMinutes"] = "60",
            ["Jwt:DeviceTokenExpiryMinutes"] = "15"
        }).Build();

        var userRepo = new UserRepository(db);
        var deviceRepo = new DeviceRepository(db);
        var cmdRepo = new CommandRepository(db);
        var logRepo = new LogRepository(db);

        var jwt = new JwtTokenService(config);
        var authService = new AuthService(userRepo, deviceRepo, logRepo, jwt);
        var deviceService = new DeviceService(deviceRepo, logRepo);
        var cmdService = new DeviceCommandService(cmdRepo, deviceRepo, logRepo);

        return (db, authService, deviceService, cmdService, jwt);
    }

    [Fact]
    public async Task Security_UnapprovedDeviceLogin_IsStrictlyDenied()
    {
        var (_, authService, deviceService, _, _) = SetupEnvironment();

        var reg = await deviceService.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-UNAPPROVED",
            DisplayName = "Unapproved Station",
            CertificateThumbprint = "THUMB_UNAPP"
        });

        var challenge = await authService.CreateDeviceChallengeAsync(new DeviceAuthChallengeRequestDto
        {
            DeviceId = reg.BackendDeviceId,
            DeviceCode = "PC-UNAPPROVED",
            CertificateThumbprint = "THUMB_UNAPP"
        });

        challenge.Should().BeNull("Unapproved devices must never be issued authentication challenges.");
    }

    [Fact]
    public async Task Security_InvalidChallengeSignature_IsRejected()
    {
        var (_, authService, deviceService, _, _) = SetupEnvironment();
        var adminId = Guid.NewGuid();

        var reg = await deviceService.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-BADSIGN",
            DisplayName = "Bad Signature Station",
            CertificateThumbprint = "THUMB_BADSIGN"
        });

        await deviceService.ApproveDeviceAsync(reg.BackendDeviceId, adminId);

        var challenge = await authService.CreateDeviceChallengeAsync(new DeviceAuthChallengeRequestDto
        {
            DeviceId = reg.BackendDeviceId,
            DeviceCode = "PC-BADSIGN",
            CertificateThumbprint = "THUMB_BADSIGN"
        });

        challenge.Should().NotBeNull();

        // Submit completely bogus signature
        var authResult = await authService.AuthenticateDeviceAsync(new DeviceAuthRequestDto
        {
            DeviceId = reg.BackendDeviceId,
            DeviceCode = "PC-BADSIGN",
            CertificateThumbprint = "THUMB_BADSIGN",
            Challenge = challenge!.Challenge,
            ChallengeSignature = "DEADBEEF12345678"
        });

        authResult.Should().BeNull("Invalid challenge signature must fail device authentication.");
    }

    [Fact]
    public async Task Security_RevokedCredentials_CannotAuthenticate()
    {
        var (_, authService, deviceService, _, _) = SetupEnvironment();
        var adminId = Guid.NewGuid();

        var reg = await deviceService.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-REVOKED",
            DisplayName = "Revoked Station",
            CertificateThumbprint = "THUMB_REVOKED"
        });

        await deviceService.ApproveDeviceAsync(reg.BackendDeviceId, adminId);
        await deviceService.RevokeDeviceAsync(reg.BackendDeviceId, adminId);

        var challenge = await authService.CreateDeviceChallengeAsync(new DeviceAuthChallengeRequestDto
        {
            DeviceId = reg.BackendDeviceId,
            DeviceCode = "PC-REVOKED",
            CertificateThumbprint = "THUMB_REVOKED"
        });

        challenge.Should().BeNull("Revoked device credentials must be rejected immediately.");
    }

    [Fact]
    public async Task Security_ExpiredCredentials_AreRejected_And_ControlledReEnrollment_Succeeds()
    {
        var (db, authService, deviceService, _, _) = SetupEnvironment();
        var adminId = Guid.NewGuid();

        var reg = await deviceService.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-LIFECYCLE",
            DisplayName = "Lifecycle Station",
            CertificateThumbprint = "THUMB_ORIGINAL"
        });
        await deviceService.ApproveDeviceAsync(reg.BackendDeviceId, adminId);

        // Expire the issued credential directly in isolated DB
        var cred = db.DeviceCredentials.Single(c => c.DeviceId == reg.BackendDeviceId && c.CredentialStatus == "ACTIVE");
        cred.ExpiresAt = DateTime.UtcNow.AddMinutes(-5);
        await db.SaveChangesAsync();

        var expiredChallenge = await authService.CreateDeviceChallengeAsync(new DeviceAuthChallengeRequestDto
        {
            DeviceId = reg.BackendDeviceId,
            DeviceCode = "PC-LIFECYCLE",
            CertificateThumbprint = "THUMB_ORIGINAL"
        });
        expiredChallenge.Should().BeNull("Expired device credentials must be rejected.");

        // Revoking prevents hijacking the same DeviceCode with a different key; controlled re-enrollment uses a fresh device code + admin approval
        await deviceService.RevokeDeviceAsync(reg.BackendDeviceId, adminId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => deviceService.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-LIFECYCLE",
            DisplayName = "Lifecycle Station",
            CertificateThumbprint = "THUMB_RENEWED"
        }));

        var reEnroll = await deviceService.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-LIFECYCLE-RENEWED",
            DisplayName = "Lifecycle Station",
            CertificateThumbprint = "THUMB_RENEWED"
        });
        reEnroll.BackendDeviceId.Should().NotBe(reg.BackendDeviceId);
        await deviceService.ApproveDeviceAsync(reEnroll.BackendDeviceId, adminId);

        // Old thumbprint still rejected; new thumbprint succeeds
        (await authService.CreateDeviceChallengeAsync(new DeviceAuthChallengeRequestDto
        {
            DeviceId = reg.BackendDeviceId,
            DeviceCode = "PC-LIFECYCLE",
            CertificateThumbprint = "THUMB_ORIGINAL"
        })).Should().BeNull();

        (await authService.CreateDeviceChallengeAsync(new DeviceAuthChallengeRequestDto
        {
            DeviceId = reEnroll.BackendDeviceId,
            DeviceCode = "PC-LIFECYCLE-RENEWED",
            CertificateThumbprint = "THUMB_RENEWED"
        })).Should().NotBeNull();
    }

    [Fact]
    public void Security_DeviceToken_DoesNotHaveAdminClaims()
    {
        var (_, _, _, _, jwt) = SetupEnvironment();

        var device = new Device
        {
            Id = Guid.NewGuid(),
            DeviceCode = "PC-SANDBOX"
        };

        var token = jwt.GenerateDeviceToken(device, "THUMB_TEST");
        var principal = jwt.ValidateToken(token);

        principal.Should().NotBeNull();
        principal!.IsInRole("SUPER_ADMIN").Should().BeFalse();
        principal.IsInRole("ADMIN").Should().BeFalse();
        principal.IsInRole("STAFF").Should().BeFalse();
        principal.IsInRole("Device").Should().BeTrue();
    }

    [Fact]
    public void Security_TamperedToken_FailsValidation()
    {
        var (_, _, _, _, jwt) = SetupEnvironment();

        var device = new Device
        {
            Id = Guid.NewGuid(),
            DeviceCode = "PC-ORIGINAL"
        };

        var token = jwt.GenerateDeviceToken(device, "THUMB_TEST");
        string tamperedToken = token.Substring(0, token.Length - 6) + "XXXXXX";

        var principal = jwt.ValidateToken(tamperedToken);
        principal.Should().BeNull("Tampered or modified JWT must fail cryptographic verification.");
    }

    [Fact]
    public async Task Security_DeviceCannotImpersonateAnotherDevice()
    {
        var (_, authService, deviceService, _, _) = SetupEnvironment();
        var adminId = Guid.NewGuid();

        // Device A
        var regA = await deviceService.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-A",
            DisplayName = "Station A",
            CertificateThumbprint = "THUMB_A"
        });
        await deviceService.ApproveDeviceAsync(regA.BackendDeviceId, adminId);

        // Device B
        var regB = await deviceService.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-B",
            DisplayName = "Station B",
            CertificateThumbprint = "THUMB_B"
        });
        await deviceService.ApproveDeviceAsync(regB.BackendDeviceId, adminId);

        // Attempt to request challenge with Device A's ID but Device B's thumbprint
        var spoofedChallenge = await authService.CreateDeviceChallengeAsync(new DeviceAuthChallengeRequestDto
        {
            DeviceId = regA.BackendDeviceId,
            DeviceCode = "PC-A",
            CertificateThumbprint = "THUMB_B" // Spoofed!
        });

        spoofedChallenge.Should().BeNull("Device credentials must strictly belong to the matching backend device ID.");
    }

    [Fact]
    public async Task Security_UnauthorizedCommands_AreStrictlyRejected()
    {
        var (_, _, deviceService, cmdService, _) = SetupEnvironment();
        var adminId = Guid.NewGuid();

        var reg = await deviceService.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-CMD-TEST",
            DisplayName = "Command Test Station",
            CertificateThumbprint = "THUMB_CMD"
        });
        await deviceService.ApproveDeviceAsync(reg.BackendDeviceId, adminId);

        // Attempting to dispatch an arbitrary shell command
        Func<Task> dispatch = async () =>
        {
            await cmdService.DispatchCommandAsync(
                reg.BackendDeviceId,
                adminId,
                "POWERSHELL_DOWNLOAD_AND_EXECUTE",
                "Malicious injection attempt");
        };

        await dispatch.Should().ThrowAsync<ArgumentException>()
            .WithMessage("*allowed command allowlist*");
    }
}
