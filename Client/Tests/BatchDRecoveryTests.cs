using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.LockScreen.Services;
using Xunit;

namespace GamingCafe.Agent.Tests;

public class BatchDRecoveryTests
{
    [Fact]
    public void RecoveryCenterService_UpdateServerEndpointPreservesIdentityAndValidatesInput()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-rec-ep-");
        try
        {
            var configPath = Path.Combine(dir.FullName, "agent_config.json");
            var identityPath = Path.Combine(dir.FullName, "identity.bin");
            var existingDeviceId = Guid.NewGuid();
            File.WriteAllText(configPath, JsonSerializer.Serialize(new
            {
                ServerHost = "192.168.1.10",
                ServerPort = 5022,
                UseHttps = true,
                BackendDeviceId = existingDeviceId,
                DisplayName = "PC-04"
            }));
            var identityBytes = Encoding.UTF8.GetBytes("protected-identity-blob");
            File.WriteAllBytes(identityPath, identityBytes);

            var svc = new RecoveryCenterService(dir.FullName);

            svc.UpdateServerEndpoint("invalid host with spaces", 5022).Succeeded.Should().BeFalse();
            svc.UpdateServerEndpoint("192.168.29.56", 0).Succeeded.Should().BeFalse();

            var ok = svc.UpdateServerEndpoint("192.168.29.56", 5443);
            ok.Succeeded.Should().BeTrue();

            var reloaded = svc.LoadConfigSummary();
            reloaded.ServerHost.Should().Be("192.168.29.56");
            reloaded.ServerPort.Should().Be(5443);
            reloaded.UseHttps.Should().BeTrue();
            reloaded.BackendDeviceId.Should().Be(existingDeviceId);
            reloaded.DisplayName.Should().Be("PC-04");
            File.ReadAllBytes(identityPath).Should().Equal(identityBytes);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void RecoveryCenterService_RejectsPrivateKeyPfxAndAcceptsPublicCer()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-rec-cert-");
        try
        {
            using var rsa = RSA.Create(2048);
            var req = new CertificateRequest("CN=GCMS-Test-CA", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

            var cerPath = Path.Combine(dir.FullName, "server-trust.cer");
            var pfxPath = Path.Combine(dir.FullName, "server-secret.pfx");
            File.WriteAllBytes(cerPath, cert.Export(X509ContentType.Cert));
            File.WriteAllBytes(pfxPath, cert.Export(X509ContentType.Pfx, "pass"));

            var publicCheck = RecoveryCenterService.ValidatePublicCertificateFile(cerPath);
            publicCheck.IsValid.Should().BeTrue();
            publicCheck.Thumbprint.Should().Be(cert.Thumbprint);

            var pfxCheck = RecoveryCenterService.ValidatePublicCertificateFile(pfxPath);
            pfxCheck.IsValid.Should().BeFalse();
            pfxCheck.ErrorMessage.Should().Contain("Private key");
            RecoveryCenterService.InstallPublicTrustCertificate(cerPath, new string('0', 64), true).Succeeded.Should().BeFalse();
            RecoveryCenterService.InstallPublicTrustCertificate(cerPath, cert.GetCertHashString(HashAlgorithmName.SHA256), false).Succeeded.Should().BeFalse();
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void RecoveryCenterService_ScanForGameExecutablesExcludesInstallersAndSystemTools()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-rec-games-");
        try
        {
            var gameFolder = Directory.CreateDirectory(Path.Combine(dir.FullName, "Valorant"));
            var uninstExe = Path.Combine(gameFolder.FullName, "unins000.exe");
            var gameExe = Path.Combine(gameFolder.FullName, "VALORANT-Win64-Shipping.exe");
            var agentExe = Path.Combine(gameFolder.FullName, "GamingCafe.ClientAgent.exe");
            File.WriteAllBytes(uninstExe, [1, 2]);
            File.WriteAllBytes(gameExe, [1, 2]);
            File.WriteAllBytes(agentExe, [1, 2]);

            var results = RecoveryCenterService.ScanForGameExecutables([dir.FullName]);
            results.Should().ContainSingle(r => r.ExecutablePath.Equals(gameExe, StringComparison.OrdinalIgnoreCase) && r.Title == "Valorant");
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void RecoveryCenterService_BackupAndResetEnrollmentVerifiesChecksumsAndPreservesBackup()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-rec-reset-");
        try
        {
            var configPath = Path.Combine(dir.FullName, "agent_config.json");
            var identityPath = Path.Combine(dir.FullName, "identity.bin");
            File.WriteAllText(configPath, "{\"ServerHost\":\"127.0.0.1\",\"ServerPort\":5022,\"BackendDeviceId\":\"" + Guid.NewGuid() + "\"}");
            var rawId = Encoding.UTF8.GetBytes("test-protected-identity");
            File.WriteAllBytes(identityPath, rawId);

            var svc = new RecoveryCenterService(dir.FullName);
            var res = svc.BackupAndResetEnrollment();

            res.Succeeded.Should().BeTrue();
            res.BackupDirectory.Should().NotBeNullOrWhiteSpace();
            File.Exists(identityPath).Should().BeFalse();
            File.ReadAllBytes(Path.Combine(res.BackupDirectory!, "identity.bin")).Should().Equal(rawId);
            svc.LoadConfigSummary().BackendDeviceId.Should().BeNull();
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void RecoveryCenterService_ExportDiagnosticBundleExcludesSecretsAndRedactsLogs()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-rec-diag-");
        try
        {
            var logsDir = Directory.CreateDirectory(Path.Combine(dir.FullName, "logs"));
            File.WriteAllText(Path.Combine(dir.FullName, "agent_config.json"), "{\"ServerHost\":\"192.168.1.50\",\"ServerPort\":5022}");
            File.WriteAllText(Path.Combine(dir.FullName, "identity.bin"), "SECRET-IDENTITY-BLOB");
            File.WriteAllText(Path.Combine(dir.FullName, "server.pfx"), "SECRET-PRIVATE-KEY");
            File.WriteAllLines(Path.Combine(logsDir.FullName, "agent.log"),
            [
                "Info: Agent heartbeat accepted",
                "Authorization: Bearer top-secret-jwt-token"
            ]);

            var zipPath = Path.Combine(dir.FullName, "bundle.zip");
            var svc = new RecoveryCenterService(dir.FullName);
            var res = svc.ExportDiagnosticBundle(zipPath);

            res.Succeeded.Should().BeTrue();
            using var archive = ZipFile.OpenRead(zipPath);
            archive.Entries.Should().Contain(e => e.Name == "diagnostics-summary.json");
            archive.Entries.Should().NotContain(e => e.Name == "identity.bin" || e.Name.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase));

            var logEntry = archive.GetEntry("agent.log");
            logEntry.Should().NotBeNull();
            using var reader = new StreamReader(logEntry!.Open());
            var logContent = reader.ReadToEnd();
            logContent.Should().Contain("Agent heartbeat accepted");
            logContent.Should().NotContain("top-secret-jwt-token");
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public async Task RecoveryCenterService_TestServerConnectionReportsHttpStatusCleanly()
    {
        var handler = new StubHandler(HttpStatusCode.OK);
        var result = await RecoveryCenterService.TestServerConnectionAsync(
            "127.0.0.1",
            5022,
            _ => new HttpMessageInvoker(handler));

        result.Succeeded.Should().BeTrue();
        result.StatusCode.Should().Be(200);
        handler.RequestUri!.AbsolutePath.Should().Be("/api/health/ready");
    }

    [Fact]
    public async Task RecoveryCenterService_EndpointChangeRequiresSuccessfulConnectionAndPreservesIdentity()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-verified-endpoint-");
        try
        {
            var config = Path.Combine(dir.FullName, "agent_config.json");
            var identity = Guid.NewGuid();
            var original = JsonSerializer.Serialize(new { ServerHost = "old.example", ServerPort = 5022, UseHttps = true, BackendDeviceId = identity });
            File.WriteAllText(config, original);
            var service = new RecoveryCenterService(dir.FullName);
            var failed = await service.UpdateServerEndpointVerifiedAsync("new.example", 5022,
                (_, _) => Task.FromResult(new ConnectionTestResult(false, "TLS failed", null, null, null, null, 0)));
            failed.Succeeded.Should().BeFalse();
            File.ReadAllText(config).Should().Be(original);
            var ok = await service.UpdateServerEndpointVerifiedAsync("new.example", 5022,
                (_, _) => Task.FromResult(new ConnectionTestResult(true, "Ready", 200, null, null, null, 1)));
            ok.Succeeded.Should().BeTrue();
            service.LoadConfigSummary().BackendDeviceId.Should().Be(identity);
            service.LoadConfigSummary().ServerHost.Should().Be("new.example");
        }
        finally { dir.Delete(true); }
    }

    private sealed class StubHandler(HttpStatusCode statusCode) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(statusCode));
        }
    }
}
