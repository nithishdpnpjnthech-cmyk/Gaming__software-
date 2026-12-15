using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.Updates;
using FluentAssertions;
using Xunit;

namespace GamingCafe.Agent.Tests;

public class UpdatePublisherPolicyTests
{
    [Fact]
    public void OnlyAnExplicitMatchingSha256CertificateFingerprintIsApproved()
    {
        var signer = new string('A', 64);
        WindowsAuthenticodeVerifier.IsApprovedSigner(signer, null).Should().BeFalse();
        WindowsAuthenticodeVerifier.IsApprovedSigner(signer, Array.Empty<string>()).Should().BeFalse();
        WindowsAuthenticodeVerifier.IsApprovedSigner(signer, new[] { new string('B', 64) }).Should().BeFalse();
        WindowsAuthenticodeVerifier.IsApprovedSigner(signer, new[] { "not hex", new string('A', 40) }).Should().BeFalse();
        WindowsAuthenticodeVerifier.IsApprovedSigner(signer, new[] { new string('a', 64) }).Should().BeTrue();
        WindowsAuthenticodeVerifier.IsApprovedSigner(signer, new[] { string.Join(":", new[] { new string('A', 32), new string('A', 32) }) }).Should().BeTrue();
        WindowsAuthenticodeVerifier.IsApprovedSigner("not hex", new[] { signer }).Should().BeFalse();
        new AgentConfig().TrustedUpdateSignerSha256.Should().BeEmpty();
    }

    [Fact]
    public void WindowsVerifierBindsApprovalToTheSignerActuallyVerifiedByWinTrust()
    {
        // A signed Microsoft runtime host supplies a real Authenticode fixture without changing certificate stores.
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        File.Exists(file).Should().BeTrue();
        // This API reads the embedded Authenticode signer solely to supply an independent test pin;
        // X509CertificateLoader does not extract a certificate from a signed executable.
#pragma warning disable SYSLIB0057
        using var signedCertificate = X509Certificate.CreateFromSignedFile(file);
#pragma warning restore SYSLIB0057
        using var publicCertificate = X509CertificateLoader.LoadCertificate(signedCertificate.Export(X509ContentType.Cert));
        var fingerprint = publicCertificate.GetCertHashString(HashAlgorithmName.SHA256);
        var approved = new WindowsAuthenticodeVerifier(() => new[] { fingerprint }).VerifyFileSignature(file);
        approved.IsTrusted.Should().BeTrue(approved.Reason);
        var unknown = new WindowsAuthenticodeVerifier(() => new[] { new string('0', 64) }).VerifyFileSignature(file);
        unknown.IsTrusted.Should().BeFalse();
        var unconfigured = new WindowsAuthenticodeVerifier().VerifyFileSignature(file);
        unconfigured.IsTrusted.Should().BeFalse();
    }
}
