using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GamingCafe.Api.Tests;

/// <summary>The server hosts update packages, validates them, and refuses an update a gaming PC would refuse.</summary>
public sealed class ClientUpdateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gcms-update-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private ClientUpdateCatalog Catalog(params (string Key, string? Value)[] extra)
    {
        var values = new Dictionary<string, string?> { ["ClientUpdates:Directory"] = _root };
        foreach (var (key, value) in extra) values[key] = value;
        return new ClientUpdateCatalog(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), NullLogger<ClientUpdateCatalog>.Instance);
    }

    private static string SamplePackage() => typeof(ClientUpdateTests).Assembly.Location; // a Windows program with a version, unsigned

    private static MemoryStream Bytes(byte[] data) => new(data);

    [Fact]
    public async Task AnUnsignedPackage_IsStoredWithItsRealHashAndVersion_ButIsNotEligible()
    {
        var catalog = Catalog();
        var bytes = await File.ReadAllBytesAsync(SamplePackage());

        var package = await catalog.SaveAsync(Bytes(bytes), "owner", default);

        package.Sha256.Should().Be(Convert.ToHexString(SHA256.HashData(bytes)));
        package.SizeBytes.Should().Be(bytes.Length);
        package.Version.Should().MatchRegex(@"^\d+\.\d+\.\d+\.\d+$");
        package.Signed.Should().BeFalse();
        package.Eligible.Should().BeFalse();
        package.Blocker.Should().Contain("not code-signed");
        (await catalog.ListAsync(default)).Should().ContainSingle(p => p.Version == package.Version);
        File.Exists(catalog.FilePathOf(package.Version)).Should().BeTrue();
    }

    [Fact]
    public async Task ASignedPackage_IsEligibleOnlyWhenItsPublisherIsApproved()
    {
        var signedProgram = @"C:\Program Files\dotnet\dotnet.exe";
        if (!File.Exists(signedProgram)) return;
        var bytes = await File.ReadAllBytesAsync(signedProgram);

        var unapproved = await Catalog().SaveAsync(Bytes(bytes), null, default);
        if (!unapproved.Signed) return; // this machine's dotnet host carries no embedded signature
        unapproved.Eligible.Should().BeFalse();
        unapproved.Blocker.Should().Contain("not in this server's approved signer list");

        var approvedCatalog = Catalog(("ClientUpdates:ApprovedSignerSha256:0", unapproved.SignerSha256));
        (await approvedCatalog.GetAsync(unapproved.Version, default))!.Eligible.Should().BeTrue();
        // A different publisher's pin never approves it.
        var other = Catalog(("ClientUpdates:ApprovedSignerSha256:0", new string('A', 64)));
        (await other.GetAsync(unapproved.Version, default))!.Eligible.Should().BeFalse();
    }

    [Fact]
    public async Task NotAProgram_Empty_OrVersionless_IsRefused()
    {
        var catalog = Catalog();
        await FluentActions.Invoking(() => catalog.SaveAsync(Bytes([]), null, default)).Should().ThrowAsync<ArgumentException>().WithMessage("*empty*");
        await FluentActions.Invoking(() => catalog.SaveAsync(Bytes(new byte[4096]), null, default)).Should().ThrowAsync<ArgumentException>().WithMessage("*not a Windows program*");
        var textLooksLikeProgram = new byte[4096]; textLooksLikeProgram[0] = (byte)'M'; textLooksLikeProgram[1] = (byte)'Z';
        await FluentActions.Invoking(() => catalog.SaveAsync(Bytes(textLooksLikeProgram), null, default)).Should().ThrowAsync<ArgumentException>();
        Directory.EnumerateFiles(Path.Combine(_root, "incoming")).Should().BeEmpty("a refused upload leaves no temporary file behind");
        (await catalog.ListAsync(default)).Should().BeEmpty();
    }

    [Fact]
    public async Task AReleasedVersion_CannotBeReplaced()
    {
        var catalog = Catalog();
        var bytes = await File.ReadAllBytesAsync(SamplePackage());
        await catalog.SaveAsync(Bytes(bytes), null, default);

        await FluentActions.Invoking(() => catalog.SaveAsync(Bytes(bytes), null, default))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*already on the server*");
    }

    [Theory]
    [InlineData("../1.0.0.1")]
    [InlineData("1.0.0")]
    [InlineData("1.0.0.1\\..\\x")]
    [InlineData("abc")]
    public async Task OnlyAFourPartVersionNamesAPackage(string version)
    {
        var catalog = Catalog();
        (await catalog.GetAsync(version, default)).Should().BeNull();
        catalog.FilePathOf(version).Should().BeNull();
        (await catalog.DeleteAsync(version, default)).Should().BeFalse();
    }

    [Fact]
    public void TheDownloadAddress_ComesFromTheServersOwnConfiguration()
    {
        Catalog(("LanTls:Host", "cafe-server"), ("LanTls:Port", "5022")).DownloadUrl("1.0.2.14")
            .Should().Be("https://cafe-server:5022/api/client-updates/packages/1.0.2.14/download");
        Catalog(("ClientUpdates:PublicBaseUrl", "https://10.0.0.5:5022")).DownloadUrl("1.0.2.14")
            .Should().StartWith("https://10.0.0.5:5022/api/client-updates/packages/");
        FluentActions.Invoking(() => Catalog().DownloadUrl("1.0.2.14")).Should().Throw<InvalidOperationException>().WithMessage("*not configured*");
        FluentActions.Invoking(() => Catalog(("ClientUpdates:PublicBaseUrl", "https://localhost:5022")).DownloadUrl("1.0.2.14"))
            .Should().Throw<InvalidOperationException>().WithMessage("*localhost*");
        FluentActions.Invoking(() => Catalog(("ClientUpdates:PublicBaseUrl", "http://10.0.0.5:5022")).DownloadUrl("1.0.2.14"))
            .Should().Throw<InvalidOperationException>();
    }

    // ---- Dispatch: the server decides what is sent ----

    private sealed class FakeCatalog(params ClientUpdatePackage[] packages) : IClientUpdateCatalog
    {
        public long MaximumPackageBytes => 1;
        public Task<IReadOnlyList<ClientUpdatePackage>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<ClientUpdatePackage>>(packages);
        public Task<ClientUpdatePackage?> GetAsync(string version, CancellationToken ct) => Task.FromResult(packages.FirstOrDefault(p => p.Version == version));
        public Task<ClientUpdatePackage> SaveAsync(Stream content, string? uploadedBy, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(string version, CancellationToken ct) => throw new NotSupportedException();
        public string? FilePathOf(string version) => null;
        public string DownloadUrl(string version) => $"https://cafe:5022/api/client-updates/packages/{version}/download";
    }

    private static ClientUpdatePackage Package(string version, bool signed = true, bool approved = true) =>
        new(version, "GamingCafe.ClientSetup.exe", new string('B', 64), 1000, signed, signed ? new string('C', 64) : null, null, approved, DateTime.UtcNow, "owner");

    private static async Task<(DeviceCommandService, GamingCafeDbContext, Guid)> Station(string? agentVersion, params ClientUpdatePackage[] packages)
    {
        var db = new GamingCafeDbContext(new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-U", DisplayName = "PC", RegistrationStatus = "APPROVED", AgentVersion = agentVersion };
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        var service = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db),
            sessions: new SessionRepository(db), updates: new FakeCatalog(packages));
        return (service, db, device.Id);
    }

    private static string Choose(string version, string? extra = null) =>
        JsonSerializer.Serialize(new Dictionary<string, string?> { ["packageVersion"] = version, ["packageUrl"] = extra });

    [Fact]
    public async Task AnUpdateIsBuiltFromTheStoredPackage_NotFromTheRequest()
    {
        var (service, db, id) = await Station("1.0.2.12", Package("1.0.2.14"));
        await using var _ = db;

        // Even if a caller supplies its own address and hash, only the server's values are sent.
        var command = await service.DispatchCommandAsync(id, Guid.NewGuid(), CommandTypes.UpdateClient, "Rollout", 300,
            payloadJson: "{\"packageVersion\":\"1.0.2.14\",\"packageUrl\":\"https://evil.example/x.exe\",\"sha256\":\"" + new string('0', 64) + "\"}");

        using var payload = JsonDocument.Parse(command!.PayloadJson!);
        payload.RootElement.GetProperty("version").GetString().Should().Be("1.0.2.14");
        payload.RootElement.GetProperty("packageUrl").GetString().Should().Be("https://cafe:5022/api/client-updates/packages/1.0.2.14/download");
        payload.RootElement.GetProperty("sha256").GetString().Should().Be(new string('B', 64));
        (command.ExpiresAt - command.RequestedAt).TotalSeconds.Should().BeGreaterThanOrEqualTo(DeviceCommandService.ClientUpdateMinimumExpirySeconds,
            "a download and install outlasts the usual five-minute deadline");
    }

    [Fact]
    public async Task TypedDownloadAddressesAreNotAccepted()
    {
        var (service, db, id) = await Station("1.0.2.12", Package("1.0.2.14"));
        await using var _ = db;
        const string legacy = "{\"version\":\"1.0.2.14\",\"packageUrl\":\"https://cafe:5022/updates/x.exe\",\"sha256\":\"AA\"}";

        await FluentActions.Invoking(() => service.DispatchCommandAsync(id, Guid.NewGuid(), CommandTypes.UpdateClient, "x", 300, payloadJson: legacy))
            .Should().ThrowAsync<ArgumentException>().WithMessage("*Choose an update package*");
        await FluentActions.Invoking(() => service.DispatchCommandAsync(id, Guid.NewGuid(), CommandTypes.UpdateClient, "x", 300, payloadJson: null))
            .Should().ThrowAsync<ArgumentException>().WithMessage("*Choose an update package*");
        (await db.DeviceCommands.CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData("1.0.2.12", "1.0.2.99", "not on this server")]
    [InlineData("1.0.2.14", "1.0.2.14", "already runs")]
    [InlineData("1.0.2.15", "1.0.2.14", "Downgrades are not sent remotely")]
    public async Task AnUpdateThatCannotApply_IsRefusedBeforeItIsSent(string installed, string chosen, string message)
    {
        var (service, db, id) = await Station(installed, Package("1.0.2.14"));
        await using var _ = db;

        await FluentActions.Invoking(() => service.DispatchCommandAsync(id, Guid.NewGuid(), CommandTypes.UpdateClient, "x", 300, payloadJson: Choose(chosen)))
            .Should().ThrowAsync<Exception>().WithMessage($"*{message}*");
        (await db.DeviceCommands.CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(false, false, "not code-signed")]
    [InlineData(true, false, "approved signer list")]
    public async Task AnUnsignedOrUnapprovedPackage_NamesTheBlocker(bool signed, bool approved, string message)
    {
        var (service, db, id) = await Station("1.0.2.12", Package("1.0.2.14", signed, approved));
        await using var _ = db;

        await FluentActions.Invoking(() => service.DispatchCommandAsync(id, Guid.NewGuid(), CommandTypes.UpdateClient, "x", 300, payloadJson: Choose("1.0.2.14")))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage($"*cannot be sent*{message}*");
        (await db.DeviceCommands.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task NoUpdatesAreSent_WhenTheServerHasNoPackageStore()
    {
        var db = new GamingCafeDbContext(new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        await using var _ = db;
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-N", DisplayName = "PC", RegistrationStatus = "APPROVED", AgentVersion = "1.0.2.12" };
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        var service = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db), sessions: new SessionRepository(db));

        await FluentActions.Invoking(() => service.DispatchCommandAsync(device.Id, Guid.NewGuid(), CommandTypes.UpdateClient, "x", 300, payloadJson: Choose("1.0.2.14")))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*not set up*");
    }
}
