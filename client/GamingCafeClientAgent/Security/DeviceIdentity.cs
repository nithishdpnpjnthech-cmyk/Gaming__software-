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
    Task InitializeAsync();
    Task SaveBackendRegistrationAsync(Guid deviceId, string serverUrl);
    string SignChallenge(string challenge);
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

    public async Task InitializeAsync()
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
            byte[] decryptedBytes = ProtectedData.Unprotect(encryptedBytes, null, DataProtectionScope.LocalMachine);
            try
            {
                _identity = JsonSerializer.Deserialize<DeviceIdentityData>(decryptedBytes)
                    ?? throw new InvalidDataException("Device identity is unreadable.");
                if (string.IsNullOrWhiteSpace(_identity.DeviceCode))
                    throw new InvalidDataException("Device identity has no device code.");

                if (_identity.PrivateKeyBase64 is null)
                {
                    throw new InvalidDataException(
                        "Legacy identity has no private key. Follow the administrator re-enrollment procedure.");
                }

                return;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(decryptedBytes);
            }
        }

        _identity = GenerateNewIdentity();
        await PersistIdentityAsync(false);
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
        try { await PersistIdentityAsync(true); }
        catch { _identity.BackendDeviceId = oldId; _identity.BackendServerUrl = oldServer; throw; }
    }

    private async Task PersistIdentityAsync(bool replace)
    {
        byte[] rawBytes = JsonSerializer.SerializeToUtf8Bytes(_identity);
        try
        {
            byte[] encryptedBytes = ProtectedData.Protect(rawBytes, null, DataProtectionScope.LocalMachine);
            if (!replace)
            {
                await using var stream = new FileStream(_identityPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await stream.WriteAsync(encryptedBytes);
            }
            else
            {
                var temporaryPath = Path.Combine(_storageDirectory, $"identity.{Guid.NewGuid():N}.tmp");
                try
                {
                    await File.WriteAllBytesAsync(temporaryPath, encryptedBytes);
                    File.Move(temporaryPath, _identityPath, true);
                }
                finally { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rawBytes);
        }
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
