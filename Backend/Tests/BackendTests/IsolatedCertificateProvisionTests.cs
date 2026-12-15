using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GamingCafe.Api.Tests;

public class IsolatedCertificateProvisionTests
{
    [Fact]
    public async Task ConflictingExportRollsBackOwnedFilesAndPreservesOtherFiles()
    {
        var root = Directory.CreateTempSubdirectory("gcms-cert-rollback-");
        try
        {
            var certs = Path.Combine(root.FullName, "certs");
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LanTls:StoreLocation"] = "CurrentUser", ["LanTls:ExportDirectory"] = certs
            }).Build();
            var environment = new Mock<IHostEnvironment>();
            environment.SetupGet(x => x.ContentRootPath).Returns(root.FullName);
            environment.SetupGet(x => x.EnvironmentName).Returns("Development");
            var removed = false;
            var otherFile = Path.Combine(certs, "gcms-lan-server.cer");
            var service = new LanCertificateService(config, environment.Object, NullLogger<LanCertificateService>.Instance)
            {
                PersistCertificate = (_, leaf, _) =>
                {
                    // Simulate a different actor creating the destination after the initial check.
                    File.WriteAllText(otherFile, "preserve me");
                    var pfx = leaf.Export(X509ContentType.Pfx);
                    try { return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.EphemeralKeySet); }
                    finally { CryptographicOperations.ZeroMemory(pfx); }
                },
                RemoveCertificate = (_, _, _) => removed = true
            };
            await Assert.ThrowsAsync<IOException>(() => service.ProvisionOrRotateAsync(
                new LanTlsProvisionRequestDto { Host = "localhost", Port = 5443 }));
            Assert.True(removed);
            Assert.False(File.Exists(Path.Combine(certs, "gcms-lan-root.cer")));
            Assert.False(File.Exists(Path.Combine(root.FullName, "appsettings.LanTls.json")));
            Assert.Equal("preserve me", await File.ReadAllTextAsync(otherFile));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task ProvisionExportsOnlyPublicTrustAndRefusesReplacementWithoutTouchingWindowsStores()
    {
        var root = Directory.CreateTempSubdirectory("gcms-cert-isolated-");
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LanTls:StoreLocation"] = "CurrentUser",
                ["LanTls:ExportDirectory"] = Path.Combine(root.FullName, "certs")
            }).Build();
            var environment = new Mock<IHostEnvironment>();
            environment.SetupGet(x => x.ContentRootPath).Returns(root.FullName);
            environment.SetupGet(x => x.EnvironmentName).Returns("Development");
            var service = new LanCertificateService(config, environment.Object, NullLogger<LanCertificateService>.Instance)
            {
                PersistCertificate = (_, leaf, _) =>
                {
                    var pfx = leaf.Export(X509ContentType.Pfx);
                    try { return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.EphemeralKeySet); }
                    finally { CryptographicOperations.ZeroMemory(pfx); }
                }
            };
            var request = new LanTlsProvisionRequestDto { Host = "localhost", IpAddresses = ["127.0.0.1"], Port = 5443, ValidityDays = 365 };
            var result = await service.ProvisionOrRotateAsync(request);
            Assert.True(result.Status.ChainValid, result.Status.ValidationError);
            Assert.False(result.Status.SystemTrustValid);
            Assert.Contains("does not yet trust", result.Status.ValidationError);
            Assert.Contains("localhost", result.Status.DnsSanNames);
            Assert.Contains("127.0.0.1", result.Status.IpSanAddresses);
            Assert.True(result.RestartRequired);
            var publicBytes = service.ReadPublicTrustCertificateBytes(out var name);
            Assert.Equal("gcms-lan-root.cer", name);
            Assert.NotNull(publicBytes);
            using var publicRoot = X509CertificateLoader.LoadCertificate(publicBytes);
            Assert.False(publicRoot.HasPrivateKey);
            var binding = await File.ReadAllTextAsync(Path.Combine(root.FullName, "appsettings.LanTls.json"));
            Assert.Contains(result.Status.Thumbprint!, binding);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ProvisionOrRotateAsync(request));
            Assert.Contains("Rotation requires", error.Message);
            Assert.Equal(binding, await File.ReadAllTextAsync(Path.Combine(root.FullName, "appsettings.LanTls.json")));
        }
        finally { root.Delete(true); }
    }
}
