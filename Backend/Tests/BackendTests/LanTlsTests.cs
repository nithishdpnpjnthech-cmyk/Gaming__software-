using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using GamingCafe.Api.Hosting;

namespace GamingCafe.Api.Tests;

public class LanTlsTests
{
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
