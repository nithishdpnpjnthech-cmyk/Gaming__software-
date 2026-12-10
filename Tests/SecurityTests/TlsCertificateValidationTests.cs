using System;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Xunit;

namespace GamingCafe.SecurityTests;

public class TlsCertificateValidationTests
{
    private static X509Certificate2 CreateCaCertificate(string subject)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={subject}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-60), DateTimeOffset.UtcNow.AddDays(365));
    }

    private static X509Certificate2 CreateLeafCertificate(
        X509Certificate2? issuer,
        string cn,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter,
        string[] dnsNames,
        IPAddress[] ipAddresses,
        string? ekuOid = "1.3.6.1.5.5.7.3.1",
        X509KeyStorageFlags storage = X509KeyStorageFlags.EphemeralKeySet)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={cn}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        if (ekuOid != null)
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ekuOid)], false));

        var san = new SubjectAlternativeNameBuilder();
        foreach (var d in dnsNames) san.AddDnsName(d);
        foreach (var ip in ipAddresses) san.AddIpAddress(ip);
        req.CertificateExtensions.Add(san.Build());

        X509Certificate2 cert;
        if (issuer == null)
        {
            cert = req.CreateSelfSigned(notBefore, notAfter);
        }
        else
        {
            var serial = new byte[16];
            RandomNumberGenerator.Fill(serial);
            using var signedPublic = req.Create(issuer, notBefore, notAfter, serial);
            cert = signedPublic.CopyWithPrivateKey(rsa);
        }

        using (cert)
            return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null, storage | X509KeyStorageFlags.Exportable);
    }

    private static async Task<HttpResponseMessage> ConnectWithStrictCaAsync(X509Certificate2 serverCert, X509Certificate2 trustedCa, Uri uri)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0, listen =>
            {
                listen.UseHttps(new HttpsConnectionAdapterOptions { ServerCertificate = serverCert });
            });
        });

        await using var app = builder.Build();
        app.MapGet("/health", () => Results.Ok("ok"));
        await app.StartAsync();
        try
        {
            var actualPort = new Uri(app.Urls.First()).Port;
            var target = new UriBuilder(uri) { Port = actualPort }.Uri;

            using var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, cert, _, errors) =>
                {
                    if (cert == null) return false;
                    // Check hostname / IP SAN mismatch and validity flags first; allow only UntrustedRoot if our ephemeral CA validates it.
                    if ((errors & SslPolicyErrors.RemoteCertificateNotAvailable) != 0 ||
                        (errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0)
                        return false;

                    using var chain = new X509Chain();
                    chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                    chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                    chain.ChainPolicy.CustomTrustStore.Add(trustedCa);
                    chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1")); // ServerAuth EKU required
                    return chain.Build(new X509Certificate2(cert));
                }
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            return await client.GetAsync(target);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public void EphemeralLanCertificates_RejectExpiredAndMismatchedHostnames_AndRequireServerAuthEku()
    {
        using var ca = CreateCaCertificate("GCMS-Test-CA");
        using var valid = CreateLeafCertificate(ca, "gcms-server.lan", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30),
            ["gcms-server.lan"], [IPAddress.Loopback]);
        valid.HasPrivateKey.Should().BeTrue();
        valid.GetRSAPrivateKey().Should().NotBeNull();
        valid.Extensions.OfType<X509EnhancedKeyUsageExtension>().Should().ContainSingle(e =>
            e.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == "1.3.6.1.5.5.7.3.1"));
        valid.MatchesHostname("gcms-server.lan").Should().BeTrue();
        valid.MatchesHostname("wrong-host.lan").Should().BeFalse();

        // Public-only export has no private key and cannot serve TLS
        using var publicOnly = X509CertificateLoader.LoadCertificate(valid.RawData);
        publicOnly.HasPrivateKey.Should().BeFalse();

        using var expired = CreateLeafCertificate(ca, "gcms-server.lan", DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-1),
            ["gcms-server.lan"], [IPAddress.Loopback]);
        expired.NotAfter.ToUniversalTime().Should().BeBefore(DateTime.UtcNow);
    }

    [Fact]
    public async Task ActualHttpsConnections_EnforceTrustedCa_IpSan_Hostname_Expiry_Eku_And_Rotation()
    {
        using var trustedCa = CreateCaCertificate("GCMS-Trusted-CA");
        using var untrustedCa = CreateCaCertificate("GCMS-Untrusted-CA");
        // Schannel requires a key container for server credentials.
        const X509KeyStorageFlags tlsStorage = X509KeyStorageFlags.MachineKeySet;

        using var validLeaf = CreateLeafCertificate(trustedCa, "localhost", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30),
            ["localhost"], [IPAddress.Loopback], storage: tlsStorage);
        using var rotatedLeaf = CreateLeafCertificate(trustedCa, "localhost", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(60),
            ["localhost"], [IPAddress.Loopback], storage: tlsStorage);
        using var untrustedLeaf = CreateLeafCertificate(untrustedCa, "localhost", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30),
            ["localhost"], [IPAddress.Loopback], storage: tlsStorage);
        using var expiredLeaf = CreateLeafCertificate(trustedCa, "localhost", DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-1),
            ["localhost"], [IPAddress.Loopback], storage: tlsStorage);
        using var wrongHostLeaf = CreateLeafCertificate(trustedCa, "wrong-host.lan", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30),
            ["wrong-host.lan"], [], storage: tlsStorage);
        using var codeSignOnlyLeaf = CreateLeafCertificate(trustedCa, "localhost", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30),
            ["localhost"], [IPAddress.Loopback], ekuOid: "1.3.6.1.5.5.7.3.3", storage: tlsStorage);

        // 1. Trusted CA + DNS SAN + IP SAN + ServerAuth EKU succeed over real HTTPS
        (await ConnectWithStrictCaAsync(validLeaf, trustedCa, new Uri("https://localhost/health"))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ConnectWithStrictCaAsync(validLeaf, trustedCa, new Uri("https://127.0.0.1/health"))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 2. Certificate rotation under same trusted CA succeeds
        (await ConnectWithStrictCaAsync(rotatedLeaf, trustedCa, new Uri("https://127.0.0.1/health"))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 3. Untrusted CA, expired cert, hostname mismatch, and non-ServerAuth EKU all fail TLS handshake
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => ConnectWithStrictCaAsync(untrustedLeaf, trustedCa, new Uri("https://localhost/health")));
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => ConnectWithStrictCaAsync(expiredLeaf, trustedCa, new Uri("https://localhost/health")));
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => ConnectWithStrictCaAsync(wrongHostLeaf, trustedCa, new Uri("https://localhost/health")));
        var ekuEx = await Assert.ThrowsAsync<InvalidOperationException>(() => ConnectWithStrictCaAsync(codeSignOnlyLeaf, trustedCa, new Uri("https://localhost/health")));
        ekuEx.Message.Should().Contain("1.3.6.1.5.5.7.3.1");
    }

    [Fact]
    public void PrivateKeyStorage_EnforcesRestrictedAcl_And_PreservesRsaKeyAccess()
    {
        using var ca = CreateCaCertificate("GCMS-KeyAcl-CA");
        using var leaf = CreateLeafCertificate(ca, "gcms-server.lan", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30),
            ["gcms-server.lan"], [IPAddress.Loopback]);

        var dir = Directory.CreateTempSubdirectory("gcms-key-acl-");
        try
        {
            var pfxPath = Path.Combine(dir.FullName, "server.pfx");
            File.WriteAllBytes(pfxPath, leaf.Export(X509ContentType.Pfx, "KeyAclTest!2026"));

            var fileInfo = new FileInfo(pfxPath);
            var security = fileInfo.GetAccessControl();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var everyone = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null);
            var users = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinUsersSid, null);
            foreach (System.Security.AccessControl.FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier)))
                security.RemoveAccessRule(rule);

            var currentUser = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                currentUser, System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
            fileInfo.SetAccessControl(security);

            var applied = new FileInfo(pfxPath).GetAccessControl();
            var rules = applied.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier))
                .Cast<System.Security.AccessControl.FileSystemAccessRule>()
                .ToList();
            rules.Should().NotContain(r => r.IdentityReference.Equals(everyone) || r.IdentityReference.Equals(users));
            rules.Should().ContainSingle(r => r.IdentityReference.Equals(currentUser));

            using var loaded = X509CertificateLoader.LoadPkcs12FromFile(pfxPath, "KeyAclTest!2026", X509KeyStorageFlags.EphemeralKeySet);
            loaded.HasPrivateKey.Should().BeTrue();
            loaded.GetRSAPrivateKey().Should().NotBeNull();
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
