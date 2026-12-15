using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace GamingCafe.Api.Hosting;

internal static class LanTls
{
    internal static void Configure(WebApplicationBuilder builder)
    {
        var config = builder.Configuration.GetSection("LanTls");
        if (!config.GetValue<bool>("Enabled")) return;
        if (!builder.Environment.IsDevelopment() && !builder.Environment.IsStaging() && !builder.Environment.IsProduction())
            throw new InvalidOperationException("LanTls requires a recognized environment: Development, Staging, or Production.");
        if (builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().Any())
            throw new InvalidOperationException("Choose either LanTls or Kestrel:Endpoints configuration.");

        var host = config["Host"];
        if (string.IsNullOrWhiteSpace(host) || Uri.CheckHostName(host) == UriHostNameType.Unknown)
            throw new InvalidOperationException("Set LanTls:Host to the DNS name or IP that clients will use.");
        if (!IPAddress.TryParse(config["ListenAddress"] ?? "0.0.0.0", out var address))
            throw new InvalidOperationException("Set LanTls:ListenAddress to a local IP address or 0.0.0.0.");
        var port = config.GetValue("Port", 5022);
        if (port is < 1 or > 65535)
            throw new InvalidOperationException("LanTls:Port must be between 1 and 65535.");

        var locationName = config["StoreLocation"] ?? nameof(StoreLocation.LocalMachine);
        if (!Enum.TryParse<StoreLocation>(locationName, true, out var location) || !Enum.IsDefined(location))
            throw new InvalidOperationException("LanTls:StoreLocation must be LocalMachine or CurrentUser.");
        var thumbprint = config["Thumbprint"]?.Replace(" ", "", StringComparison.Ordinal);
        if (thumbprint is not { Length: 40 } || !thumbprint.All(Uri.IsHexDigit))
            throw new InvalidOperationException("Set LanTls:Thumbprint to the approved server certificate's Windows thumbprint.");

        using var store = new X509Store(StoreName.My, location);
        store.Open(OpenFlags.OpenExistingOnly | OpenFlags.ReadOnly);
        var matches = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);
        if (matches.Count != 1)
            throw new InvalidOperationException($"Server certificate not found uniquely in {location}/My. Check LanTls:Thumbprint.");
        var certificate = matches[0];
        try
        {
            Validate(certificate, host, config["Subject"], builder.Environment.IsProduction());
            var expectedIp = config["ExpectedIp"];
            if (!string.IsNullOrWhiteSpace(expectedIp))
            {
                var localAddresses = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up)
                    .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                    .Select(a => a.Address).ToArray();
                if (ValidateExpectedIpOrStableHostname(certificate, expectedIp, host, localAddresses, Dns.GetHostAddresses))
                    Console.Error.WriteLine("The approved IP has changed, but the certificate-matched hostname resolves to this server. Clients configured with the old IP require an authorized endpoint migration.");
            }
            var remaining = certificate.NotAfter.ToUniversalTime() - DateTime.UtcNow;
            if (remaining <= TimeSpan.FromDays(7))
                Console.Error.WriteLine("WARNING: The approved LAN TLS certificate expires within 7 days. Plan an authorized Client trust migration.");
            else if (remaining <= TimeSpan.FromDays(30))
                Console.Error.WriteLine("WARNING: The approved LAN TLS certificate expires within 30 days. Plan an authorized Client trust migration.");
        }
        catch
        {
            certificate.Dispose();
            throw;
        }

        builder.Services.AddSingleton(_ => new ServerCertificate(certificate));
        builder.WebHost.ConfigureKestrel(options =>
        {
            var selected = options.ApplicationServices.GetRequiredService<ServerCertificate>();
            void Https(Microsoft.AspNetCore.Server.Kestrel.Core.ListenOptions endpoint) => endpoint.UseHttps(new HttpsConnectionAdapterOptions
            {
                ServerCertificate = selected.Certificate,
                SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            });
            // 0.0.0.0 listens on IPv4 and IPv6: the approved hostname usually resolves to IPv6 first, and an IPv4-only
            // listener made such clients wait for each IPv6 attempt to fail before trying IPv4.
            if (address.Equals(IPAddress.Any)) options.ListenAnyIP(port, Https);
            else options.Listen(address, port, Https);
        });
    }

    internal static void ValidateExpectedIp(X509Certificate2 certificate, string expectedIp, IEnumerable<IPAddress> localAddresses)
    {
        if (!IPAddress.TryParse(expectedIp, out var address) || address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
            throw new InvalidOperationException("LanTls:ExpectedIp must be the selected LAN IPv4 address.");
        if (!localAddresses.Any(address.Equals))
            throw new InvalidOperationException("The approved LAN IP is no longer present on an active adapter. Use the certificate manager to review the endpoint.");
        if (!certificate.MatchesHostname(address.ToString(), allowCommonName: false))
            throw new InvalidOperationException("The certificate SAN does not match the approved LAN IP. A verified certificate migration is required.");
    }

    // Returns true only when a previously approved IP is absent but the already-approved DNS identity
    // still names this server. A DNS change never approves a new certificate or updates enrolled clients.
    internal static bool ValidateExpectedIpOrStableHostname(X509Certificate2 certificate, string expectedIp, string host,
        IEnumerable<IPAddress> localAddresses, Func<string, IPAddress[]> resolve)
    {
        var local = localAddresses.ToArray();
        if (!IPAddress.TryParse(expectedIp, out var address) || address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
            throw new InvalidOperationException("LanTls:ExpectedIp must be the selected LAN IPv4 address.");
        if (local.Any(address.Equals))
        {
            ValidateExpectedIp(certificate, expectedIp, local);
            return false;
        }
        if (!certificate.MatchesHostname(address.ToString(), allowCommonName: false))
            throw new InvalidOperationException("The certificate SAN does not match the approved LAN IP. A verified certificate migration is required.");
        if (Uri.CheckHostName(host) != UriHostNameType.Dns || !certificate.MatchesHostname(host, allowCommonName: false))
            throw new InvalidOperationException("The approved LAN IP is no longer present on an active adapter. Use the certificate manager to review the endpoint.");
        IPAddress[] resolved;
        try { resolved = resolve(host); }
        catch (SocketException) { throw new InvalidOperationException("The approved LAN IP is no longer present and the approved hostname cannot be resolved. Review DNS and the endpoint."); }
        if (!resolved.Any(candidate => candidate.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(candidate) && local.Any(candidate.Equals)))
            throw new InvalidOperationException("The approved LAN IP is no longer present and the approved hostname does not resolve to an active local IPv4 address. Review DNS and the endpoint.");
        return true;
    }

    internal static void Validate(X509Certificate2 certificate, string host, string? subject, bool production)
    {
        if (!string.IsNullOrWhiteSpace(subject) && !certificate.Subject.Equals(subject, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Server certificate subject differs from LanTls:Subject.");
        var now = DateTime.UtcNow;
        if (now > certificate.NotAfter.ToUniversalTime())
            throw new InvalidOperationException("The server certificate has expired. Install a renewed certificate.");
        if (now < certificate.NotBefore.ToUniversalTime())
            throw new InvalidOperationException("The server certificate is not yet valid. Check its dates and system time.");
        if (!certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>()
                .SelectMany(extension => extension.EnhancedKeyUsages.Cast<Oid>())
                .Any(oid => oid.Value == "1.3.6.1.5.5.7.3.1"))
            throw new InvalidOperationException("The certificate must include Server Authentication usage.");
        if (!certificate.MatchesHostname(host, allowCommonName: false))
            throw new InvalidOperationException("The certificate SAN does not match LanTls:Host.");
        if (!certificate.HasPrivateKey)
            throw new InvalidOperationException("The server certificate has no private key in the selected Personal store.");

        try
        {
            var challenge = RandomNumberGenerator.GetBytes(32);
            using var rsa = certificate.GetRSAPrivateKey();
            using var ecdsa = certificate.GetECDsaPrivateKey();
            if (rsa != null) rsa.SignData(challenge, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            else if (ecdsa != null) ecdsa.SignData(challenge, HashAlgorithmName.SHA256);
            else throw new CryptographicException();
        }
        catch (Exception ex) when (ex is CryptographicException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("The server process cannot use the certificate private key. Check the key ACL and certificate algorithm.");
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = production ? X509RevocationMode.Online : X509RevocationMode.NoCheck;
        chain.ChainPolicy.UrlRetrievalTimeout = TimeSpan.FromSeconds(5);
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
        if (!chain.Build(certificate))
        {
            var status = string.Join(", ", chain.ChainStatus.Select(item => item.Status));
            throw new InvalidOperationException($"Server certificate chain validation failed ({status}). Verify the approved CA chain and trust stores.");
        }
    }

    private sealed class ServerCertificate(X509Certificate2 certificate) : IDisposable
    {
        public X509Certificate2 Certificate { get; } = certificate;
        public void Dispose() => Certificate.Dispose();
    }
}
