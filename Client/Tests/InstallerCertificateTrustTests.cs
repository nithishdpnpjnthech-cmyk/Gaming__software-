using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FluentAssertions;
using GamingCafe.AgentSetup.Services;
using Xunit;

namespace GamingCafe.Agent.Tests;

public class InstallerCertificateTrustTests
{
    private static System.IO.MemoryStream Json(string value) => new(Encoding.UTF8.GetBytes(value));

    [Fact]
    public void SiteConnectionRequiresValidHostAndPort()
    {
        using var valid = Json("{\"serverHost\":\"192.168.1.42\",\"serverPort\":5022}");
        InstallerService.ParseSiteConnection(valid).Should().Be(new SiteConnection("192.168.1.42", 5022));
        foreach (var bad in new[] {
            "{}", "{\"serverHost\":\"https://bad/path\",\"serverPort\":5022}",
            "{\"serverHost\":\"valid.test\",\"serverPort\":0}",
            "{\"serverHost\":\"valid.test\",\"serverPort\":\"5022\"}",
            "{\"serverHost\":\"valid.test\",\"serverPort\":5022,\"extra\":true}"
        })
        {
            using var stream = Json(bad);
            var act = () => InstallerService.ParseSiteConnection(stream);
            act.Should().Throw<System.IO.InvalidDataException>();
        }
    }

    [Fact]
    public void ServerTrustRequiresApprovedFingerprintMatchingSanAndServerUsage()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=server.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("server.test");
        san.AddIpAddress(System.Net.IPAddress.Parse("192.168.1.42"));
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        using var source = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var cert = X509CertificateLoader.LoadCertificate(source.Export(X509ContentType.Cert));
        var fingerprint = cert.GetCertHashString(HashAlgorithmName.SHA256);
        InstallerService.ValidateServerTrustCertificate(cert, fingerprint, true, "server.test").Succeeded.Should().BeTrue();
        InstallerService.ValidateServerTrustCertificate(cert, fingerprint, true, "192.168.1.42").Succeeded.Should().BeTrue();
        InstallerService.ValidateServerTrustCertificate(cert, fingerprint, true, "192.168.1.43").Succeeded.Should().BeFalse();
        InstallerService.ValidateServerTrustCertificate(cert, fingerprint, false, "server.test").Succeeded.Should().BeFalse();
        InstallerService.ValidateServerTrustCertificate(cert, new string('0', 64), true, "server.test").Succeeded.Should().BeFalse();
        InstallerService.ValidateServerTrustCertificate(cert, fingerprint, true, null).Succeeded.Should().BeFalse();

        var wrongUsage = new CertificateRequest("CN=server.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        wrongUsage.CertificateExtensions.Add(san.Build());
        wrongUsage.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.3") }, false));
        using var wrongSource = wrongUsage.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var wrong = X509CertificateLoader.LoadCertificate(wrongSource.Export(X509ContentType.Cert));
        InstallerService.ValidateServerTrustCertificate(wrong, wrong.GetCertHashString(HashAlgorithmName.SHA256), true, "server.test").Succeeded.Should().BeFalse();

        var caRequest = new CertificateRequest("CN=server.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(san.Build());
        caRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var caSource = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var ca = X509CertificateLoader.LoadCertificate(caSource.Export(X509ContentType.Cert));
        InstallerService.ValidateServerTrustCertificate(ca, ca.GetCertHashString(HashAlgorithmName.SHA256), true, "server.test").Succeeded.Should().BeFalse();
    }

    [Fact]
    public void PublicTrustRequiresAuthorizationAndMatchingIndependentSha256()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=GCMS test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var privateCertificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var certificate = X509CertificateLoader.LoadCertificate(privateCertificate.Export(X509ContentType.Cert));
        var fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);

        InstallerService.ValidatePublicTrustCertificate(certificate, fingerprint, false).Succeeded.Should().BeFalse();
        InstallerService.ValidatePublicTrustCertificate(certificate, null, true).Succeeded.Should().BeFalse();
        InstallerService.ValidatePublicTrustCertificate(certificate, new string('0', 64), true).Succeeded.Should().BeFalse();
        InstallerService.ValidatePublicTrustCertificate(certificate, "not a fingerprint", true).Succeeded.Should().BeFalse();
        InstallerService.ValidatePublicTrustCertificate(privateCertificate, fingerprint, true).Succeeded.Should().BeFalse();
        InstallerService.ValidatePublicTrustCertificate(certificate, fingerprint.ToLowerInvariant(), true).Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData(-10, -1)]
    [InlineData(1, 10)]
    public void ExpiredOrNotYetValidCertificatesAreRejected(int fromDays, int toDays)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=GCMS test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var source = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(fromDays), DateTimeOffset.UtcNow.AddDays(toDays));
        using var certificate = X509CertificateLoader.LoadCertificate(source.Export(X509ContentType.Cert));
        InstallerService.ValidatePublicTrustCertificate(certificate, certificate.GetCertHashString(HashAlgorithmName.SHA256), true)
            .Succeeded.Should().BeFalse();
    }

    private static X509Certificate2 SelfSigned(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var source = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadCertificate(source.Export(X509ContentType.Cert));
    }

    [Fact]
    public void SiteConnectionMayCarryAValidatedCertificatePin()
    {
        var pin = new string('a', 64);
        using var valid = Json("{\"serverHost\":\"192.168.1.42\",\"serverPort\":5022,\"serverCertificateSha256\":\"" + pin + "\"}");
        InstallerService.ParseSiteConnection(valid).Should().Be(new SiteConnection("192.168.1.42", 5022, pin.ToUpperInvariant()));
        foreach (var bad in new[] { "\"abc\"", "null", "7", "\"" + new string('z', 64) + "\"" })
        {
            using var stream = Json("{\"serverHost\":\"192.168.1.42\",\"serverPort\":5022,\"serverCertificateSha256\":" + bad + "}");
            var act = () => InstallerService.ParseSiteConnection(stream);
            act.Should().Throw<System.IO.InvalidDataException>();
        }
    }

    [Fact]
    public void AutomaticTrustNeedsBothTheMatchingBuildPinAndATrustedInstallerSignature()
    {
        using var cert = SelfSigned("site.test");
        using var other = SelfSigned("other.test");
        var pin = cert.GetCertHashString(HashAlgorithmName.SHA256);
        var site = new SiteConnection("site.test", 5022, pin);
        InstallerService.ResolveAutomaticTrustPin(site, cert, installerSignatureTrusted: true).Should().Be(pin);
        InstallerService.ResolveAutomaticTrustPin(site, cert, installerSignatureTrusted: false).Should().BeNull("an unsigned installer cannot vouch for its own certificate");
        InstallerService.ResolveAutomaticTrustPin(site, other, installerSignatureTrusted: true).Should().BeNull("the embedded certificate must be the pinned one");
        InstallerService.ResolveAutomaticTrustPin(new SiteConnection("site.test", 5022), cert, installerSignatureTrusted: true).Should().BeNull("no pin means manual verification");
        InstallerService.ResolveAutomaticTrustPin(null, cert, installerSignatureTrusted: true).Should().BeNull();
    }

    [Fact]
    public void AnUnsignedFileIsNeverTreatedAsATrustedInstaller()
    {
        var path = System.IO.Path.GetTempFileName();
        try
        {
            System.IO.File.WriteAllBytes(path, new byte[] { 0x4D, 0x5A, 1, 2, 3 });
            Services_IsTrusted(path).Should().BeFalse();
            Services_IsTrusted(path + ".missing").Should().BeFalse();
        }
        finally { System.IO.File.Delete(path); }
    }

    private static bool Services_IsTrusted(string path) => GamingCafe.AgentSetup.Services.InstallerSignature.IsFileSignatureTrusted(path, out _);
}
