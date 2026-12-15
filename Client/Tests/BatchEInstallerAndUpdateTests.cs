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
    public async Task ClientUpdateCoordinator_RejectsBadDigestAndExecutesWhenVerifiedAndIdle()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-upd-coord-");
        try
        {
            var bytes = Encoding.UTF8.GetBytes("signed-installer-payload");
            var goodSha = Convert.ToHexString(SHA256.HashData(bytes));
            var badSha = new string('F', 64);

            var ipc = new Mock<ILockScreenIpcServer>();
            ipc.SetupGet(x => x.HasActiveCustomerSession).Returns(false);

            var authVerifier = new Mock<IAuthenticodeVerifier>();
            authVerifier.Setup(x => x.VerifyFileSignature(It.IsAny<string>())).Returns((true, "Trusted"));

            var launcher = new Mock<IClientUpdateLauncher>();
            launcher.Setup(x => x.ExecuteVerifiedInstallerAsync(It.IsAny<string>(), "2.1.0", It.IsAny<CancellationToken>()))
                .ReturnsAsync((true, "Applied v2.1.0"));

            var coordinator = new ClientUpdateCoordinator(
                ipc.Object,
                NullLogger<ClientUpdateCoordinator>.Instance,
                new SignedUpdateVerifier(authVerifier.Object),
                () => new HttpMessageInvoker(new PayloadHandler(bytes)),
                launcher.Object,
                dir.FullName);

            var cmd = new DeviceCommandDto
            {
                CommandId = Guid.NewGuid(),
                DeviceId = Guid.NewGuid(),
                CommandType = CommandTypes.UpdateClient,
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(5)
            };

            // Bad SHA-256 must fail cleanly and NEVER invoke launcher
            var badResult = await coordinator.CoordinateUpdateAsync(
                "2.1.0", "https://cafe.local/GCMS-Client-Setup.exe", badSha, cmd, CancellationToken.None);
            badResult.Succeeded.Should().BeFalse();
            badResult.Status.Should().Be("FAILED");
            launcher.Verify(x => x.ExecuteVerifiedInstallerAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

            // Good SHA-256 + valid Authenticode signature invokes launcher cleanly
            var goodResult = await coordinator.CoordinateUpdateAsync(
                "2.1.0", "https://cafe.local/GCMS-Client-Setup.exe", goodSha, cmd, CancellationToken.None);
            goodResult.Succeeded.Should().BeTrue();
            goodResult.Status.Should().Be("SUCCEEDED");
            launcher.Verify(x => x.ExecuteVerifiedInstallerAsync(It.IsAny<string>(), "2.1.0", It.IsAny<CancellationToken>()), Times.Once);
            ipc.Verify(x => x.BroadcastMessageAsync("UPDATE_STATUS", It.IsAny<object?>()), Times.AtLeast(2));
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
