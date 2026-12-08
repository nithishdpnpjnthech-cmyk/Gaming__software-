using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using GamingCafe.ClientAgent.Security;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.IntegrationTests;

public class IntegrationWorkflowTests : IDisposable
{
    private readonly DirectoryInfo _identityDirectory = Directory.CreateTempSubdirectory("GamingCafeWorkflow-");

    public void Dispose()
    {
        File.Delete(Path.Combine(_identityDirectory.FullName, "identity.bin"));
        _identityDirectory.Delete();
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private (GamingCafeDbContext, DeviceService, AuthService, DeviceCommandService, DashboardService) CreateServices(
        TimeProvider? clock = null)
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var db = new GamingCafeDbContext(options);

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = "GamingCafeLongSecurityKeyForTestingIntegrationEndToEndWorkflow32Bytes!",
            ["Jwt:Issuer"] = "GamingCafeIntegration",
            ["Jwt:Audience"] = "GamingCafeClients"
        }).Build();

        var userRepo = new UserRepository(db);
        var deviceRepo = new DeviceRepository(db);
        var cmdRepo = new CommandRepository(db);
        var logRepo = new LogRepository(db);
        var settingsRepo = new SystemSettingsRepository(db);

        var jwt = new JwtTokenService(config);

        var authService = new AuthService(userRepo, deviceRepo, logRepo, jwt, clock);
        var deviceService = new DeviceService(deviceRepo, logRepo);
        var cmdService = new DeviceCommandService(cmdRepo, deviceRepo, logRepo);
        var dashboard = new DashboardService(deviceRepo, logRepo, settingsRepo, new SessionRepository(db));

        return (db, deviceService, authService, cmdService, dashboard);
    }

    [Fact]
    public async Task DeviceProof_RequiresApprovedIdentityAndMatchingKey_AndConsumesChallengeOnce()
    {
        var clock = new TestClock();
        var (db, devices, auth, _, _) = CreateServices(clock);
        await using var ownedDb = db;
        var agent = new DeviceIdentityManager(_identityDirectory.FullName);
        await agent.InitializeAsync();
        var identity = agent.Identity;
        var enrollment = await devices.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = identity.DeviceCode,
            DisplayName = "Proof test station",
            CertificateThumbprint = identity.CertificateThumbprint
        });
        var request = new DeviceAuthChallengeRequestDto
        {
            DeviceId = enrollment.BackendDeviceId,
            DeviceCode = identity.DeviceCode,
            CertificateThumbprint = identity.CertificateThumbprint
        };
        (await auth.CreateDeviceChallengeAsync(request)).Should().BeNull();
        Func<Task> rebind = () => devices.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = identity.DeviceCode,
            DisplayName = "Different credential",
            CertificateThumbprint = new string('F', 64)
        });
        await rebind.Should().ThrowAsync<InvalidOperationException>();
        (await devices.ApproveDeviceAsync(request.DeviceId, Guid.NewGuid())).Should().BeTrue();
        request.DeviceCode = "WRONG-DEVICE";
        (await auth.CreateDeviceChallengeAsync(request)).Should().BeNull();
        request.DeviceCode = identity.DeviceCode;

        async Task<DeviceAuthRequestDto> CreateProofAsync()
        {
            var nonce = await auth.CreateDeviceChallengeAsync(request);
            nonce.Should().NotBeNull();
            return new DeviceAuthRequestDto
            {
                DeviceId = request.DeviceId,
                DeviceCode = request.DeviceCode,
                CertificateThumbprint = request.CertificateThumbprint,
                Challenge = nonce!.Challenge,
                CertificateBase64 = identity.CertificateBase64,
                ChallengeSignature = agent.SignChallenge(nonce.Challenge)
            };
        }

        var expired = await CreateProofAsync();
        clock.Now = clock.Now.AddMinutes(5);
        (await auth.AuthenticateDeviceAsync(expired)).Should().BeNull();

        var wrongKey = await CreateProofAsync();
        using var unrelatedKey = RSA.Create(2048);
        wrongKey.ChallengeSignature = Convert.ToHexString(unrelatedKey.SignData(
            Encoding.UTF8.GetBytes(wrongKey.Challenge), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        (await auth.AuthenticateDeviceAsync(wrongKey)).Should().BeNull();
        wrongKey.ChallengeSignature = agent.SignChallenge(wrongKey.Challenge);
        (await auth.AuthenticateDeviceAsync(wrongKey)).Should().BeNull();

        var valid = await CreateProofAsync();
        (await auth.AuthenticateDeviceAsync(valid)).Should().NotBeNull();
        var next = await CreateProofAsync();
        (await auth.AuthenticateDeviceAsync(valid)).Should().BeNull();
        (await auth.AuthenticateDeviceAsync(next)).Should().NotBeNull();

        var revoked = await CreateProofAsync();
        (await devices.RevokeDeviceAsync(request.DeviceId, Guid.NewGuid())).Should().BeTrue();
        (await auth.AuthenticateDeviceAsync(revoked)).Should().BeNull();
    }

    [Fact]
    public async Task CompleteDeviceLifecycle_FromRegistrationToApprovalAuthHeartbeatAndRevocation()
    {
        var (db, deviceService, authService, cmdService, dashboard) = CreateServices();
        var adminId = Guid.NewGuid();

        // Seed admin user in db
        await db.Users.AddAsync(new User
        {
            Id = adminId,
            Username = "admin_test",
            PasswordHash = "hash",
            Email = "admin@gamingcafe.local",
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        // 1. Agent Generates Local Identity
        var agentIdentity = new DeviceIdentityManager(_identityDirectory.FullName);
        await agentIdentity.InitializeAsync();
        var localId = agentIdentity.Identity;

        // 2. Agent Sends Registration Request
        var regDto = new DeviceRegistrationRequestDto
        {
            DeviceCode = localId.DeviceCode,
            DisplayName = localId.Hostname,
            Hostname = localId.Hostname,
            HardwareFingerprintHash = localId.HardwareFingerprintHash,
            AgentVersion = "1.0.0",
            CertificateThumbprint = localId.CertificateThumbprint,
            CertificateSerialNumber = localId.CertificateSerialNumber,
            CertificateSubject = localId.CertificateSubject
        };

        var regResponse = await deviceService.RegisterDeviceAsync(regDto);
        regResponse.Should().NotBeNull();
        regResponse.RegistrationStatus.Should().Be("PENDING");
        var backendDeviceId = regResponse.BackendDeviceId;

        // 3. Unapproved Device Attempting Login is Denied
        var unapprovedChallenge = await authService.CreateDeviceChallengeAsync(new DeviceAuthChallengeRequestDto
        {
            DeviceId = backendDeviceId,
            DeviceCode = localId.DeviceCode,
            CertificateThumbprint = localId.CertificateThumbprint
        });
        unapprovedChallenge.Should().BeNull(); // Denied because not approved!

        // 4. Admin Approves Device in Dashboard
        bool approved = await deviceService.ApproveDeviceAsync(backendDeviceId, adminId);
        approved.Should().BeTrue();

        var approvalStatus = await deviceService.GetApprovalStatusAsync(backendDeviceId, localId.DeviceCode);
        approvalStatus.RegistrationStatus.Should().Be("APPROVED");
        approvalStatus.CredentialStatus.Should().Be("ACTIVE");

        // 5. Approved Device Requests Challenge & Authenticates
        var challengeResponse = await authService.CreateDeviceChallengeAsync(new DeviceAuthChallengeRequestDto
        {
            DeviceId = backendDeviceId,
            DeviceCode = localId.DeviceCode,
            CertificateThumbprint = localId.CertificateThumbprint
        });
        challengeResponse.Should().NotBeNull();
        challengeResponse!.Challenge.Should().NotBeNullOrEmpty();

        // Agent Signs Challenge
        string signature = agentIdentity.SignChallenge(challengeResponse.Challenge);

        // Submit Authentication Request
        var authResult = await authService.AuthenticateDeviceAsync(new DeviceAuthRequestDto
        {
            DeviceId = backendDeviceId,
            DeviceCode = localId.DeviceCode,
            CertificateThumbprint = localId.CertificateThumbprint,
            Challenge = challengeResponse.Challenge,
            ChallengeSignature = signature,
            CertificateBase64 = localId.CertificateBase64
        });

        authResult.Should().NotBeNull();
        authResult!.AccessToken.Should().NotBeNullOrEmpty();
        authResult.DeviceId.Should().Be(backendDeviceId);

        // 6. Device Heartbeat Received
        var deviceRepo = new DeviceRepository(db);
        await deviceRepo.AddHeartbeatAsync(new DeviceHeartbeat
        {
            DeviceId = backendDeviceId,
            AgentVersion = "1.0.0",
            ReceivedAt = DateTime.UtcNow
        });
        await deviceRepo.UpdateDeviceStatusAsync(new DeviceStatus
        {
            DeviceId = backendDeviceId,
            LastSeenAt = DateTime.UtcNow,
            ReportedPowerState = "ON"
        });

        // 7. Verify Device is now ONLINE
        var summary = await dashboard.GetDashboardSummaryAsync();
        summary.OnlineDevices.Should().Be(1);
        summary.Devices.First(d => d.Id == backendDeviceId).IsOnline.Should().BeTrue();

        // 8. Admin Dispatches Remote Command
        var cmd = await cmdService.DispatchCommandAsync(backendDeviceId, adminId, CommandTypes.Lock, "Lock station");
        cmd.Should().NotBeNull();
        cmd!.CommandStatus.Should().Be("PENDING");
        cmd.ErrorMessage.Should().Be("Device offline; command is queued until the agent reconnects.");

        // 9. Agent Acknowledges Command
        bool ackResult = await cmdService.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = cmd.Id,
            DeviceId = backendDeviceId,
            Status = "SUCCEEDED"
        });
        ackResult.Should().BeFalse();

        var history = await cmdService.GetCommandsForDeviceAsync(backendDeviceId);
        history.First(c => c.Id == cmd.Id).CommandStatus.Should().Be("PENDING");

        // 10. Admin Revokes Device
        bool revoked = await deviceService.RevokeDeviceAsync(backendDeviceId, adminId);
        revoked.Should().BeTrue();

        // Subsequent Challenge Attempt is Denied!
        var revokedChallenge = await authService.CreateDeviceChallengeAsync(new DeviceAuthChallengeRequestDto
        {
            DeviceId = backendDeviceId,
            DeviceCode = localId.DeviceCode,
            CertificateThumbprint = localId.CertificateThumbprint
        });
        revokedChallenge.Should().BeNull();
    }
}
