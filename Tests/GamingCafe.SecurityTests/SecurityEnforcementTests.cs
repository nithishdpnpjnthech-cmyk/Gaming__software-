using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Security.Cryptography;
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

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private static (string Thumbprint, string PublicKeyPem, RSA Key) CreateRsaTestIdentity(string deviceCode)
    {
        var rsa = RSA.Create(2048);
        var thumbprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(deviceCode + Guid.NewGuid())));
        return (thumbprint, rsa.ExportSubjectPublicKeyInfoPem(), rsa);
    }

    private static string SignRsaPss(RSA rsa, string challenge)
    {
        byte[] sig = rsa.SignData(
            System.Text.Encoding.UTF8.GetBytes(challenge),
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pss);
        return Convert.ToBase64String(sig);
    }

    [Fact]
    public async Task Security_RsaPssChallengeResponse_ValidSignatureIssuesJwt()
    {
        var (_, authService, deviceService, _, jwt) = SetupEnvironment();
        var (thumb, pubPem, rsa) = CreateRsaTestIdentity("PC-RSA-OK");
        using (rsa)
        {
            var reg = await deviceService.RegisterDeviceAsync(new DeviceRegistrationRequestDto
            {
                DeviceCode = "PC-RSA-OK",
                DisplayName = "RSA OK",
                CertificateThumbprint = thumb,
                PublicKeyPem = pubPem
            });
            await deviceService.ApproveDeviceAsync(reg.BackendDeviceId, Guid.NewGuid());

            var chal = await authService.CreateDeviceChallengeAsync(new DeviceAuthChallengeRequestDto
            {
                DeviceId = reg.BackendDeviceId,
                DeviceCode = "PC-RSA-OK",
                CertificateThumbprint = thumb
            });
            chal.Should().NotBeNull();

            var auth = await authService.AuthenticateDeviceAsync(new DeviceAuthRequestDto
            {
                DeviceId = reg.BackendDeviceId,
                DeviceCode = "PC-RSA-OK",
                CertificateThumbprint = thumb,
                Challenge = chal!.Challenge,
                ChallengeSignature = SignRsaPss(rsa, chal.Challenge)
            });

            auth.Should().NotBeNull();
            auth!.AccessToken.Should().NotBeNullOrEmpty();
            jwt.ValidateToken(auth.AccessToken).Should().NotBeNull();
        }
    }

    [Fact]
    public async Task Security_RsaPssChallengeResponse_WrongPrivateKeyIsRejected()
    {
        var (_, authService, deviceService, _, _) = SetupEnvironment();
        var (thumb, pubPem, rsaRegistered) = CreateRsaTestIdentity("PC-RSA-WRONG");
        using var rsaAttacker = RSA.Create(2048);
        using (rsaRegistered)
        {
            var reg = await deviceService.RegisterDeviceAsync(new DeviceRegistrationRequestDto
            {
                DeviceCode = "PC-RSA-WRONG",
                DisplayName = "RSA Wrong Key",
                CertificateThumbprint = thumb,
                PublicKeyPem = pubPem
            });
            await deviceService.ApproveDeviceAsync(reg.BackendDeviceId, Guid.NewGuid());

            var chal = await authService.CreateDeviceChallengeAsync(new DeviceAuthChallengeRequestDto
            {
                DeviceId = reg.BackendDeviceId,
                DeviceCode = "PC-RSA-WRONG",
                CertificateThumbprint = thumb
            });

            var auth = await authService.AuthenticateDeviceAsync(new DeviceAuthRequestDto
            {
                DeviceId = reg.BackendDeviceId,
                DeviceCode = "PC-RSA-WRONG",
                CertificateThumbprint = thumb,
                Challenge = chal!.Challenge,
                ChallengeSignature = SignRsaPss(rsaAttacker, chal.Challenge)
            });

            auth.Should().BeNull();
        }
    }

    [Fact]
    public async Task Security_RsaPssChallengeResponse_ExpiredChallengeIsRejected()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = new GamingCafeDbContext(options);
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = "GamingCafeStrictSecurityTestingKey_RequiresAtLeast32BytesLength!",
            ["Jwt:Issuer"] = "Test",
            ["Jwt:Audience"] = "Test"
        }).Build();
        var time = new MutableTimeProvider();
        var authService = new AuthService(new UserRepository(db), new DeviceRepository(db), new LogRepository(db), new JwtTokenService(cfg), time);
        var deviceService = new DeviceService(new DeviceRepository(db), new LogRepository(db));

        var (thumb, pubPem, rsa) = CreateRsaTestIdentity("PC-RSA-EXP");
        using (rsa)
        {
            var reg = await deviceService.RegisterDeviceAsync(new DeviceRegistrationRequestDto
            {
                DeviceCode = "PC-RSA-EXP",
                DisplayName = "RSA Expired",
                CertificateThumbprint = thumb,
                PublicKeyPem = pubPem
            });
            await deviceService.ApproveDeviceAsync(reg.BackendDeviceId, Guid.NewGuid());

            var chal = await authService.CreateDeviceChallengeAsync(new DeviceAuthChallengeRequestDto
            {
                DeviceId = reg.BackendDeviceId,
                DeviceCode = "PC-RSA-EXP",
                CertificateThumbprint = thumb
            });

            time.Advance(TimeSpan.FromMinutes(6));

            var auth = await authService.AuthenticateDeviceAsync(new DeviceAuthRequestDto
            {
                DeviceId = reg.BackendDeviceId,
                DeviceCode = "PC-RSA-EXP",
                CertificateThumbprint = thumb,
                Challenge = chal!.Challenge,
                ChallengeSignature = SignRsaPss(rsa, chal.Challenge)
            });

            auth.Should().BeNull();
        }
    }

    [Fact]
    public async Task Security_RsaPssChallengeResponse_ReusedChallengeIsRejected()
    {
        var (_, authService, deviceService, _, _) = SetupEnvironment();
        var (thumb, pubPem, rsa) = CreateRsaTestIdentity("PC-RSA-REPLAY");
        using (rsa)
        {
            var reg = await deviceService.RegisterDeviceAsync(new DeviceRegistrationRequestDto
            {
                DeviceCode = "PC-RSA-REPLAY",
                DisplayName = "RSA Replay",
                CertificateThumbprint = thumb,
                PublicKeyPem = pubPem
            });
            await deviceService.ApproveDeviceAsync(reg.BackendDeviceId, Guid.NewGuid());

            var chal = await authService.CreateDeviceChallengeAsync(new DeviceAuthChallengeRequestDto
            {
                DeviceId = reg.BackendDeviceId,
                DeviceCode = "PC-RSA-REPLAY",
                CertificateThumbprint = thumb
            });
            string sig = SignRsaPss(rsa, chal!.Challenge);

            var first = await authService.AuthenticateDeviceAsync(new DeviceAuthRequestDto
            {
                DeviceId = reg.BackendDeviceId,
                DeviceCode = "PC-RSA-REPLAY",
                CertificateThumbprint = thumb,
                Challenge = chal.Challenge,
                ChallengeSignature = sig
            });
            first.Should().NotBeNull();

            var replay = await authService.AuthenticateDeviceAsync(new DeviceAuthRequestDto
            {
                DeviceId = reg.BackendDeviceId,
                DeviceCode = "PC-RSA-REPLAY",
                CertificateThumbprint = thumb,
                Challenge = chal.Challenge,
                ChallengeSignature = sig
            });
            replay.Should().BeNull("Challenges must be single-use.");
        }
    }

    [Fact]
    public async Task Security_RsaPssChallengeResponse_UnknownDeviceAndThumbprintMismatchRejected()
    {
        var (_, authService, deviceService, _, _) = SetupEnvironment();
        var unknown = await authService.CreateDeviceChallengeAsync(new DeviceAuthChallengeRequestDto
        {
            DeviceId = Guid.NewGuid(),
            DeviceCode = "PC-UNKNOWN",
            CertificateThumbprint = "UNKNOWN"
        });
        unknown.Should().BeNull();

        var (thumb1, pubPem1, rsa1) = CreateRsaTestIdentity("PC-MISMATCH-1");
        var (thumb2, pubPem2, _) = CreateRsaTestIdentity("PC-MISMATCH-2");
        using (rsa1)
        {
            var r1 = await deviceService.RegisterDeviceAsync(new DeviceRegistrationRequestDto
            {
                DeviceCode = "PC-MISMATCH-1",
                DisplayName = "M1",
                CertificateThumbprint = thumb1,
                PublicKeyPem = pubPem1
            });
            var r2 = await deviceService.RegisterDeviceAsync(new DeviceRegistrationRequestDto
            {
                DeviceCode = "PC-MISMATCH-2",
                DisplayName = "M2",
                CertificateThumbprint = thumb2,
                PublicKeyPem = pubPem2
            });
            await deviceService.ApproveDeviceAsync(r1.BackendDeviceId, Guid.NewGuid());
            await deviceService.ApproveDeviceAsync(r2.BackendDeviceId, Guid.NewGuid());

            var mismatch = await authService.CreateDeviceChallengeAsync(new DeviceAuthChallengeRequestDto
            {
                DeviceId = r1.BackendDeviceId,
                DeviceCode = "PC-MISMATCH-1",
                CertificateThumbprint = thumb2
            });
            mismatch.Should().BeNull();
        }
    }
}
