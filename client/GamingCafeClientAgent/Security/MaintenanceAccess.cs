using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.ClientAgent.Security;

public sealed class MaintenanceAccess(
    IAgentConfigurationStore configuration, IDeviceIdentityManager identity, ILogger<MaintenanceAccess> logger)
{
    private const int Iterations = 600_000;
    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier AdminSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly string DataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe");
    private static readonly string Store = Path.Combine(DataDirectory, "maintenance");
    private static readonly string Credential = Path.Combine(Store, "credential.bin");
    private static readonly string Enforcement = Path.Combine(Store, "enforcement.json");
    private static readonly string RecoveryTest = Path.Combine(Store, "recovery-test.json");
    private static readonly string StagedLaunch = Path.Combine(Store, "staged-launch.json");
    // This marker is intentionally distinct from the one-shot staged-launch
    // request.  It means that setup has a protected local recovery credential
    // and the interactive companion must be relaunched after a service or OS
    // restart until setup either enables enforcement or deliberately stages it
    // off again.
    private static readonly string SetupCompanion = Path.Combine(Store, "setup-companion.json");
    private static readonly string Throttle = Path.Combine(Store, "throttle.json");
    private static readonly string LeasePath = Path.Combine(Store, "lease.json");
    private static readonly string Outbox = Path.Combine(Store, "outbox");

    private string _store = Store;
    private string _credential = Credential;
    private string _enforcement = Enforcement;
    private string _recoveryTest = RecoveryTest;
    private string _throttle = Throttle;
    private string _leasePath = LeasePath;
    private string _outbox = Outbox;
    private Action _ensureStorage = EnsureStorage;

    // Tests supply an isolated directory and validator; the public constructor
    // always uses the production ACL-validated ProgramData store.
    internal MaintenanceAccess(IAgentConfigurationStore configuration, IDeviceIdentityManager identity,
        ILogger<MaintenanceAccess> logger, string dataDirectory, Action ensureStorage)
        : this(configuration, identity, logger)
    {
        _store = Path.Combine(dataDirectory, "maintenance");
        _credential = Path.Combine(_store, "credential.bin");
        _enforcement = Path.Combine(_store, "enforcement.json");
        _recoveryTest = Path.Combine(_store, "recovery-test.json");
        _throttle = Path.Combine(_store, "throttle.json");
        _leasePath = Path.Combine(_store, "lease.json");
        _outbox = Path.Combine(_store, "outbox");
        _ensureStorage = ensureStorage;
    }

    private sealed record RateLimit(int Failures, DateTimeOffset RetryAt);
    private sealed record Lease(Guid EndEventId, DateTimeOffset StartedAt, MaintenanceState State,
        string? CredentialFingerprint = null);
    private Lease? _lease;
    private long _started;
    private TimeSpan _duration;
    private DateTimeOffset _lastThrottledRetryAt;
    private volatile bool _adminLinkConnected;

    public bool AdminLinkConnected { get => _adminLinkConnected; set => _adminLinkConnected = value; }
    public DateTimeOffset? ExpiresAtUtc => Volatile.Read(ref _lease)?.State.ExpiresAtUtc;
    public bool HasExpired => _lease != null && Stopwatch.GetElapsedTime(_started) >= _duration;

    public void Recover()
    {
        try
        {
            if (!Directory.Exists(_store)) return;
            _ensureStorage();
            if (Read<Lease>(_leasePath) is { } interrupted)
                RecordEnd(interrupted, "INTERRUPTED");
        }
        catch
        {
            logger.LogError("Could not recover the local maintenance audit journal.");
        }
    }

    // All authorization and lease changes run under the IPC server's transition gate.
    public MaintenanceState? Authenticate(string? password)
    {
        try
        {
            _ensureStorage();
            if (File.Exists(_leasePath)) return null;

            var now = DateTimeOffset.UtcNow;
            var rate = Read<RateLimit>(_throttle) ?? new RateLimit(0, DateTimeOffset.MinValue);
            if (now < rate.RetryAt)
            {
                if (_lastThrottledRetryAt != rate.RetryAt)
                {
                    Record("AUTH_THROTTLED", now);
                    _lastThrottledRetryAt = rate.RetryAt;
                }
                return null;
            }

            var failures = Math.Clamp(rate.Failures, 0, 4) + 1;
            var delay = failures == 5 ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(1 << failures);
            Write(_throttle, new RateLimit(failures == 5 ? 0 : failures, now + delay));

            // A changed configuration must not reassign a protected enrolled
            // identity to a different backend device for local recovery.
            var protectedIdentity = identity.Identity;
            var protectedDevice = protectedIdentity.BackendDeviceId;
            var configuredDevice = configuration.Config.BackendDeviceId;
            var deviceConflict = protectedDevice is Guid enrolled && enrolled != Guid.Empty &&
                configuredDevice is Guid configured && configured != Guid.Empty && enrolled != configured;
            var serverConflict = !string.IsNullOrEmpty(protectedIdentity.BackendServerUrl) &&
                !string.Equals(protectedIdentity.BackendServerUrl, configuration.Config.ServerBaseUrl, StringComparison.OrdinalIgnoreCase);
            if (deviceConflict || serverConflict)
            {
                Record("AUTH_FAILURE", now);
                return null;
            }

            var encrypted = ReadCredentialAt(_credential);
            if (encrypted == null || !Verify(password, encrypted))
            {
                Record("AUTH_FAILURE", now);
                return null;
            }

            now = DateTimeOffset.UtcNow;
            _duration = TimeSpan.FromMinutes(Math.Clamp(configuration.Config.MaintenanceTimeoutMinutes, 1, 240));
            var lease = new Lease(Guid.NewGuid(), now, new MaintenanceState(now + _duration),
                Convert.ToHexString(SHA256.HashData(encrypted)));
            File.Delete(_throttle);
            Record("AUTH_SUCCESS", now, startedAt: now);
            Write(_leasePath, lease);
            _started = Stopwatch.GetTimestamp();
            Volatile.Write(ref _lease, lease);
            return lease.State;
        }
        catch
        {
            logger.LogWarning("Emergency maintenance authentication could not be completed.");
            return null;
        }
    }

    public void End(string reason)
    {
        var lease = _lease;
        Volatile.Write(ref _lease, null);
        if (lease == null) return;

        try
        {
            RecordEnd(lease, reason);
            if (reason == "MANUAL_RELOCK" && !File.Exists(_enforcement) && lease.CredentialFingerprint is { } fingerprint)
                Write(_recoveryTest, fingerprint);
        }
        catch
        {
            logger.LogError("Could not record the maintenance end. The workstation was re-locked.");
        }
    }

    private void RecordEnd(Lease lease, string reason)
    {
        var now = DateTimeOffset.UtcNow;
        var elapsed = reason == "INTERRUPTED"
            ? (now < lease.State.ExpiresAtUtc ? now : lease.State.ExpiresAtUtc) - lease.StartedAt
            : Stopwatch.GetElapsedTime(_started);
        Record(reason, now, lease.EndEventId, lease.StartedAt,
            Math.Max(0, (long)elapsed.TotalSeconds));
        File.Delete(_leasePath);
    }

    private void Record(string type, DateTimeOffset timestamp, Guid? eventId = null,
        DateTimeOffset? startedAt = null, long? duration = null)
    {
        var entry = new MaintenanceAuditEvent(eventId ?? Guid.NewGuid(), identity.Identity.LocalDeviceId,
            identity.Identity.DeviceCode, configuration.Config.BackendDeviceId, timestamp,
            type, AdminLinkConnected, startedAt, duration);
        var path = AuditPath(entry.EventId);
        if (!File.Exists(path))
            Write(path, entry);
    }

    public IEnumerable<MaintenanceAuditEvent> PendingEvents()
    {
        if (!Directory.Exists(_outbox)) yield break;
        _ensureStorage();
        foreach (var path in Directory.EnumerateFiles(_outbox, "*.json"))
        {
            if (Read<MaintenanceAuditEvent>(path) is { } entry)
                yield return entry;
        }
    }

    public void Acknowledge(Guid id) => File.Delete(AuditPath(id));

    private string AuditPath(Guid id) => Path.Combine(_outbox, $"{id:N}.json");

    private static byte[]? ReadCredential() => ReadCredentialAt(Credential);

    private static byte[]? ReadCredentialAt(string path)
    {
        if (!File.Exists(path)) return null;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (file.Length is < 1 or > 4096) return null;
        var encrypted = new byte[(int)file.Length];
        file.ReadExactly(encrypted);
        return encrypted;
    }

    private static bool Verify(string? password, byte[] encrypted)
    {
        if (password is not { Length: >= 16 and <= 128 }) return false;
        byte[]? data = null;
        byte[]? actual = null;
        try
        {
            data = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.LocalMachine);
            if (data.Length != 49 || data[0] != 1) return false;
            actual = Rfc2898DeriveBytes.Pbkdf2(password, data.AsSpan(1, 16), Iterations, HashAlgorithmName.SHA256, 32);
            return CryptographicOperations.FixedTimeEquals(data.AsSpan(17), actual);
        }
        catch (CryptographicException)
        {
            return false;
        }
        finally
        {
            if (data != null) CryptographicOperations.ZeroMemory(data);
            if (actual != null) CryptographicOperations.ZeroMemory(actual);
        }
    }

    internal static bool IsEnforcementEnabled()
    {
        bool markerPresent = File.Exists(Enforcement);
        if (!markerPresent) return false;
        try
        {
            EnsureStorage();
            bool validMarker = Read<string>(Enforcement) == "enabled" && HasReadableCredential(ReadCredential());
            return ShouldEnforceLockScreen(markerPresent, validMarker);
        }
        catch
        {
            // An existing persistent-enforcement marker is security state. A
            // corrupt marker, credential, or ACL must never silently disable
            // the watchdog. An elevated administrator can deliberately stage
            // recovery with --stage-lockscreen after investigating the fault.
            return ShouldEnforceLockScreen(markerPresent, markerValid: false);
        }
    }

    internal static bool ShouldEnforceLockScreen(bool markerPresent, bool markerValid) =>
        markerPresent; // Invalid marked state is fail-closed, not disabled.

    private static bool HasReadableCredential(byte[]? encrypted)
    {
        if (encrypted == null) return false;
        byte[] data;
        try { data = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.LocalMachine); }
        catch (CryptographicException) { return false; }
        try { return data.Length == 49 && data[0] == 1; }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    internal static bool MatchesRecoveryTest(byte[]? encrypted, string? testedFingerprint) =>
        encrypted != null && testedFingerprint != null && HasReadableCredential(encrypted) &&
        testedFingerprint == Convert.ToHexString(SHA256.HashData(encrypted));

    internal static int CheckStorageForSetup()
    {
        try
        {
            using var current = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(current).IsInRole(WindowsBuiltInRole.Administrator))
            {
                Console.Error.WriteLine("Maintenance storage verification requires an elevated administrator.");
                return 1;
            }
            EnsureStorage();
            return 0;
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"Maintenance storage verification failed: {ex.Message}");
            return 1;
        }
        catch (UnauthorizedAccessException)
        {
            Console.Error.WriteLine("Maintenance storage verification failed: access to the protected directory was denied.");
            return 1;
        }
        catch (System.Security.SecurityException)
        {
            Console.Error.WriteLine("Maintenance storage verification failed: Windows denied a required security operation.");
            return 1;
        }
    }

    internal static bool HasCredential()
    {
        try
        {
            EnsureStorage();
            return HasReadableCredential(ReadCredential());
        }
        catch { return false; }
    }

    internal static bool IsRecoveryVerified()
    {
        try
        {
            EnsureStorage();
            return MatchesRecoveryTest(ReadCredential(), Read<string>(RecoveryTest));
        }
        catch { return false; }
    }

    internal static bool ShouldKeepSetupCompanionRunning()
    {
        try
        {
            if (!File.Exists(SetupCompanion)) return false;
            EnsureStorage();
            return HasReadableCredential(ReadCredential());
        }
        catch
        {
            // A setup marker is not equivalent to persistent enforcement.
            // Do not create an unattended companion launch from corrupt or
            // unreadable recovery state; an administrator can stage recovery
            // explicitly after correcting the protected storage.
            return false;
        }
    }

    internal static bool ShouldKeepSetupCompanionRunningAt(string dataDirectory)
    {
        var store = Path.Combine(dataDirectory, "maintenance");
        return File.Exists(Path.Combine(store, "setup-companion.json")) &&
            HasReadableCredential(ReadCredentialAt(Path.Combine(store, "credential.bin")));
    }

    internal static int RequestStagedLaunch(TimeSpan? lifetime = null)
    {
        try
        {
            using var current = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(current).IsInRole(WindowsBuiltInRole.Administrator))
            {
                Console.Error.WriteLine("Staged LockScreen launch requires an elevated administrator.");
                return 1;
            }
            EnsureStorage();
            RequestStagedLaunchAt(DataDirectory, lifetime);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Could not schedule staged LockScreen launch: {ex.Message}");
            return 1;
        }
    }

    internal static void RequestStagedLaunchAt(string dataDirectory, TimeSpan? lifetime = null) =>
        Write(Path.Combine(dataDirectory, "maintenance", "staged-launch.json"), DateTimeOffset.UtcNow + (lifetime ?? TimeSpan.FromMinutes(10)));

    internal static bool ConsumeStagedLaunchRequest()
    {
        try
        {
            if (!File.Exists(StagedLaunch)) return false;
            EnsureStorage();
            return ConsumeStagedLaunchRequestAt(DataDirectory);
        }
        catch
        {
            try { File.Delete(StagedLaunch); } catch { }
            return false;
        }
    }

    internal static bool ConsumeStagedLaunchRequestAt(string dataDirectory)
    {
        var path = Path.Combine(dataDirectory, "maintenance", "staged-launch.json");
        if (!File.Exists(path)) return false;
        try
        {
            var expiresAt = JsonSerializer.Deserialize<DateTimeOffset>(File.ReadAllBytes(path));
            File.Delete(path);
            return expiresAt > DateTimeOffset.UtcNow;
        }
        catch
        {
            try { File.Delete(path); } catch { }
            return false;
        }
    }

    internal static int ProvisionFromStandardInput()
    {
        try
        {
            using var current = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(current).IsInRole(WindowsBuiltInRole.Administrator))
            {
                Console.Error.WriteLine("Provisioning requires an elevated administrator.");
                return 1;
            }
            EnsureStorage();
            var raw = Console.In.ReadLine();
            return ProvisionPasswordAt(DataDirectory, raw) ? 0 : 1;
        }
        catch
        {
            Console.Error.WriteLine("Unable to save the maintenance credential. Check the installed data directory and permissions.");
            return 1;
        }
    }

    internal static bool ProvisionPasswordAt(string dataDirectory, string? raw)
    {
        if (raw is not { Length: >= 16 and <= 128 })
        {
            Console.Error.WriteLine("Maintenance password must contain 16-128 characters.");
            return false;
        }
        var data = new byte[49];
        try
        {
            data[0] = 1;
            RandomNumberGenerator.Fill(data.AsSpan(1, 16));
            Rfc2898DeriveBytes.Pbkdf2(raw, data.AsSpan(1, 16), data.AsSpan(17),
                Iterations, HashAlgorithmName.SHA256);
            var store = Path.Combine(dataDirectory, "maintenance");
            WriteBytes(Path.Combine(store, "credential.bin"),
                ProtectedData.Protect(data, null, DataProtectionScope.LocalMachine));
            // Keep the recovery-verification companion available across a
            // reboot.  This does not enable kiosk enforcement and the marker
            // is removed on either deliberate staging-off or promotion to
            // verified enforcement.
            Write(Path.Combine(store, "setup-companion.json"), "pending-recovery-verification");
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    internal static int EnableEnforcementFromSetup()
    {
        try
        {
            using var current = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(current).IsInRole(WindowsBuiltInRole.Administrator))
                return 1;
            EnsureStorage();
            return EnableEnforcementFromSetupAt(DataDirectory) ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Could not enable Lock Screen enforcement: {ex.Message}");
            return 1;
        }
    }

    internal static bool EnableEnforcementFromSetupAt(string dataDirectory)
    {
        var store = Path.Combine(dataDirectory, "maintenance");
        var credPath = Path.Combine(store, "credential.bin");
        var recoveryPath = Path.Combine(store, "recovery-test.json");
        var enforcementPath = Path.Combine(store, "enforcement.json");
        var stagedPath = Path.Combine(store, "staged-launch.json");
        var setupCompanionPath = Path.Combine(store, "setup-companion.json");
        if (!MatchesRecoveryTest(ReadCredentialAt(credPath), Read<string>(recoveryPath)))
        {
            Console.Error.WriteLine("Verify recovery unlock and re-lock using the LockScreen first.");
            return false;
        }
        Write(enforcementPath, "enabled");
        if (File.Exists(stagedPath)) File.Delete(stagedPath);
        if (File.Exists(setupCompanionPath)) File.Delete(setupCompanionPath);
        return true;
    }

    internal static int ConfigureEnforcement(bool enable)
    {
        try
        {
            using var current = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(current).IsInRole(WindowsBuiltInRole.Administrator) ||
                (enable && Console.IsInputRedirected))
                return 1;

            EnsureStorage();
            if (!enable)
            {
                File.Delete(Enforcement);
                File.Delete(RecoveryTest);
                File.Delete(SetupCompanion);
                return 0;
            }

            if (!MatchesRecoveryTest(ReadCredential(), Read<string>(RecoveryTest)))
            {
                Console.Error.WriteLine("Provision a maintenance credential, then verify unlock and manual re-lock with the staged companion.");
                return 1;
            }

            Console.WriteLine("After testing Windows administrator recovery, type ENABLE to activate persistent Lock Screen enforcement.");
            if (Console.ReadLine() != "ENABLE") return 1;
            if (!MatchesRecoveryTest(ReadCredential(), Read<string>(RecoveryTest))) return 1;
            Write(Enforcement, "enabled");
            return 0;
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"Could not change Lock Screen enforcement: {ex.Message}");
            return 1;
        }
        catch (UnauthorizedAccessException)
        {
            Console.Error.WriteLine("Could not change Lock Screen enforcement: access to protected maintenance storage was denied.");
            return 1;
        }
        catch
        {
            Console.Error.WriteLine("Could not change Lock Screen enforcement. Check the protected GamingCafe data directory.");
            return 1;
        }
    }

    internal static int Provision()
    {
        try
        {
            using var current = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(current).IsInRole(WindowsBuiltInRole.Administrator) || Console.IsInputRedirected)
            {
                Console.Error.WriteLine("Use an elevated interactive console.");
                return 1;
            }

            EnsureStorage();
            var first = new char[128];
            var second = new char[128];
            var data = new byte[49];
            try
            {
                int size = ReadPassword("New maintenance password (16–128 characters)", first);
                int confirmation = ReadPassword("Confirm maintenance password", second);
                if (size < 16 || size != confirmation || !first.AsSpan(0, size).SequenceEqual(second.AsSpan(0, confirmation)))
                {
                    Console.Error.WriteLine("The passwords must match and contain 16–128 characters.");
                    return 1;
                }

                data[0] = 1;
                RandomNumberGenerator.Fill(data.AsSpan(1, 16));
                Rfc2898DeriveBytes.Pbkdf2(first.AsSpan(0, size), data.AsSpan(1, 16), data.AsSpan(17),
                    Iterations, HashAlgorithmName.SHA256);
                WriteBytes(Credential, ProtectedData.Protect(data, null, DataProtectionScope.LocalMachine));
                // Match the setup-stdin provisioning path.  Until recovery
                // verification promotes this state to enforcement, the Agent
                // must still relaunch the interactive companion after a
                // service or Windows restart.
                Write(SetupCompanion, "pending-recovery-verification");
                Console.WriteLine("Maintenance credential saved.");
                return 0;
            }
            finally
            {
                Array.Clear(first);
                Array.Clear(second);
                CryptographicOperations.ZeroMemory(data);
            }
        }
        catch
        {
            Console.Error.WriteLine("Unable to save the maintenance credential. Check the installed data directory and permissions.");
            return 1;
        }
    }

    private static int ReadPassword(string prompt, char[] buffer)
    {
        Console.WriteLine(prompt);
        int length = 0;
        int overflow = 0;
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) return overflow == 0 ? length : -1;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (overflow > 0) overflow--;
                else if (length > 0) buffer[--length] = '\0';
            }
            else if (!char.IsControl(key.KeyChar))
            {
                if (length == buffer.Length) overflow++;
                else buffer[length++] = key.KeyChar;
            }
        }
    }

    private static void EnsureStorage() => ValidateSetupStorageAt(DataDirectory);

    // The same validation path is used by setup and by the service. An isolated
    // path allows the security boundary to be exercised without touching ProgramData.
    internal static void ValidateSetupStorageAt(string dataDirectory)
    {
        ValidateDirectory(new DirectoryInfo(dataDirectory));
        var store = Path.Combine(dataDirectory, "maintenance");
        EnsurePrivateDirectory(store);
        EnsurePrivateDirectory(Path.Combine(store, "outbox"));
    }

    private static void EnsurePrivateDirectory(string path)
    {
        var directory = new DirectoryInfo(path);
        if (!directory.Exists)
        {
            var security = new DirectorySecurity();
            security.SetOwner(AdminSid);
            security.SetAccessRuleProtection(true, false);
            foreach (var sid in new[] { SystemSid, AdminSid })
                security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
            directory.Create(security);
        }

        ValidateDirectory(directory);
    }

    private static void ValidateDirectory(DirectoryInfo directory)
    {
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Maintenance storage must be a local directory.");
        ValidateDirectorySecurity(directory.GetAccessControl());
    }

    private static void ValidateDirectorySecurity(DirectorySecurity security)
    {
        if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner ||
            (!owner.Equals(SystemSid) && !owner.Equals(AdminSid)))
            throw new IOException("Maintenance storage must have a trusted owner.");

        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType == AccessControlType.Allow &&
                !rule.IdentityReference.Equals(SystemSid) && !rule.IdentityReference.Equals(AdminSid))
                throw new IOException("Maintenance storage has an unexpected access rule.");
        }
    }

    private static T? Read<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) ?? throw new InvalidDataException();
    }

    private static void Write<T>(string path, T value) =>
        WriteBytes(path, JsonSerializer.SerializeToUtf8Bytes(value));

    private static void WriteBytes(string path, byte[] bytes)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
