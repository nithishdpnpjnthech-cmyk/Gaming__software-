using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace GamingCafe.ClientAgent.Security;

public class DeviceIdentityData
{
    public Guid LocalDeviceId { get; set; } = Guid.NewGuid();
    public string DeviceCode { get; set; } = string.Empty;
    public string Hostname { get; set; } = Environment.MachineName;
    public string HardwareFingerprintHash { get; set; } = string.Empty;
    public string CertificateThumbprint { get; set; } = string.Empty;
    public string CertificateSerialNumber { get; set; } = string.Empty;
    public string CertificateSubject { get; set; } = string.Empty;
    public string CertificateBase64 { get; set; } = string.Empty;
    public string? PrivateKeyBase64 { get; set; }
    public Guid? BackendDeviceId { get; set; }
    public string? BackendServerUrl { get; set; }
}

public interface IDeviceIdentityManager
{
    DeviceIdentityData Identity { get; }
    Task InitializeAsync(bool allowNewIdentity = true);
    Task SaveBackendRegistrationAsync(Guid deviceId, string serverUrl);
    string SignChallenge(string challenge);
    bool NeedsCertificateRenewal(int thresholdDays = 30) => false;
    (DeviceIdentityData Candidate, string NewKeyChallengeSignature) CreateRenewalCandidate(string challenge) =>
        throw new NotSupportedException();
    Task CommitRenewedIdentityAsync(DeviceIdentityData renewedIdentity) => Task.CompletedTask;
    Task RotateForReenrollmentAsync() => Task.CompletedTask;
}

public class DeviceIdentityManager : IDeviceIdentityManager
{
    private readonly string _storageDirectory;
    private readonly string _identityPath;
    private readonly bool _machineStorage;

    public DeviceIdentityManager() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe"))
    {
        _machineStorage = true;
    }

    public DeviceIdentityManager(string storageDirectory)
    {
        _storageDirectory = storageDirectory;
        _identityPath = Path.Combine(storageDirectory, "identity.bin");
    }

    private DeviceIdentityData _identity = new();
    public DeviceIdentityData Identity => _identity;

    public async Task InitializeAsync(bool allowNewIdentity = true)
    {
        if (_machineStorage)
        {
            // The protected store is restricted to SYSTEM and Administrators. A process without those rights
            // would lock its own user out of the folder and then misread "access denied" as "no identity".
            if (!HasMachineStoreRights())
                throw new UnauthorizedAccessException(
                    $"The Client Agent must run as the GamingCafeClientAgent Windows Service (LocalSystem) or from an elevated administrator prompt; it cannot use the protected identity store at {_storageDirectory}.");
            var directory = new DirectoryInfo(_storageDirectory);
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (var trustee in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            {
                acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(trustee, null),
                    FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
            }
            if (directory.Exists)
                directory.SetAccessControl(acl);
            else
                directory.Create(acl);
        }
        else
        {
            Directory.CreateDirectory(_storageDirectory);
        }

        byte[]? encryptedBytes;
        try
        {
            encryptedBytes = await File.ReadAllBytesAsync(_identityPath);
        }
        catch (FileNotFoundException) { encryptedBytes = null; }
        catch (DirectoryNotFoundException) { encryptedBytes = null; }
        catch (UnauthorizedAccessException ex)
        {
            throw new UnauthorizedAccessException(
                $"The device identity at {_identityPath} exists but cannot be read by this account. Run the agent as LocalSystem or an administrator; do not delete the identity.", ex);
        }

        if (encryptedBytes != null)
        {
            var stored = await ReadExistingAsync();
            Validate(stored);
            _identity = stored;
            return;
        }

        if (!allowNewIdentity)
            throw new InvalidDataException("The identity file is missing for an enrolled Agent. Restore the original identity or use supervised administrator re-enrollment.");

        var generated = GenerateNewIdentity();
        await PersistIdentityAsync(generated, false);
        _identity = generated;
    }

    internal async Task<int> InspectAsync()
    {
        try
        {
            var stored = await ReadExistingAsync();
            if (System.Text.RegularExpressions.Regex.IsMatch(stored.DeviceCode ?? "", "^[A-Za-z0-9-]{1,50}$"))
                Console.WriteLine($"Existing device code: {stored.DeviceCode}");
            Validate(stored);
            Console.WriteLine("Agent identity is valid.");
            return 0;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            Console.WriteLine("No Agent identity exists. Verify this is a fresh installation before enrolling.");
            return 3;
        }
        catch (InvalidDataException ex)
        {
            Console.Error.WriteLine($"RE_ENROLLMENT_REQUIRED: {ex.Message}");
            return 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("Agent identity could not be read. Check the ProgramData directory permissions.");
            return 1;
        }
    }

    private async Task<DeviceIdentityData> ReadExistingAsync()
    {
        byte[]? decrypted = null;
        try
        {
            var encrypted = await File.ReadAllBytesAsync(_identityPath);
            decrypted = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.LocalMachine);
            return JsonSerializer.Deserialize<DeviceIdentityData>(decrypted)
                ?? throw new InvalidDataException("Agent identity is unreadable.");
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            throw new InvalidDataException("The stored Agent identity could not be decrypted or parsed.", ex);
        }
        finally
        {
            if (decrypted != null) CryptographicOperations.ZeroMemory(decrypted);
        }
    }

    private static void Validate(DeviceIdentityData identity)
    {
        if (string.IsNullOrWhiteSpace(identity.DeviceCode))
            throw new InvalidDataException("Agent identity has no device code.");
        if (string.IsNullOrWhiteSpace(identity.PrivateKeyBase64))
            throw new InvalidDataException("Stored Agent identity has no private key. Use supervised administrator re-enrollment.");
        if (string.IsNullOrWhiteSpace(identity.CertificateBase64))
            throw new InvalidDataException("Stored Agent identity has no certificate.");

        byte[]? key = null;
        try
        {
            using var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(identity.CertificateBase64));
            using var publicKey = cert.GetRSAPublicKey();
            using var privateKey = RSA.Create();
            key = Convert.FromBase64String(identity.PrivateKeyBase64);
            privateKey.ImportPkcs8PrivateKey(key, out int bytesRead);
            if (bytesRead != key.Length || publicKey is not { KeySize: >= 2048 } ||
                !publicKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(privateKey.ExportSubjectPublicKeyInfo()) ||
                !string.Equals(cert.GetCertHashString(HashAlgorithmName.SHA256), identity.CertificateThumbprint,
                    StringComparison.OrdinalIgnoreCase) ||
                DateTime.UtcNow < cert.NotBefore.ToUniversalTime() || DateTime.UtcNow >= cert.NotAfter.ToUniversalTime())
                throw new InvalidDataException("The Agent certificate and private key do not form a valid current identity.");
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            throw new InvalidDataException("The stored Agent certificate or private key is invalid.", ex);
        }
        finally
        {
            if (key != null) CryptographicOperations.ZeroMemory(key);
        }
    }

    private static bool HasMachineStoreRights()
    {
        if (!OperatingSystem.IsWindows()) return true;
        using var current = WindowsIdentity.GetCurrent();
        return current.IsSystem || new WindowsPrincipal(current).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static DeviceIdentityData GenerateNewIdentity()
    {
        var localId = Guid.NewGuid();
        string machineName = Environment.MachineName;

        // Generate hardware fingerprint hash
        using var sha256 = SHA256.Create();
        string rawHardware = $"{machineName}_{Environment.OSVersion}_{Environment.ProcessorCount}";
        string hwHash = Convert.ToHexString(sha256.ComputeHash(Encoding.UTF8.GetBytes(rawHardware)));

        // Device code format: PC-XXXXXXXX
        string deviceCode = $"PC-{localId:N}";

        // Generate X.509 Client Certificate
        using var rsa = RSA.Create(2048);
        var certSubject = $"CN=GamingCafe-Device-{deviceCode}";
        var req = new CertificateRequest(
            new X500DistinguishedName(certSubject),
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        req.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));

        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));

        return new DeviceIdentityData
        {
            LocalDeviceId = localId,
            DeviceCode = deviceCode,
            Hostname = machineName,
            HardwareFingerprintHash = hwHash,
            CertificateThumbprint = cert.GetCertHashString(HashAlgorithmName.SHA256),
            CertificateSerialNumber = cert.SerialNumber,
            CertificateSubject = certSubject,
            CertificateBase64 = Convert.ToBase64String(cert.RawData),
            PrivateKeyBase64 = Convert.ToBase64String(rsa.ExportPkcs8PrivateKey())
        };
    }

    public async Task SaveBackendRegistrationAsync(Guid deviceId, string serverUrl)
    {
        if (deviceId == Guid.Empty || !Uri.TryCreate(serverUrl, UriKind.Absolute, out var server) || server.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("A valid device ID and HTTPS server URL are required.");
        var authority = server.GetLeftPart(UriPartial.Authority);
        if (_identity.BackendDeviceId.HasValue &&
            (_identity.BackendDeviceId != deviceId || !string.Equals(_identity.BackendServerUrl, authority, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("The protected identity is registered to a different server or device. Re-enrollment is required.");
        var oldId = _identity.BackendDeviceId;
        var oldServer = _identity.BackendServerUrl;
        _identity.BackendDeviceId = deviceId;
        _identity.BackendServerUrl = authority;
        try { await PersistIdentityAsync(_identity, true); }
        catch { _identity.BackendDeviceId = oldId; _identity.BackendServerUrl = oldServer; throw; }
    }

    /// <summary>
    /// Authorized endpoint migration: the same registered device (same device ID, key and certificate) is bound to a new
    /// server URL. Used only by the elevated <c>--set-endpoint</c> command after the new endpoint's certificate was verified.
    /// </summary>
    public async Task MigrateServerAsync(Guid expectedDeviceId, string newServerUrl)
    {
        if (expectedDeviceId == Guid.Empty || !Uri.TryCreate(newServerUrl, UriKind.Absolute, out var server) || server.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("A registered device ID and an HTTPS server URL are required.");
        if (_identity.BackendDeviceId != expectedDeviceId)
            throw new InvalidOperationException("The protected identity is registered to a different device; endpoint migration cannot change the device.");
        var previous = _identity.BackendServerUrl;
        _identity.BackendServerUrl = server.GetLeftPart(UriPartial.Authority);
        try { await PersistIdentityAsync(_identity, true); }
        catch { _identity.BackendServerUrl = previous; throw; }
    }

    private async Task PersistIdentityAsync(DeviceIdentityData identity, bool replace)
    {
        byte[] rawBytes = JsonSerializer.SerializeToUtf8Bytes(identity);
        string temporary = Path.Combine(_storageDirectory, $"identity-{Guid.NewGuid():N}.tmp");
        try
        {
            byte[] encryptedBytes = ProtectedData.Protect(rawBytes, null, DataProtectionScope.LocalMachine);
            await File.WriteAllBytesAsync(temporary, encryptedBytes);
            File.Move(temporary, _identityPath, replace);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rawBytes);
            File.Delete(temporary);
        }
    }

    public bool NeedsCertificateRenewal(int thresholdDays = 30)
    {
        if (string.IsNullOrWhiteSpace(_identity.CertificateBase64)) return false;
        try
        {
            using var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(_identity.CertificateBase64));
            return cert.NotAfter.ToUniversalTime() <= DateTime.UtcNow.AddDays(Math.Max(1, thresholdDays));
        }
        catch
        {
            return false;
        }
    }

    public (DeviceIdentityData Candidate, string NewKeyChallengeSignature) CreateRenewalCandidate(string challenge)
    {
        if (string.IsNullOrWhiteSpace(challenge))
            throw new ArgumentException("Challenge is required.", nameof(challenge));
        if (string.IsNullOrWhiteSpace(_identity.DeviceCode))
            throw new InvalidOperationException("Cannot rotate an uninitialized device identity.");

        using var rsa = RSA.Create(2048);
        var certSubject = $"CN=GamingCafe-Device-{_identity.DeviceCode}";
        var req = new CertificateRequest(
            new X500DistinguishedName(certSubject),
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));

        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddYears(2));
        var candidate = new DeviceIdentityData
        {
            LocalDeviceId = _identity.LocalDeviceId,
            DeviceCode = _identity.DeviceCode,
            Hostname = Environment.MachineName,
            HardwareFingerprintHash = _identity.HardwareFingerprintHash,
            CertificateThumbprint = cert.GetCertHashString(HashAlgorithmName.SHA256),
            CertificateSerialNumber = cert.SerialNumber,
            CertificateSubject = certSubject,
            CertificateBase64 = Convert.ToBase64String(cert.RawData),
            PrivateKeyBase64 = Convert.ToBase64String(rsa.ExportPkcs8PrivateKey()),
            BackendDeviceId = _identity.BackendDeviceId,
            BackendServerUrl = _identity.BackendServerUrl
        };
        var signature = Convert.ToHexString(rsa.SignData(Encoding.UTF8.GetBytes(challenge),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        return (candidate, signature);
    }

    public async Task CommitRenewedIdentityAsync(DeviceIdentityData renewedIdentity)
    {
        Validate(renewedIdentity);
        if (renewedIdentity.LocalDeviceId != _identity.LocalDeviceId ||
            !string.Equals(renewedIdentity.DeviceCode, _identity.DeviceCode, StringComparison.Ordinal))
            throw new InvalidOperationException("Renewed credential identity mismatch.");
        await PersistIdentityAsync(renewedIdentity, replace: true);
        _identity = renewedIdentity;
    }

    public async Task RotateForReenrollmentAsync()
    {
        var (candidate, _) = CreateRenewalCandidate("reenroll-" + Guid.NewGuid().ToString("N"));
        await CommitRenewedIdentityAsync(candidate);
    }

    public string SignChallenge(string challenge)
    {
        using var rsa = RSA.Create();
        byte[] key = Convert.FromBase64String(_identity.PrivateKeyBase64
            ?? throw new InvalidOperationException("Device signing key is unavailable."));
        try
        {
            rsa.ImportPkcs8PrivateKey(key, out _);
            return Convert.ToHexString(rsa.SignData(Encoding.UTF8.GetBytes(challenge),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
