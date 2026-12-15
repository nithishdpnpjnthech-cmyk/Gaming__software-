using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Net;
using GamingCafe.Api.Hosting;

namespace GamingCafe.Api.Tests;

public class LanTlsTests
{
    [Fact]
    public void ChangedIpRequiresAnApprovedHostnameThatResolvesToThisServer()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=host", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("server.example");
        san.AddIpAddress(IPAddress.Parse("192.168.29.98"));
        request.CertificateExtensions.Add(san.Build());
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var current = IPAddress.Parse("172.20.10.3");
        var old = IPAddress.Parse("192.168.29.98");
        Assert.False(LanTls.ValidateExpectedIpOrStableHostname(cert, old.ToString(), "server.example", [old], _ => throw new Exception("DNS must not be used")));
        Assert.True(LanTls.ValidateExpectedIpOrStableHostname(cert, old.ToString(), "server.example", [current], _ => [current]));
        Assert.Throws<InvalidOperationException>(() => LanTls.ValidateExpectedIpOrStableHostname(cert, old.ToString(), "server.example", [current], _ => [IPAddress.Parse("172.20.10.4")]));
        Assert.Throws<InvalidOperationException>(() => LanTls.ValidateExpectedIpOrStableHostname(cert, old.ToString(), old.ToString(), [current], _ => [current]));
        Assert.Throws<InvalidOperationException>(() => LanTls.ValidateExpectedIpOrStableHostname(cert, old.ToString(), "other.example", [current], _ => [current]));
        Assert.Throws<InvalidOperationException>(() => LanTls.ValidateExpectedIpOrStableHostname(cert, "192.168.29.99", "server.example", [current], _ => [current]));
        Assert.Throws<InvalidOperationException>(() => LanTls.ValidateExpectedIpOrStableHostname(cert, old.ToString(), "server.example", [current], _ => throw new System.Net.Sockets.SocketException()));
    }

    [Fact]
    public void ExpectedLanIpMustBePresentAndCoveredByTheCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=host", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("host");
        san.AddIpAddress(IPAddress.Parse("192.168.1.5"));
        request.CertificateExtensions.Add(san.Build());
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var correct = IPAddress.Parse("192.168.1.5");
        var other = IPAddress.Parse("192.168.1.6");
        LanTls.ValidateExpectedIp(cert, correct.ToString(), [correct]);
        Assert.Contains("no longer present", Assert.Throws<InvalidOperationException>(() => LanTls.ValidateExpectedIp(cert, correct.ToString(), [other])).Message);
        Assert.Contains("SAN does not match", Assert.Throws<InvalidOperationException>(() => LanTls.ValidateExpectedIp(cert, other.ToString(), [other])).Message);
        Assert.Contains("LAN IPv4", Assert.Throws<InvalidOperationException>(() => LanTls.ValidateExpectedIp(cert, "127.0.0.1", [IPAddress.Loopback])).Message);
    }

    [Theory]
    [InlineData("expired", "has expired")]
    [InlineData("name", "SAN does not match")]
    [InlineData("private-key", "has no private key")]
    [InlineData("usage", "Server Authentication usage")]
    [InlineData("untrusted", "chain validation failed")]
    public void RejectsInvalidServerCertificate(string scenario, string expectedMessage)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=lan-tls-test.invalid", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("lan-tls-test.invalid");
        request.CertificateExtensions.Add(san.Build());
        if (scenario != "usage")
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddDays(-2), now.AddDays(scenario == "expired" ? -1 : 1));
        using var publicOnly = X509CertificateLoader.LoadCertificate(certificate.RawData);
        var name = scenario == "name" ? "different-name.invalid" : "lan-tls-test.invalid";

        var error = Assert.Throws<InvalidOperationException>(() =>
            LanTls.Validate(scenario == "private-key" ? publicOnly : certificate, name, null, production: false));
        Assert.Contains(expectedMessage, error.Message);
    }
}
