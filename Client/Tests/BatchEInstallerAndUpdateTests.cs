using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.AgentSetup.Services;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.ClientAgent.Updates;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace GamingCafe.Agent.Tests;

public class BatchEInstallerAndUpdateTests
{
    [Fact]
    public void SignedUpdateVerifier_RejectsUnsignedExecutableAndHashMismatches()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-upd-ver-");
        try
        {
            var payload = Encoding.UTF8.GetBytes("MZ-fake-unsigned-installer");
            var hash = Convert.ToHexString(SHA256.HashData(payload));
            var file = Path.Combine(dir.FullName, "unsigned-setup.exe");
            File.WriteAllBytes(file, payload);

            SignedUpdateVerifier.VerifyFileSha256(file, hash).Should().BeTrue();
            SignedUpdateVerifier.VerifyFileSha256(file, new string('0', 64)).Should().BeFalse();

            // Real OS WinVerifyTrust must reject an unsigned fake file
            var verifier = new SignedUpdateVerifier();
            var (valid, msg) = verifier.VerifyDownloadedPackage(file, hash, requireSignature: true);
            valid.Should().BeFalse();
            msg.Should().Contain("Authenticode");
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void InstallerService_ExtractZipSafelyBlocksTraversalAndRejectsPfxPublicImport()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-setup-zip-");
        try
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                var evil = zip.CreateEntry(@"..\..\escape.txt");
                using var writer = new StreamWriter(evil.Open());
                writer.Write("bad");
            }
            ms.Position = 0;

            Action act = () => InstallerService.ExtractZipSafely(ms, Path.Combine(dir.FullName, "stage"));
            act.Should().Throw<IOException>().WithMessage("*traversal*");

            // Also confirm .pfx certificate files are strictly rejected by InstallerService
            using var rsa = RSA.Create(2048);
            var req = new CertificateRequest("CN=Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(10));
            var pfx = Path.Combine(dir.FullName, "secret.pfx");
            File.WriteAllBytes(pfx, cert.Export(X509ContentType.Pfx, "pw"));

            var certCheck = InstallerService.InstallPublicTrustCertificate(pfx);
            certCheck.Succeeded.Should().BeFalse();
            certCheck.Message.Should().Contain("Private key");
        }
        finally
        {
            dir.Delete(true);
        }
    }

    private sealed class PayloadHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes)
            });
    }
}
