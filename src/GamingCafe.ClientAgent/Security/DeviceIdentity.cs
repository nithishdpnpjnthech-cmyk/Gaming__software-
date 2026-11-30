using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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
}

public interface IDeviceIdentityManager
{
    DeviceIdentityData Identity { get; }
    Task InitializeAsync();
    string SignChallenge(string challenge);
}

public class DeviceIdentityManager : IDeviceIdentityManager
{
    private static readonly string StorageDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe");
    private static readonly string IdentityPath = Path.Combine(StorageDir, "identity.bin");

    private DeviceIdentityData _identity = new();
    public DeviceIdentityData Identity => _identity;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(StorageDir);

        if (File.Exists(IdentityPath))
        {
            try
            {
                byte[] encryptedBytes = await File.ReadAllBytesAsync(IdentityPath);
                byte[] decryptedBytes = ProtectedData.Unprotect(
                    encryptedBytes, null, DataProtectionScope.LocalMachine);

                var loaded = JsonSerializer.Deserialize<DeviceIdentityData>(Encoding.UTF8.GetString(decryptedBytes));
                if (loaded != null && !string.IsNullOrEmpty(loaded.DeviceCode))
                {
                    _identity = loaded;
                    return;
                }
            }
            catch
            {
                // Identity corrupted or unreadable; regenerate below
            }
        }

        // Generate new stable identity
        _identity = GenerateNewIdentity();
        await PersistIdentityAsync();
    }

    private DeviceIdentityData GenerateNewIdentity()
    {
        var localId = Guid.NewGuid();
        string machineName = Environment.MachineName;

        // Generate hardware fingerprint hash
        using var sha256 = SHA256.Create();
        string rawHardware = $"{machineName}_{Environment.OSVersion}_{Environment.ProcessorCount}";
        string hwHash = Convert.ToHexString(sha256.ComputeHash(Encoding.UTF8.GetBytes(rawHardware)));

        // Device code format: PC-XXXXXXXX
        string deviceCode = $"PC-{hwHash[..8]}";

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

        var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));

        return new DeviceIdentityData
        {
            LocalDeviceId = localId,
            DeviceCode = deviceCode,
            Hostname = machineName,
            HardwareFingerprintHash = hwHash,
            CertificateThumbprint = cert.Thumbprint.ToUpper(),
            CertificateSerialNumber = cert.SerialNumber,
            CertificateSubject = certSubject,
            CertificateBase64 = Convert.ToBase64String(cert.Export(X509ContentType.Cert))
        };
    }

    private async Task PersistIdentityAsync()
    {
        var json = JsonSerializer.Serialize(_identity);
        byte[] rawBytes = Encoding.UTF8.GetBytes(json);
        byte[] encryptedBytes = ProtectedData.Protect(rawBytes, null, DataProtectionScope.LocalMachine);
        await File.WriteAllBytesAsync(IdentityPath, encryptedBytes);
    }

    public string SignChallenge(string challenge)
    {
        // Cryptographic challenge signing using HMAC of challenge with certificate thumbprint
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(_identity.CertificateThumbprint));
        byte[] hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(challenge));
        return Convert.ToHexString(hash);
    }
}
