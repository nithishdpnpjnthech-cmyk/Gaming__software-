using System;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.AgentSetup.Services;
using GamingCafe.Shared.Security;
using Xunit;

namespace GamingCafe.Agent.Tests;

/// <summary>Pairing-code trust: the gaming PC reads the server certificate and trusts it only when the Admin PC's code matches.</summary>
public sealed class CertificatePairingTests
{
    private static X509Certificate2 ServerCertificate(string host = "localhost")
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={host}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(host);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        using var withKey = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        // Exportable copy so SslStream can use it as a server certificate on Windows.
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
    }

    private static X509Certificate2 PublicOnly(X509Certificate2 cert) => X509CertificateLoader.LoadCertificate(cert.RawData);

    [Fact]
    public void Pairing_code_is_the_first_80_bits_of_the_sha256_in_groups_of_four()
    {
        using var cert = ServerCertificate();
        var hex = cert.GetCertHashString(HashAlgorithmName.SHA256);
        var code = PublicCertificateTrust.PairingCode(cert);
        code.Should().MatchRegex("^[0-9A-F]{4}(-[0-9A-F]{4}){4}$");
        code.Replace("-", "").Should().Be(hex[..20]);
    }

    [Fact]
    public void Pairing_code_and_full_fingerprint_are_accepted_wrong_or_short_codes_are_refused()
    {
        using var cert = PublicOnly(ServerCertificate());
        var code = PublicCertificateTrust.PairingCode(cert);
        PublicCertificateTrust.Validate(cert, code, true).Succeeded.Should().BeTrue();
        PublicCertificateTrust.Validate(cert, code.ToLowerInvariant().Replace("-", " "), true).Succeeded.Should().BeTrue();
        PublicCertificateTrust.Validate(cert, cert.GetCertHashString(HashAlgorithmName.SHA256), true).Succeeded.Should().BeTrue();

        var wrong = (code[0] == 'A' ? "B" : "A") + code[1..];
        PublicCertificateTrust.Validate(cert, wrong, true).Message.Should().Contain("does not match");
        PublicCertificateTrust.Validate(cert, code[..9], true).Succeeded.Should().BeFalse("a shorter code is not enough");
        PublicCertificateTrust.Validate(cert, "", true).Succeeded.Should().BeFalse();
        PublicCertificateTrust.Validate(cert, code, administratorAuthorized: false).Succeeded.Should().BeFalse();
    }

    [Fact]
    public void Server_checks_still_apply_after_the_code_matches()
    {
        using var cert = PublicOnly(ServerCertificate("gcms-server"));
        var code = PublicCertificateTrust.PairingCode(cert);
        InstallerService.ValidateServerTrustCertificate(cert, code, true, "gcms-server").Succeeded.Should().BeTrue();
        InstallerService.ValidateServerTrustCertificate(cert, code, true, "other-host").Message.Should().Contain("SAN does not match");
        InstallerService.InstallFetchedServerCertificate(cert, "", "gcms-server").Succeeded.Should().BeFalse("no code, no trust");
    }

    [Fact]
    public async Task Fetch_reads_the_presented_certificate_without_trusting_it()
    {
        using var serverCert = ServerCertificate();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var ssl = new SslStream(client.GetStream(), false);
            try { await ssl.AuthenticateAsServerAsync(serverCert, false, false); } catch (Exception) { /* the client rejects on purpose */ }
        });
        try
        {
            var (fetched, message) = await InstallerService.FetchServerCertificateAsync("localhost", port);
            fetched.Should().NotBeNull(message);
            fetched!.GetCertHashString(HashAlgorithmName.SHA256).Should().Be(serverCert.GetCertHashString(HashAlgorithmName.SHA256));
            fetched.HasPrivateKey.Should().BeFalse();
            using var root = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
            root.Open(OpenFlags.ReadOnly);
            root.Certificates.Find(X509FindType.FindByThumbprint, serverCert.Thumbprint, false).Count.Should().Be(0, "fetching never trusts");
        }
        finally
        {
            listener.Stop();
            await Task.WhenAny(serverTask, Task.Delay(5000));
        }
    }

    [Fact]
    public async Task Fetch_reports_an_unreachable_server_plainly()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop(); // nothing listens on this port now
        var (cert, message) = await InstallerService.FetchServerCertificateAsync("127.0.0.1", port, CancellationToken.None);
        cert.Should().BeNull();
        message.Should().Contain("No HTTPS certificate could be read");
    }
}
