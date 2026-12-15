using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.Api.Tests;

public class DeviceRegistrationTests
{
    private GamingCafeDbContext CreateInMemoryDbContext()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new GamingCafeDbContext(options);
    }

    [Fact]
    public async Task RegisterDevice_WithValidPayload_CreatesPendingDeviceAndCredentials()
    {
        // Arrange
        using var db = CreateInMemoryDbContext();
        var deviceRepo = new DeviceRepository(db);
        var logRepo = new LogRepository(db);
        var service = new DeviceService(deviceRepo, logRepo);

        var request = new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-TEST01",
            DisplayName = "Gaming Station 01",
            Hostname = "  DESKTOP-TEST  ",
            AgentVersion = "1.0.0",
            CertificateThumbprint = "A1B2C3D4E5F67890",
            CertificateSerialNumber = "12345",
            CertificateSubject = "CN=GamingCafe-Device-PC-TEST01"
        };

        // Act
        var result = await service.RegisterDeviceAsync(request);

        // Assert
        result.Should().NotBeNull();
        result.BackendDeviceId.Should().NotBeEmpty();
        result.DeviceCode.Should().Be("PC-TEST01");
        result.RegistrationStatus.Should().Be("PENDING");

        var saved = await db.Devices.Include(d => d.Credentials).FirstOrDefaultAsync(d => d.Id == result.BackendDeviceId);
        saved.Should().NotBeNull();
        saved!.RegistrationStatus.Should().Be("PENDING");
        saved.Hostname.Should().Be("DESKTOP-TEST");
        saved.Credentials.Should().HaveCount(1);
        saved.Credentials.First().CredentialStatus.Should().Be("PENDING");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public async Task RegisterDevice_WithoutUsableHostname_SavesNull(string? hostname)
    {
        using var db = CreateInMemoryDbContext();
        var service = new DeviceService(new DeviceRepository(db), new LogRepository(db));

        var result = await service.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-TEST02",
            DisplayName = "Gaming Station 02",
            CertificateThumbprint = "A1B2C3D4E5F67890",
            Hostname = hostname
        });

        result.RegistrationStatus.Should().Be(RegistrationStatuses.Pending);
        var saved = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == result.BackendDeviceId);
        saved.Hostname.Should().BeNull();
    }

    [Theory]
    [InlineData(null, "DESKTOP-TEST")]
    [InlineData("", "DESKTOP-TEST")]
    [InlineData(" \t ", "DESKTOP-TEST")]
    [InlineData("  DESKTOP-RENAMED  ", "DESKTOP-RENAMED")]
    public async Task RegisterDevice_WithExistingPendingIdentity_UpdatesOnlyUsableHostname(string? hostname, string expected)
    {
        using var db = CreateInMemoryDbContext();
        var service = new DeviceService(new DeviceRepository(db), new LogRepository(db));
        var request = new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-TEST03",
            DisplayName = "Gaming Station 03",
            CertificateThumbprint = "A1B2C3D4E5F67890",
            Hostname = "DESKTOP-TEST"
        };
        var first = await service.RegisterDeviceAsync(request);

        request.Hostname = hostname;
        var repeated = await service.RegisterDeviceAsync(request);

        repeated.BackendDeviceId.Should().Be(first.BackendDeviceId);
        repeated.RegistrationStatus.Should().Be(RegistrationStatuses.Pending);
        var saved = await db.Devices.AsNoTracking().Include(d => d.Credentials).SingleAsync(d => d.Id == first.BackendDeviceId);
        saved.Hostname.Should().Be(expected);
        saved.EnrollmentRevision.Should().Be(1);
        saved.Credentials.Should().ContainSingle().Which.CertificateThumbprint.Should().Be(request.CertificateThumbprint);
    }

    [Fact]
    public async Task ApproveDevice_SetsRegistrationApproved_AndCredentialActive()
    {
        // Arrange
        using var db = CreateInMemoryDbContext();
        var deviceRepo = new DeviceRepository(db);
        var logRepo = new LogRepository(db);
        var service = new DeviceService(deviceRepo, logRepo);
        var adminId = Guid.NewGuid();

        var reg = await service.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-APPROVE01",
            DisplayName = "Station 1",
            CertificateThumbprint = "THUMBPRINT123"
        });

        // Act
        bool approved = await service.ApproveDeviceAsync(reg.BackendDeviceId, adminId);

        // Assert
        approved.Should().BeTrue();

        var device = await db.Devices.Include(d => d.Credentials).FirstAsync(d => d.Id == reg.BackendDeviceId);
        device.RegistrationStatus.Should().Be("APPROVED");
        device.ApprovedBy.Should().Be(adminId);
        device.ApprovedAt.Should().NotBeNull();
        device.Credentials.First().CredentialStatus.Should().Be("ACTIVE");
        device.Credentials.First().IssuedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task RejectDevice_SetsRegistrationRejected_AndCredentialRevoked()
    {
        // Arrange
        using var db = CreateInMemoryDbContext();
        var deviceRepo = new DeviceRepository(db);
        var logRepo = new LogRepository(db);
        var service = new DeviceService(deviceRepo, logRepo);
        var adminId = Guid.NewGuid();

        var reg = await service.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-REJECT01",
            DisplayName = "Station Reject",
            CertificateThumbprint = "THUMBPRINT_REJ"
        });

        // Act
        bool rejected = await service.RejectDeviceAsync(reg.BackendDeviceId, adminId);

        // Assert
        rejected.Should().BeTrue();
        var device = await db.Devices.Include(d => d.Credentials).FirstAsync(d => d.Id == reg.BackendDeviceId);
        device.RegistrationStatus.Should().Be("REJECTED");
        device.Credentials.First().CredentialStatus.Should().Be("REVOKED");
    }

    [Fact]
    public async Task RevokeDevice_RevokesCredentials_AndLogsSecurityEvent()
    {
        // Arrange
        using var db = CreateInMemoryDbContext();
        var deviceRepo = new DeviceRepository(db);
        var logRepo = new LogRepository(db);
        var service = new DeviceService(deviceRepo, logRepo);
        var adminId = Guid.NewGuid();

        var reg = await service.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-REVOKE01",
            DisplayName = "Station Revoke",
            CertificateThumbprint = "THUMBPRINT_REV"
        });

        await service.ApproveDeviceAsync(reg.BackendDeviceId, adminId);

        // Act
        bool revoked = await service.RevokeDeviceAsync(reg.BackendDeviceId, adminId);

        // Assert
        revoked.Should().BeTrue();
        var device = await db.Devices.Include(d => d.Credentials).FirstAsync(d => d.Id == reg.BackendDeviceId);
        device.RegistrationStatus.Should().Be("REVOKED");
        device.Credentials.First().CredentialStatus.Should().Be("REVOKED");

        var events = await db.SecurityEvents.Where(e => e.DeviceId == reg.BackendDeviceId).ToListAsync();
        events.Should().Contain(e => e.EventType == "DEVICE_CREDENTIAL_REVOKED" && e.Outcome == "DENIED");
    }

    [Fact]
    public async Task AuthorizedReenrollment_RestoresRecordedUnassignedStation_ForTheSameDevice()
    {
        using var db = CreateInMemoryDbContext();
        var service = new DeviceService(new DeviceRepository(db), new LogRepository(db), db: db);
        var adminId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var registration = await service.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-02",
            DisplayName = "PC-02",
            CertificateThumbprint = "OLD-CERTIFICATE"
        });
        var device = await db.Devices.SingleAsync(value => value.Id == registration.BackendDeviceId);
        device.BranchId = branchId;
        await db.SaveChangesAsync();
        await service.ApproveDeviceAsync(device.Id, adminId);

        var station = new Station
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            Code = "PC-02",
            DisplayName = "PC-02",
            IsActive = true,
            DeviceId = device.Id,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.Stations.Add(station);
        await db.SaveChangesAsync();

        await service.RevokeDeviceAsync(device.Id, adminId);
        // PostgreSQL's approved-device trigger clears this link on revocation.
        station.DeviceId = null;
        await db.SaveChangesAsync();

        await service.AuthorizeReenrollmentAsync(device.Id, adminId);
        await service.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-02",
            DisplayName = "PC-02",
            CertificateThumbprint = "REPLACEMENT-CERTIFICATE"
        });
        await service.ApproveDeviceAsync(device.Id, adminId, enrollmentRevision: 2);

        (await db.Stations.SingleAsync(value => value.Id == station.Id)).DeviceId.Should().Be(device.Id);
        db.AuditLogs.Should().Contain(log => log.Action == "STATION_ASSIGNMENT_RESTORED_AFTER_REENROLLMENT" && log.TargetId == station.Id);
    }

    // K01.03: a PC that is re-enrolled gets its own station back, and never takes one from another PC or branch.
    // The two "legacy" cases are revocations recorded before the audit row carried PriorStationId: the station is then
    // found by the old rule (its id equals the device id). The same-branch one proves that rule still works; the
    // other proves it also stays inside the branch.
    [Theory]
    [InlineData("assigned-to-another-device", false)]
    [InlineData("station-in-another-branch", false)]
    [InlineData("legacy-id-in-another-branch", false)]
    [InlineData("legacy-id-in-same-branch", true)]
    public async Task AuthorizedReenrollment_NeverTakesAStationThatBelongsToAnotherDeviceOrBranch(string scenario, bool restored)
    {
        using var db = CreateInMemoryDbContext();
        var service = new DeviceService(new DeviceRepository(db), new LogRepository(db), db: db);
        var adminId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var registration = await service.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-03", DisplayName = "PC-03", CertificateThumbprint = "OLD-CERTIFICATE"
        });
        var device = await db.Devices.SingleAsync(value => value.Id == registration.BackendDeviceId);
        device.BranchId = branchId;
        await db.SaveChangesAsync();
        await service.ApproveDeviceAsync(device.Id, adminId);

        var otherDevice = new Device
        {
            Id = Guid.NewGuid(), BranchId = branchId, DeviceCode = "PC-OTHER", DisplayName = "PC-OTHER",
            RegistrationStatus = RegistrationStatuses.Approved
        };
        db.Devices.Add(otherDevice);
        var legacy = scenario.StartsWith("legacy", StringComparison.Ordinal);
        var station = new Station
        {
            Id = legacy ? device.Id : Guid.NewGuid(), BranchId = branchId, Code = "PC-03", DisplayName = "PC-03", IsActive = true,
            DeviceId = device.Id, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };
        db.Stations.Add(station);
        await db.SaveChangesAsync();

        await service.RevokeDeviceAsync(device.Id, adminId);
        if (legacy)
            foreach (var log in db.AuditLogs.Where(value => value.Action == "DEVICE_REVOKED" && value.TargetId == device.Id).ToList())
                log.Details = "{}";
        // PostgreSQL's approved-device trigger clears the link on revocation; then the world moves on.
        station.DeviceId = scenario == "assigned-to-another-device" ? otherDevice.Id : null;
        if (scenario is "station-in-another-branch" or "legacy-id-in-another-branch") station.BranchId = Guid.NewGuid();
        await db.SaveChangesAsync();

        await service.AuthorizeReenrollmentAsync(device.Id, adminId);
        await service.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-03", DisplayName = "PC-03", CertificateThumbprint = "REPLACEMENT-CERTIFICATE"
        });
        await service.ApproveDeviceAsync(device.Id, adminId, enrollmentRevision: 2);

        var after = await db.Stations.SingleAsync(value => value.Id == station.Id);
        after.DeviceId.Should().Be(restored ? device.Id : scenario == "assigned-to-another-device" ? otherDevice.Id : null);
        db.AuditLogs.Any(log => log.Action == "STATION_ASSIGNMENT_RESTORED_AFTER_REENROLLMENT").Should().Be(restored);
    }

    [Fact]
    public async Task DashboardSummary_CorrectlyComputesOnlineVsOfflineDevices()
    {
        // Arrange
        using var db = CreateInMemoryDbContext();
        var deviceRepo = new DeviceRepository(db);
        var logRepo = new LogRepository(db);
        var settingsRepo = new SystemSettingsRepository(db);
        var dashboard = new DashboardService(deviceRepo, logRepo, settingsRepo, new SessionRepository(db));

        await settingsRepo.SetSettingValueAsync("heartbeat_timeout_seconds", "10");

        // Device 1: Approved and seen 2 seconds ago (ONLINE)
        var d1 = new Device
        {
            Id = Guid.NewGuid(),
            DeviceCode = "PC-ONLINE",
            DisplayName = "Online Station",
            RegistrationStatus = "APPROVED",
            Status = new DeviceStatus { LastSeenAt = DateTime.UtcNow.AddSeconds(-2) }
        };

        // Device 2: Approved but seen 60 seconds ago (OFFLINE)
        var d2 = new Device
        {
            Id = Guid.NewGuid(),
            DeviceCode = "PC-OFFLINE",
            DisplayName = "Offline Station",
            RegistrationStatus = "APPROVED",
            Status = new DeviceStatus { LastSeenAt = DateTime.UtcNow.AddSeconds(-60) }
        };

        // Device 3: Pending approval
        var d3 = new Device
        {
            Id = Guid.NewGuid(),
            DeviceCode = "PC-PENDING",
            DisplayName = "Pending Station",
            RegistrationStatus = "PENDING"
        };

        await db.Devices.AddRangeAsync(d1, d2, d3);
        await db.SaveChangesAsync();

        // Act
        var summary = await dashboard.GetDashboardSummaryAsync();

        // Assert
        summary.TotalDevices.Should().Be(3);
        summary.OnlineDevices.Should().Be(1);
        summary.OfflineDevices.Should().Be(1);
        summary.PendingApprovals.Should().Be(1);
        summary.ActiveSessions.Should().Be(0);

        summary.Devices.First(d => d.DeviceCode == "PC-ONLINE").IsOnline.Should().BeTrue();
        summary.Devices.First(d => d.DeviceCode == "PC-OFFLINE").IsOnline.Should().BeFalse();
    }

    [Fact]
    public async Task DashboardSummary_ScopesDevicesSessionsAndSecurityEventsBeforeLimiting()
    {
        using var db = CreateInMemoryDbContext();
        var branchA = Guid.NewGuid();
        var branchB = Guid.NewGuid();
        var a = new Device { Id = Guid.NewGuid(), BranchId = branchA, DeviceCode = "A", DisplayName = "A", RegistrationStatus = "APPROVED" };
        var b = new Device { Id = Guid.NewGuid(), BranchId = branchB, DeviceCode = "B", DisplayName = "B", RegistrationStatus = "APPROVED" };
        db.Devices.AddRange(a, b);
        db.GamingSessions.AddRange(
            new GamingSession { Id = Guid.NewGuid(), DeviceId = a.Id, BranchId = branchA, SessionStatus = "ACTIVE" },
            new GamingSession { Id = Guid.NewGuid(), DeviceId = b.Id, BranchId = branchB, SessionStatus = "ACTIVE" });
        db.SecurityEvents.Add(new SecurityEvent { DeviceId = a.Id, EventType = "A_EVENT", OccurredAt = DateTime.UtcNow.AddHours(-1) });
        for (var i = 0; i < 12; i++)
            db.SecurityEvents.Add(new SecurityEvent { DeviceId = b.Id, EventType = "B_EVENT", OccurredAt = DateTime.UtcNow.AddMinutes(-i) });
        await db.SaveChangesAsync();

        var dashboard = new DashboardService(new DeviceRepository(db), new LogRepository(db),
            new SystemSettingsRepository(db), new SessionRepository(db));
        var summary = await dashboard.GetDashboardSummaryAsync(branchId: branchA);

        summary.TotalDevices.Should().Be(1);
        summary.Devices.Should().ContainSingle(d => d.Id == a.Id);
        summary.ActiveSessions.Should().Be(1);
        summary.RecentSecurityEvents.Should().ContainSingle(e => e.EventType == "A_EVENT");
    }

    [Fact]
    public async Task RenewDeviceCredential_And_AuthorizeReenrollment_EnforceStrictLifecycle()
    {
        using var db = CreateInMemoryDbContext();
        var deviceRepo = new DeviceRepository(db);
        var logRepo = new LogRepository(db);
        var userRepo = new UserRepository(db);
        var cfg = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        var jwt = new GamingCafe.Api.Authentication.JwtTokenService(cfg);
        var auth = new AuthService(userRepo, deviceRepo, logRepo, jwt, db: db);
        var deviceSvc = new DeviceService(deviceRepo, logRepo, db: db);

        using var rsaOld = System.Security.Cryptography.RSA.Create(2048);
        var reqOld = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            "CN=GamingCafe-Device-PC-RENEW01", rsaOld,
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        using var certOld = reqOld.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(10));
        var oldThumb = certOld.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);

        var reg = await deviceSvc.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-RENEW01",
            DisplayName = "Renew PC",
            CertificateThumbprint = oldThumb,
            CertificateSubject = certOld.Subject
        });
        var adminId = Guid.NewGuid();
        (await deviceSvc.ApproveDeviceAsync(reg.BackendDeviceId, adminId)).Should().BeTrue();

        var challenge = await auth.CreateDeviceChallengeAsync(new DeviceAuthChallengeRequestDto
        {
            DeviceId = reg.BackendDeviceId,
            DeviceCode = "PC-RENEW01",
            CertificateThumbprint = oldThumb
        });
        challenge.Should().NotBeNull();

        using var rsaNew = System.Security.Cryptography.RSA.Create(2048);
        var reqNew = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            "CN=GamingCafe-Device-PC-RENEW01", rsaNew,
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        using var certNew = reqNew.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(2));
        var newThumb = certNew.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);
        var newSig = Convert.ToHexString(rsaNew.SignData(
            System.Text.Encoding.UTF8.GetBytes(challenge!.Challenge),
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pkcs1));

        var renewed = await auth.RenewDeviceCredentialAsync(new DeviceCredentialRenewalRequestDto
        {
            DeviceId = reg.BackendDeviceId,
            DeviceCode = "PC-RENEW01",
            CurrentThumbprint = oldThumb,
            NewCertificateThumbprint = newThumb,
            NewCertificateSerialNumber = certNew.SerialNumber,
            NewCertificateSubject = certNew.Subject,
            NewCertificateBase64 = Convert.ToBase64String(certNew.RawData),
            Challenge = challenge.Challenge,
            NewKeyChallengeSignature = newSig
        });

        renewed.Should().NotBeNull();
        renewed!.CredentialThumbprint.Should().Be(newThumb);
        renewed.AccessToken.Should().NotBeNullOrWhiteSpace();
        (await deviceRepo.GetCredentialByThumbprintAsync(oldThumb))!.CredentialStatus.Should().Be(CredentialStatuses.Revoked);
        (await deviceRepo.GetCredentialByThumbprintAsync(newThumb))!.CredentialStatus.Should().Be(CredentialStatuses.Active);

        // Revoke, then authorize controlled re-enrollment and verify new registration goes PENDING (never auto-approved)
        (await deviceSvc.RevokeDeviceAsync(reg.BackendDeviceId, adminId)).Should().BeTrue();
        var unlocked = await deviceSvc.AuthorizeReenrollmentAsync(reg.BackendDeviceId, adminId);
        unlocked.Should().NotBeNull();
        unlocked!.RegistrationStatus.Should().Be(RegistrationStatuses.Pending);
        unlocked.EnrollmentRevision.Should().Be(2);

        using var rsaReplace = System.Security.Cryptography.RSA.Create(2048);
        var reqReplace = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            "CN=GamingCafe-Device-PC-RENEW01", rsaReplace,
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        using var certReplace = reqReplace.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(2));
        var replaceThumb = certReplace.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);

        var reReg = await deviceSvc.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = "PC-RENEW01",
            DisplayName = "Renew PC Replaced",
            CertificateThumbprint = replaceThumb,
            CertificateSubject = certReplace.Subject
        });
        reReg.RegistrationStatus.Should().Be(RegistrationStatuses.Pending);
        (await deviceSvc.ApproveDeviceAsync(reg.BackendDeviceId, adminId, enrollmentRevision: 2)).Should().BeTrue();
        (await deviceRepo.GetCredentialByThumbprintAsync(replaceThumb))!.CredentialStatus.Should().Be(CredentialStatuses.Active);
    }
}
