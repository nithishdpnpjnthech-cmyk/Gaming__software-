using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using FluentAssertions;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.Security;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.Shared.DTOs;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace GamingCafe.Agent.Tests;

public class MaintenanceAccessTests
{
    // The former pure-function check (marker absent => open, present => enforced, invalid => enforced)
    // is replaced by EnforcementStateTests, which creates each of those conditions on disk and
    // evaluates them with the production evaluator.

    [Theory]
    [InlineData("PAUSED")]
    [InlineData("EXPIRED")]
    public async Task ActualOfflineLease_DoesNotResumePausedOrExpiredEntitlement(string sessionState)
    {
        var directory = Directory.CreateTempSubdirectory("gcms-maintenance-session-");
        var store = Path.Combine(directory.FullName, "maintenance");
        void Ensure() { Directory.CreateDirectory(store); Directory.CreateDirectory(Path.Combine(store, "outbox")); }
        Ensure();
        const string password = "synthetic-maintenance-password";
        var verifier = new byte[49]; verifier[0] = 1;
        RandomNumberGenerator.Fill(verifier.AsSpan(1, 16));
        Rfc2898DeriveBytes.Pbkdf2(password, verifier.AsSpan(1, 16), verifier.AsSpan(17), 600_000, HashAlgorithmName.SHA256);
        File.WriteAllBytes(Path.Combine(store, "credential.bin"), ProtectedData.Protect(verifier, null, DataProtectionScope.LocalMachine));
        CryptographicOperations.ZeroMemory(verifier);
        var config = new Mock<IAgentConfigurationStore>();
        var localId = Guid.NewGuid(); var deviceId = Guid.NewGuid();
        config.SetupGet(x => x.Config).Returns(new AgentConfig { BackendDeviceId = deviceId, MaintenanceTimeoutMinutes = 1 });
        var identity = new Mock<IDeviceIdentityManager>();
        identity.SetupGet(x => x.Identity).Returns(new DeviceIdentityData { LocalDeviceId = localId, DeviceCode = "TEST-MAINT", BackendDeviceId = deviceId });
        var access = new MaintenanceAccess(config.Object, identity.Object, NullLogger<MaintenanceAccess>.Instance, directory.FullName, Ensure);
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance,
            $"gcms-{Guid.NewGuid():N}", serviceSession: false, maintenance: access);
        var sessionId = Guid.NewGuid();
        try
        {
            var payload = new LockScreenTimeSyncPayload { SessionId = sessionId, RemainingSeconds = 120,
                AllocatedDurationMinutes = 10, SessionStatus = sessionState == "PAUSED" ? "PAUSED" : "ACTIVE" };
            await server.BroadcastMessageAsync(sessionState == "PAUSED" ? "PAUSE" : "UNLOCK", payload);
            if (sessionState == "EXPIRED")
                typeof(LockScreenIpcServer).GetField("_customerDeadline", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(server, Environment.TickCount64 - 1);
            var handler = typeof(LockScreenIpcServer).GetMethod("HandleIncomingMessageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            async Task Handle(LockScreenIpcMessage message) => await (Task)handler.Invoke(server, [message, true])!;
            await Handle(new LockScreenIpcMessage { MessageType = "MAINTENANCE_AUTH", PayloadJson = JsonSerializer.Serialize(password) });
            access.ExpiresAtUtc.Should().NotBeNull();
            await Handle(new LockScreenIpcMessage { MessageType = "MAINTENANCE_AUTH", PayloadJson = JsonSerializer.Serialize(password) });
            access.PendingEvents().Count(x => x.EventType == "AUTH_SUCCESS").Should().Be(1);
            (await server.TryBroadcastMessageAsync("RESUME", new LockScreenTimeSyncPayload {
                SessionId = sessionId, SessionStatus = "ACTIVE", RemainingSeconds = 120 })).Should().BeFalse();
            await Handle(new LockScreenIpcMessage { MessageType = "MAINTENANCE_RELOCK" });
            access.ExpiresAtUtc.Should().BeNull();
            (await server.HasTrustedSessionAsync(sessionId)).Should().Be(sessionState == "PAUSED");
            var retained = (LockScreenTimeSyncPayload?)typeof(LockScreenIpcServer)
                .GetField("_lastEntitlement", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(server);
            retained!.SessionId.Should().Be(sessionId);
            retained.RemainingSeconds.Should().Be(120);
            retained.SessionStatus.Should().Be(sessionState == "PAUSED" ? "PAUSED" : "ACTIVE");
            access.PendingEvents().Should().ContainSingle(x => x.EventType == "MANUAL_RELOCK");
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void OfflineLease_AuthenticatesOnce_RecoversInterruptedLease_AndPersistsAudit()
    {
        var directory = Directory.CreateTempSubdirectory("gcms-maintenance-");
        var store = Path.Combine(directory.FullName, "maintenance");
        void Ensure() { Directory.CreateDirectory(store); Directory.CreateDirectory(Path.Combine(store, "outbox")); }
        Ensure();
        const string password = "synthetic-maintenance-password";
        var verifier = new byte[49];
        verifier[0] = 1;
        RandomNumberGenerator.Fill(verifier.AsSpan(1, 16));
        Rfc2898DeriveBytes.Pbkdf2(password, verifier.AsSpan(1, 16), verifier.AsSpan(17), 600_000, HashAlgorithmName.SHA256);
        File.WriteAllBytes(Path.Combine(store, "credential.bin"), ProtectedData.Protect(verifier, null, DataProtectionScope.LocalMachine));
        CryptographicOperations.ZeroMemory(verifier);
        var config = new Mock<IAgentConfigurationStore>();
        var backendId = Guid.NewGuid(); var localId = Guid.NewGuid();
        config.SetupGet(x => x.Config).Returns(new AgentConfig { BackendDeviceId = backendId, MaintenanceTimeoutMinutes = 1 });
        var identity = new Mock<IDeviceIdentityManager>();
        identity.SetupGet(x => x.Identity).Returns(new DeviceIdentityData { LocalDeviceId = localId, DeviceCode = "TEST-MAINT",
            BackendDeviceId = backendId, BackendServerUrl = config.Object.Config.ServerBaseUrl });
        MaintenanceAccess NewAccess() => new(config.Object, identity.Object, NullLogger<MaintenanceAccess>.Instance, directory.FullName, Ensure);
        try
        {
            var first = NewAccess();
            first.AdminLinkConnected.Should().BeFalse();
            first.Authenticate("incorrect-maintenance-password").Should().BeNull();
            first.PendingEvents().Should().ContainSingle(x => x.EventType == "AUTH_FAILURE" && !x.AdminLinkConnected);
            // The throttle file is deliberately cleared only in this isolated fixture.
            File.Delete(Path.Combine(store, "throttle.json"));
            config.Object.Config.BackendDeviceId = Guid.NewGuid();
            first.Authenticate(password).Should().BeNull("the protected enrolled identity must match configuration");
            first.PendingEvents().Count(x => x.EventType == "AUTH_FAILURE").Should().Be(2);
            File.Delete(Path.Combine(store, "throttle.json"));
            config.Object.Config.BackendDeviceId = backendId;
            config.Object.Config.ServerHost = "different.example";
            first.Authenticate(password).Should().BeNull("the protected server authority must match configuration");
            first.PendingEvents().Count(x => x.EventType == "AUTH_FAILURE").Should().Be(3);
            File.Delete(Path.Combine(store, "throttle.json"));
            config.Object.Config.ServerHost = "127.0.0.1";
            var lease = first.Authenticate(password);
            lease.Should().NotBeNull();
            lease!.ExpiresAtUtc.Should().BeAfter(DateTimeOffset.UtcNow).And.BeBefore(DateTimeOffset.UtcNow.AddMinutes(2));
            first.Authenticate(password).Should().BeNull("an active lease cannot be replayed");
            first.PendingEvents().Should().Contain(x => x.EventType == "AUTH_SUCCESS" && x.LocalDeviceId == localId && x.DeviceId == backendId);

            var restarted = NewAccess();
            using var restartedServer = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance,
                $"gcms-{Guid.NewGuid():N}", serviceSession: false, maintenance: restarted);
            restartedServer.Start(); // the actual IPC startup path recovers interrupted maintenance
            restarted.ExpiresAtUtc.Should().BeNull("restart must not restore an offline maintenance lease");
            var events = restarted.PendingEvents().ToArray();
            events.Should().ContainSingle(x => x.EventType == "INTERRUPTED");
            restarted.Recover();
            restarted.PendingEvents().Count(x => x.EventType == "INTERRUPTED").Should().Be(1);
            foreach (var entry in events) restarted.Acknowledge(entry.EventId);
            restarted.PendingEvents().Should().BeEmpty();
            restartedServer.Stop();

            var renewed = restarted.Authenticate(password);
            renewed.Should().NotBeNull();
            typeof(MaintenanceAccess).GetField("_started", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(restarted, Stopwatch.GetTimestamp() - Stopwatch.Frequency * 61);
            restarted.HasExpired.Should().BeTrue();
            restarted.End("TIMEOUT_RELOCK");
            restarted.ExpiresAtUtc.Should().BeNull();
            NewAccess().PendingEvents().Should().ContainSingle(x => x.EventType == "TIMEOUT_RELOCK");
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void CorruptInterruptedLease_FailsClosedAndPreservesEvidence()
    {
        var directory = Directory.CreateTempSubdirectory("gcms-maintenance-corrupt-");
        var store = Path.Combine(directory.FullName, "maintenance");
        void Ensure() { Directory.CreateDirectory(store); Directory.CreateDirectory(Path.Combine(store, "outbox")); }
        Ensure();
        var leasePath = Path.Combine(store, "lease.json");
        File.WriteAllText(leasePath, "{invalid");
        try
        {
            var access = new MaintenanceAccess(Mock.Of<IAgentConfigurationStore>(), Mock.Of<IDeviceIdentityManager>(),
                NullLogger<MaintenanceAccess>.Instance, directory.FullName, Ensure);
            access.Recover();
            access.Authenticate("synthetic-maintenance-password").Should().BeNull();
            access.ExpiresAtUtc.Should().BeNull();
            File.ReadAllText(leasePath).Should().Be("{invalid");
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void ProductionAclPolicy_AcceptsTrustedOwnersAndRejectsUnexpectedAccess()
    {
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var acl = new DirectorySecurity();
        acl.SetOwner(admins);
        acl.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { system, admins })
            acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
        var validate = typeof(MaintenanceAccess).GetMethod("ValidateDirectorySecurity", BindingFlags.Static | BindingFlags.NonPublic)!;
        Action check = () => validate.Invoke(null, [acl]);
        check.Should().NotThrow();
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.Read, AccessControlType.Allow));
        check.Should().Throw<TargetInvocationException>().WithInnerException<IOException>();
    }

    [Fact]
    public void ProductionStorageValidator_RejectsUntrustedDirectory()
    {
        var directory = Directory.CreateTempSubdirectory("gcms-maintenance-acl-");
        try
        {
            var security = directory.GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                FileSystemRights.Read, AccessControlType.Allow));
            directory.SetAccessControl(security);
            var validate = typeof(MaintenanceAccess).GetMethod("ValidateDirectory", BindingFlags.Static | BindingFlags.NonPublic)!;
            Action act = () => validate.Invoke(null, [directory]);
            act.Should().Throw<TargetInvocationException>().WithInnerException<IOException>();
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void SetupStoragePreflight_RejectsUntrustedAclWithoutRemovingExistingProtectionMarkers()
    {
        var directory = Directory.CreateTempSubdirectory("gcms-setup-preflight-");
        try
        {
            var store = Directory.CreateDirectory(Path.Combine(directory.FullName, "maintenance"));
            var enforcement = Path.Combine(store.FullName, "enforcement.json");
            var recovery = Path.Combine(store.FullName, "recovery-test.json");
            File.WriteAllText(enforcement, "enforcement sentinel");
            File.WriteAllText(recovery, "recovery sentinel");

            var security = directory.GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                FileSystemRights.Read, AccessControlType.Allow));
            directory.SetAccessControl(security);

            Action check = () => MaintenanceAccess.ValidateSetupStorageAt(directory.FullName);
            check.Should().Throw<IOException>();
            File.ReadAllText(enforcement).Should().Be("enforcement sentinel");
            File.ReadAllText(recovery).Should().Be("recovery sentinel");
            Directory.Exists(Path.Combine(store.FullName, "outbox")).Should().BeFalse();
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void StorageFailure_DeniesMaintenanceWithoutCreatingLease()
    {
        var config = new Mock<IAgentConfigurationStore>();
        var identity = new Mock<IDeviceIdentityManager>();
        var access = new MaintenanceAccess(config.Object, identity.Object, NullLogger<MaintenanceAccess>.Instance,
            Path.GetTempPath(), () => throw new IOException("unavailable test storage"));
        access.Authenticate("synthetic-maintenance-password").Should().BeNull();
        access.ExpiresAtUtc.Should().BeNull();
    }

    [Fact]
    public void CorruptCredential_NonAdminAcl_And_AuthThrottling_FailClosed()
    {
        var directory = Directory.CreateTempSubdirectory("gcms-maint-sec-");
        var store = Path.Combine(directory.FullName, "maintenance");
        void Ensure() { Directory.CreateDirectory(store); Directory.CreateDirectory(Path.Combine(store, "outbox")); }
        Ensure();
        try
        {
            // 1. Corrupt DPAPI credential fails closed and records AUTH_FAILURE
            File.WriteAllBytes(Path.Combine(store, "credential.bin"), [0xDE, 0xAD, 0xBE, 0xEF]);
            var config = new Mock<IAgentConfigurationStore>();
            config.SetupGet(x => x.Config).Returns(new AgentConfig { BackendDeviceId = Guid.NewGuid(), MaintenanceTimeoutMinutes = 1 });
            var identity = new Mock<IDeviceIdentityManager>();
            identity.SetupGet(x => x.Identity).Returns(new DeviceIdentityData { LocalDeviceId = Guid.NewGuid(), DeviceCode = "TEST-SEC" });
            var access = new MaintenanceAccess(config.Object, identity.Object, NullLogger<MaintenanceAccess>.Instance, directory.FullName, Ensure);
            access.Authenticate("any-password").Should().BeNull();
            access.PendingEvents().Should().ContainSingle(e => e.EventType == "AUTH_FAILURE");

            // 2. Active throttle rejects even valid credential until RetryAt passes
            const string password = "synthetic-maintenance-password";
            var verifier = new byte[49]; verifier[0] = 1;
            RandomNumberGenerator.Fill(verifier.AsSpan(1, 16));
            Rfc2898DeriveBytes.Pbkdf2(password, verifier.AsSpan(1, 16), verifier.AsSpan(17), 600_000, HashAlgorithmName.SHA256);
            File.WriteAllBytes(Path.Combine(store, "credential.bin"), ProtectedData.Protect(verifier, null, DataProtectionScope.LocalMachine));
            CryptographicOperations.ZeroMemory(verifier);
            File.WriteAllText(Path.Combine(store, "throttle.json"),
                JsonSerializer.Serialize(new { Failures = 3, RetryAt = DateTimeOffset.UtcNow.AddMinutes(5) }));
            access.Authenticate(password).Should().BeNull();
            access.PendingEvents().Should().Contain(e => e.EventType == "AUTH_THROTTLED");

            // 3. Non-admin owner or Users read rule is rejected by ValidateDirectorySecurity
            var badAcl = new DirectorySecurity();
            badAcl.SetOwner(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null));
            badAcl.SetAccessRuleProtection(true, false);
            badAcl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                FileSystemRights.Read, AccessControlType.Allow));
            var validate = typeof(MaintenanceAccess).GetMethod("ValidateDirectorySecurity", BindingFlags.Static | BindingFlags.NonPublic)!;
            Action check = () => validate.Invoke(null, [badAcl]);
            check.Should().Throw<TargetInvocationException>().WithInnerException<IOException>();
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void SetupProvisioningStagedLaunchAndEnforcement_RequireVerifiedRecoveryFirst()
    {
        var directory = Directory.CreateTempSubdirectory("gcms-maint-setup-");
        var store = Path.Combine(directory.FullName, "maintenance");
        void Ensure() { Directory.CreateDirectory(store); Directory.CreateDirectory(Path.Combine(store, "outbox")); }
        Ensure();
        try
        {
            MaintenanceAccess.ProvisionPasswordAt(directory.FullName, "short").Should().BeFalse();
            MaintenanceAccess.ProvisionPasswordAt(directory.FullName, "Setup-Valid-Maintenance-Pass-123").Should().BeTrue();
            MaintenanceAccess.ShouldKeepSetupCompanionRunningAt(directory.FullName).Should().BeTrue(
                "a provisioned recovery credential must keep the setup companion launchable after a reboot");

            // Staged launch flag can be consumed once cleanly
            MaintenanceAccess.RequestStagedLaunchAt(directory.FullName, TimeSpan.FromMinutes(5));
            MaintenanceAccess.ConsumeStagedLaunchRequestAt(directory.FullName).Should().BeTrue();
            MaintenanceAccess.ConsumeStagedLaunchRequestAt(directory.FullName).Should().BeFalse();

            // Must refuse to enable enforcement until MANUAL_RELOCK writes matching recovery-test.json
            var ledger = new InMemoryLedger();
            MaintenanceAccess.EnableEnforcementFromSetupAt(directory.FullName, ledger).Should().BeFalse();
            ledger.Records.Should().Be(0, "a refused enable must not record protection");
            File.Exists(Path.Combine(store, "enforcement.json")).Should().BeFalse();

            var cfg = new Mock<IAgentConfigurationStore>();
            cfg.SetupGet(x => x.Config).Returns(new AgentConfig { BackendDeviceId = Guid.NewGuid(), MaintenanceTimeoutMinutes = 5 });
            var id = new Mock<IDeviceIdentityManager>();
            id.SetupGet(x => x.Identity).Returns(new DeviceIdentityData { LocalDeviceId = Guid.NewGuid(), DeviceCode = "PC-SETUP" });
            var access = new MaintenanceAccess(cfg.Object, id.Object, NullLogger<MaintenanceAccess>.Instance, directory.FullName, Ensure);
            access.Authenticate("Setup-Valid-Maintenance-Pass-123").Should().NotBeNull();
            access.End("MANUAL_RELOCK");

            MaintenanceAccess.EnableEnforcementFromSetupAt(directory.FullName, ledger).Should().BeTrue();
            ledger.Records.Should().Be(1);
            File.Exists(Path.Combine(store, "enforcement.json")).Should().BeTrue();
            MaintenanceAccess.ShouldKeepSetupCompanionRunningAt(directory.FullName).Should().BeFalse(
                "verified persistent enforcement replaces setup-only companion persistence");
        }
        finally { directory.Delete(true); }
    }
}
