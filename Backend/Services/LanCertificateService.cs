using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.Json;
using GamingCafe.Api.Hosting;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GamingCafe.Api.Services;

public sealed class LanCertificateService(
    IConfiguration configuration,
    IHostEnvironment environment,
    ILogger<LanCertificateService> logger)
{
    // Tests can replace only this storage boundary with ephemeral keys. Production DI always uses
    // the Windows store implementation; there is no configuration switch for replacing it.
    internal Func<X509Certificate2, X509Certificate2, StoreLocation, X509Certificate2> PersistCertificate { get; init; } = PersistCertificatesToStore;
    internal Action<X509Certificate2, X509Certificate2, StoreLocation> RemoveCertificate { get; init; } = RemovePersistedCertificates;
    // Provisioning changes machine trust and a process-wide TLS binding. Serialize requests
    // within this process so two administrators cannot race through the initial-state check.
    private static readonly SemaphoreSlim ProvisionGate = new(1, 1);
    public sealed record CertificateProvisionResult(
        ServerTlsStatusDto Status,
        string? PublicCertificatePath,
        bool RestartRequired);

    internal static (string Hostname, List<string> LanIps) DetectServerNetwork()
    {
        var hostname = Environment.MachineName;
        try
        {
            var dns = Dns.GetHostName();
            if (!string.IsNullOrWhiteSpace(dns)) hostname = dns.Trim();
        }
        catch { }

        var ips = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                            n.NetworkInterfaceType != NetworkInterfaceType.Tunnel))
            {
                foreach (var addr in nic.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(addr.Address))
                    {
                        var text = addr.Address.ToString();
                        if (!ips.Contains(text, StringComparer.OrdinalIgnoreCase))
                            ips.Add(text);
                    }
                }
            }
        }
        catch { }

        return (hostname, ips);
    }

    public ServerTlsStatusDto GetStatus()
    {
        var (detectedHostname, detectedIps) = DetectServerNetwork();
        var section = configuration.GetSection("LanTls");
        bool enabled = section.GetValue<bool>("Enabled");
        string? host = section["Host"];
        string? listen = section["ListenAddress"] ?? "0.0.0.0";
        int port = section.GetValue("Port", 5022);
        string? thumbprint = section["Thumbprint"]?.Replace(" ", "", StringComparison.Ordinal);
        string storeName = section["StoreLocation"] ?? nameof(StoreLocation.LocalMachine);
        _ = Enum.TryParse<StoreLocation>(storeName, true, out var storeLocation);

        var status = new ServerTlsStatusDto
        {
            Enabled = enabled,
            Host = host,
            ListenAddress = listen,
            Port = port,
            DetectedHostname = detectedHostname,
            DetectedLanIps = detectedIps,
            CanExportPublicCertificate = File.Exists(GetPublicTrustExportPath())
        };

        if (string.IsNullOrWhiteSpace(thumbprint))
        {
            status.ValidationError = enabled
                ? "HTTPS is enabled, but no server certificate thumbprint is configured yet."
                : "LAN HTTPS certificate has not been provisioned yet.";
            return status;
        }

        try
        {
            using var store = new X509Store(StoreName.My, storeLocation);
            store.Open(OpenFlags.OpenExistingOnly | OpenFlags.ReadOnly);
            var matches = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);
            if (matches.Count == 0)
            {
                status.ValidationError = $"Configured server certificate ({thumbprint}) was not found in {storeLocation}/My.";
                return status;
            }

            using var cert = matches[0];
            using var publicRoot = TryLoadPublicRoot();
            PopulateCertificateDetails(status, cert, host ?? detectedHostname, section["Subject"], environment.IsProduction(), publicRoot);
            if (!status.CanExportPublicCertificate && File.Exists(GetPublicRootExportPath()))
                status.CanExportPublicCertificate = true;
        }
        catch (Exception ex) when (ex is CryptographicException or UnauthorizedAccessException)
        {
            status.ValidationError = "Cannot access the Windows certificate store on the server. Ensure the service account has permission.";
        }

        return status;
    }

    public async Task<CertificateProvisionResult> ProvisionOrRotateAsync(LanTlsProvisionRequestDto request, CancellationToken ct = default)
    {
        await ProvisionGate.WaitAsync(ct);
        try
        {
            AssertNoExistingBinding();
            Directory.CreateDirectory(GetCertsDirectory());
            // The local manager takes the same lock; one process at a time may initialize
            // the certificate store and binding, including across process boundaries.
            FileStream processLock;
            try { processLock = new FileStream(Path.Combine(GetCertsDirectory(), ".gcms-tls-provision.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) { throw new InvalidOperationException("Another server certificate operation is in progress. No changes were made.", ex); }
            using (processLock)
            {
            AssertNoExistingBinding();
            return await ProvisionInitialAsync(request, ct);
            }
        }
        finally { ProvisionGate.Release(); }
    }

    private void AssertNoExistingBinding()
    {
        // A replacement must not take effect until approved clients have received the new
        // trust and connectivity has been verified. That coordinated workflow does not yet
        // exist, so never overwrite or silently rotate an existing binding or public export.
        var section = configuration.GetSection("LanTls");
        if (section.GetValue<bool>("Enabled") || !string.IsNullOrWhiteSpace(section["Thumbprint"]) ||
            configuration.GetSection("Kestrel:Endpoints").GetChildren().Any() ||
            File.Exists(Path.Combine(environment.ContentRootPath, "appsettings.LanTls.json")) ||
            File.Exists(GetPublicRootExportPath()) || File.Exists(GetPublicTrustExportPath()) ||
            File.Exists(Path.Combine(GetCertsDirectory(), "approved-lan-binding.json")))
            throw new InvalidOperationException("An existing server TLS binding or public certificate was found. Rotation requires approved Client trust migration and verified connectivity; no changes were made.");
    }

    private async Task<CertificateProvisionResult> ProvisionInitialAsync(LanTlsProvisionRequestDto request, CancellationToken ct)
    {
        var (detectedHostname, detectedIps) = DetectServerNetwork();
        var primaryHost = string.IsNullOrWhiteSpace(request.Host) ? detectedHostname : request.Host.Trim();
        if (Uri.CheckHostName(primaryHost) == UriHostNameType.Unknown)
            throw new InvalidOperationException("Enter a valid server hostname or IP address.");
        if (request.Port is < 1 or > 65535)
            throw new InvalidOperationException("Port must be between 1 and 65535.");
        int validityDays = Math.Clamp(request.ValidityDays <= 0 ? 730 : request.ValidityDays, 30, 1825);

        var dnsNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { detectedHostname };
        if (Uri.CheckHostName(primaryHost) == UriHostNameType.Dns)
            dnsNames.Add(primaryHost);
        if (request.DnsNames != null)
        {
            foreach (var d in request.DnsNames.Where(s => !string.IsNullOrWhiteSpace(s)))
            {
                var trimmed = d.Trim();
                if (Uri.CheckHostName(trimmed) == UriHostNameType.Dns)
                    dnsNames.Add(trimmed);
            }
        }

        var ipAddresses = new List<IPAddress>();
        void AddIp(IPAddress ip)
        {
            if (!ipAddresses.Any(existing => existing.Equals(ip)))
                ipAddresses.Add(ip);
        }
        if (IPAddress.TryParse(primaryHost, out var hostIp))
            AddIp(hostIp);
        foreach (var detected in detectedIps)
        {
            if (IPAddress.TryParse(detected, out var parsed))
                AddIp(parsed);
        }
        if (request.IpAddresses != null)
        {
            foreach (var raw in request.IpAddresses.Where(s => !string.IsNullOrWhiteSpace(s)))
            {
                if (!IPAddress.TryParse(raw.Trim(), out var parsed))
                    throw new InvalidOperationException($"Invalid IP address in SAN list: {raw}");
                AddIp(parsed);
            }
        }

        var certsDir = GetCertsDirectory();
        Directory.CreateDirectory(certsDir);
        var storeLocation = GetPreferredStoreLocation();

        using var rootCa = CreateRootCaCertificate($"GCMS-LAN-Root-CA-{detectedHostname}", validityDays + 365);
        using var serverLeaf = CreateSignedLeafCertificate(rootCa, primaryHost, dnsNames, ipAddresses, validityDays);

        X509Certificate2 installedLeaf;
        try
        {
            installedLeaf = PersistCertificate(rootCa, serverLeaf, storeLocation);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or CryptographicException)
        {
            logger.LogWarning(ex, "Could not write certificates to {StoreLocation}; falling back to CurrentUser store.", storeLocation);
            if (storeLocation == StoreLocation.LocalMachine)
            {
                storeLocation = StoreLocation.CurrentUser;
                installedLeaf = PersistCertificate(rootCa, serverLeaf, storeLocation);
            }
            else
            {
                throw new InvalidOperationException("Unable to install the server certificate in the Windows certificate store. Run the Server Installer elevated once to authorize key storage.");
            }
        }

        using (installedLeaf)
        {
            var rootCerPath = GetPublicRootExportPath();
            var leafCerPath = GetPublicTrustExportPath();
            var rootBytes = rootCa.Export(X509ContentType.Cert);
            var leafBytes = serverLeaf.Export(X509ContentType.Cert);
            var rootWritten = false;
            var leafWritten = false;
            try
            {
                var status = new ServerTlsStatusDto
                {
                    Enabled = true,
                    Host = primaryHost,
                    ListenAddress = "0.0.0.0",
                    Port = request.Port,
                    DetectedHostname = detectedHostname,
                    DetectedLanIps = detectedIps,
                    CanExportPublicCertificate = true
                };
                PopulateCertificateDetails(status, installedLeaf, primaryHost, installedLeaf.Subject, environment.IsProduction(), rootCa);
                if (!status.ChainValid)
                    throw new InvalidOperationException($"Generated certificate validation failed: {status.ValidationError}");

                // The exports contain public certificates only. Never overwrite a concurrently created file.
                await WriteBytesAtomicallyAsync(rootCerPath, rootBytes, ct);
                rootWritten = true;
                await WriteBytesAtomicallyAsync(leafCerPath, leafBytes, ct);
                leafWritten = true;
                await WriteLanTlsOverrideConfigAsync(primaryHost, request.Port, installedLeaf.Thumbprint,
                    installedLeaf.Subject, storeLocation, ct);
                return new CertificateProvisionResult(status, rootCerPath, RestartRequired: true);
            }
            catch (Exception provisionError)
            {
                var cleanupErrors = new List<Exception>();
                void Cleanup(Action action) { try { action(); } catch (Exception ex) { cleanupErrors.Add(ex); } }
                if (rootWritten) Cleanup(() => DeleteUnchangedFile(rootCerPath, rootBytes));
                if (leafWritten) Cleanup(() => DeleteUnchangedFile(leafCerPath, leafBytes));
                Cleanup(() => RemoveCertificate(rootCa, installedLeaf, storeLocation));
                if (cleanupErrors.Count != 0)
                    throw new AggregateException("Certificate provisioning failed and rollback was incomplete; inspect the certificate store and public exports before retrying.", new[] { provisionError }.Concat(cleanupErrors));
                throw;
            }
        }
    }

    public byte[]? ReadPublicTrustCertificateBytes(out string fileName)
    {
        var rootPath = GetPublicRootExportPath();
        if (File.Exists(rootPath))
        {
            fileName = "gcms-lan-root.cer";
            return File.ReadAllBytes(rootPath);
        }

        var leafPath = GetPublicTrustExportPath();
        if (File.Exists(leafPath))
        {
            fileName = "gcms-lan-server.cer";
            return File.ReadAllBytes(leafPath);
        }

        var section = configuration.GetSection("LanTls");
        var thumbprint = section["Thumbprint"]?.Replace(" ", "", StringComparison.Ordinal);
        if (!string.IsNullOrWhiteSpace(thumbprint))
        {
            var locationName = section["StoreLocation"] ?? nameof(StoreLocation.LocalMachine);
            if (Enum.TryParse<StoreLocation>(locationName, true, out var location))
            {
                try
                {
                    using var store = new X509Store(StoreName.My, location);
                    store.Open(OpenFlags.OpenExistingOnly | OpenFlags.ReadOnly);
                    var matches = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);
                    if (matches.Count > 0)
                    {
                        using var cert = matches[0];
                        fileName = "gcms-lan-server.cer";
                        return cert.Export(X509ContentType.Cert);
                    }
                }
                catch { }
            }
        }

        fileName = "gcms-lan-root.cer";
        return null;
    }

    private string GetCertsDirectory() =>
        configuration["LanTls:ExportDirectory"]
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe", "Certs");

    private string GetPublicRootExportPath() => Path.Combine(GetCertsDirectory(), "gcms-lan-root.cer");
    private string GetPublicTrustExportPath() => Path.Combine(GetCertsDirectory(), "gcms-lan-server.cer");

    private StoreLocation GetPreferredStoreLocation()
    {
        if (Enum.TryParse<StoreLocation>(configuration["LanTls:StoreLocation"], true, out var configured))
            return configured;
        return OperatingSystem.IsWindows() ? StoreLocation.LocalMachine : StoreLocation.CurrentUser;
    }

    private static X509Certificate2 CreateRootCaCertificate(string cn, int validityDays)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={cn}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        var now = DateTimeOffset.UtcNow;
        return req.CreateSelfSigned(now.AddHours(-1), now.AddDays(validityDays));
    }

    private static X509Certificate2 CreateSignedLeafCertificate(
        X509Certificate2 issuer,
        string cn,
        IEnumerable<string> dnsNames,
        IEnumerable<IPAddress> ipAddresses,
        int validityDays)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={cn}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));

        var san = new SubjectAlternativeNameBuilder();
        foreach (var dns in dnsNames) san.AddDnsName(dns);
        foreach (var ip in ipAddresses) san.AddIpAddress(ip);
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));

        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F; // positive ASN.1 integer
        var notBefore = DateTimeOffset.UtcNow.AddHours(-1);
        var notAfter = notBefore.AddDays(validityDays);
        using var signedPublic = req.Create(issuer, notBefore, notAfter, serial);
        return signedPublic.CopyWithPrivateKey(rsa);
    }

    private X509Certificate2? TryLoadPublicRoot()
    {
        var rootPath = GetPublicRootExportPath();
        if (!File.Exists(rootPath)) return null;
        try { return X509CertificateLoader.LoadCertificateFromFile(rootPath); }
        catch { return null; }
    }

    private static X509Certificate2 PersistCertificatesToStore(X509Certificate2 rootCa, X509Certificate2 serverLeaf, StoreLocation location)
    {
        var rootAdded = false;
        X509Certificate2? persisted = null;
        try
        {
            // Only LocalMachine\Root allows unattended service installation without interactive UI prompts.
            if (location == StoreLocation.LocalMachine)
            {
                using var publicRoot = X509CertificateLoader.LoadCertificate(rootCa.RawData);
                using var rootStore = new X509Store(StoreName.Root, location);
                rootStore.Open(OpenFlags.ReadWrite);
                rootStore.Add(publicRoot);
                rootAdded = true;
            }

            var pfxBytes = serverLeaf.Export(X509ContentType.Pfx);
            try
            {
                var flags = X509KeyStorageFlags.PersistKeySet |
                    (location == StoreLocation.LocalMachine ? X509KeyStorageFlags.MachineKeySet : X509KeyStorageFlags.UserKeySet);
                persisted = X509CertificateLoader.LoadPkcs12(pfxBytes, null, flags);
            }
            finally { CryptographicOperations.ZeroMemory(pfxBytes); }

            using var myStore = new X509Store(StoreName.My, location);
            myStore.Open(OpenFlags.ReadWrite);
            myStore.Add(persisted);
            return persisted;
        }
        catch (Exception error)
        {
            var cleanupErrors = new List<Exception>();
            try
            {
                if (persisted != null)
                    try { RemoveFromStore(StoreName.My, location, persisted); } catch (Exception ex) { cleanupErrors.Add(ex); }
                if (rootAdded)
                    try { RemoveFromStore(StoreName.Root, location, rootCa); } catch (Exception ex) { cleanupErrors.Add(ex); }
            }
            finally { persisted?.Dispose(); }
            if (cleanupErrors.Count != 0)
                throw new AggregateException("Certificate store installation failed and rollback was incomplete.", new[] { error }.Concat(cleanupErrors));
            throw;
        }
    }

    private static void RemovePersistedCertificates(X509Certificate2 root, X509Certificate2 leaf, StoreLocation location)
    {
        var errors = new List<Exception>();
        try { RemoveFromStore(StoreName.My, location, leaf); } catch (Exception ex) { errors.Add(ex); }
        if (location == StoreLocation.LocalMachine)
            try { RemoveFromStore(StoreName.Root, location, root); } catch (Exception ex) { errors.Add(ex); }
        if (errors.Count != 0) throw new AggregateException("Certificate store rollback was incomplete.", errors);
    }

    private static void RemoveFromStore(StoreName name, StoreLocation location, X509Certificate2 certificate)
    {
        using var store = new X509Store(name, location);
        store.Open(OpenFlags.ReadWrite);
        foreach (var match in store.Certificates.Find(X509FindType.FindByThumbprint, certificate.Thumbprint, validOnly: false))
            using (match) store.Remove(match);
    }

    private static void DeleteUnchangedFile(string path, byte[] original)
    {
        if (!File.Exists(path)) return;
        if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(original))
            throw new IOException("A public certificate export changed during rollback and was preserved.");
        File.Delete(path);
    }

    private static void PopulateCertificateDetails(
        ServerTlsStatusDto status,
        X509Certificate2 cert,
        string expectedHost,
        string? expectedSubject,
        bool isProduction,
        X509Certificate2? publicRootCa = null)
    {
        status.HasActiveCertificate = true;
        status.Subject = cert.Subject;
        status.Thumbprint = cert.Thumbprint;
        status.NotBeforeUtc = new DateTimeOffset(cert.NotBefore.ToUniversalTime(), TimeSpan.Zero);
        status.NotAfterUtc = new DateTimeOffset(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        status.ExpiresInDays = (int)Math.Floor((status.NotAfterUtc.Value - DateTimeOffset.UtcNow).TotalDays);
        status.RenewalRecommended = status.ExpiresInDays <= 30;

        var sanExt = cert.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        if (sanExt != null)
        {
            status.DnsSanNames = sanExt.EnumerateDnsNames().ToList();
            status.IpSanAddresses = sanExt.EnumerateIPAddresses().Select(ip => ip.ToString()).ToList();
        }

        try
        {
            LanTls.Validate(cert, expectedHost, expectedSubject, isProduction);
            status.ChainValid = true;
            status.SystemTrustValid = true;
            status.ValidationError = null;
        }
        catch (InvalidOperationException ex)
        {
            if (publicRootCa != null && ex.Message.Contains("chain validation failed", StringComparison.OrdinalIgnoreCase))
            {
                using var customChain = new X509Chain();
                customChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                customChain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                customChain.ChainPolicy.CustomTrustStore.Add(publicRootCa);
                customChain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
                if (customChain.Build(cert))
                {
                    status.ChainValid = true;
                    status.SystemTrustValid = false;
                    status.ValidationError = "The chain matches the generated public CA, but the server process does not yet trust it. Verify and install the authorized CA before starting LAN HTTPS.";
                    return;
                }
            }
            status.ChainValid = false;
            status.ValidationError = ex.Message;
        }
    }

    private async Task WriteLanTlsOverrideConfigAsync(
        string host,
        int port,
        string thumbprint,
        string subject,
        StoreLocation storeLocation,
        CancellationToken ct)
    {
        var configPath = Path.Combine(environment.ContentRootPath, "appsettings.LanTls.json");
        var tempPath = Path.Combine(environment.ContentRootPath, $".appsettings.LanTls.{Guid.NewGuid():N}.tmp");
        var payload = new
        {
            LanTls = new
            {
                Enabled = true,
                Host = host,
                ListenAddress = "0.0.0.0",
                Port = port,
                StoreLocation = storeLocation.ToString(),
                Thumbprint = thumbprint,
                Subject = subject,
                ExportDirectory = GetCertsDirectory()
            }
        };
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        try
        {
            await File.WriteAllTextAsync(tempPath, json, ct);
            File.Move(tempPath, configPath, overwrite: false);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private static async Task WriteBytesAtomicallyAsync(string destination, byte[] data, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(dir);
        var temp = Path.Combine(dir, $".cert-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temp, data, ct);
            File.Move(temp, destination, overwrite: false);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
