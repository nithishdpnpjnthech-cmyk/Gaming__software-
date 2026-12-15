using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.ClientAgent;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.Security;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Moq;
using Xunit;

namespace GamingCafe.Agent.Tests;

/// <summary>
/// Endpoint migration (server IP/hostname/port change) must keep the device identity and approval, and the isolated
/// development Agent must never act on the developer's PC or share the installed Agent's state.
/// </summary>
public sealed class EndpointMigrationAndDevInstanceTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("gcms-endpoint-");
    public void Dispose() { try { _dir.Delete(true); } catch (IOException) { } }

    private static Task<int> Trusted(string url, CancellationToken ct) => Task.FromResult(EndpointMigration.Migrated);

    private async Task<(Guid DeviceId, Guid LocalId, string Config)> EnrollAsync(string oldUrl)
    {
        var identity = new DeviceIdentityManager(_dir.FullName);
        await identity.InitializeAsync(allowNewIdentity: true);
        var deviceId = Guid.NewGuid();
        await identity.SaveBackendRegistrationAsync(deviceId, oldUrl);
        var config = Path.Combine(_dir.FullName, "agent_config.json");
        var uri = new Uri(oldUrl);
        File.WriteAllText(config, new JsonObject
        {
            ["ServerHost"] = uri.Host, ["ServerPort"] = uri.Port, ["UseHttps"] = true, ["DisplayName"] = "PC-07",
            ["BackendDeviceId"] = deviceId.ToString(), ["HeartbeatIntervalSeconds"] = 5,
        }.ToJsonString());
        return (deviceId, identity.Identity.LocalDeviceId, config);
    }

    [Theory]
    [InlineData("cafe-server:5022", "https://cafe-server:5022")]
    [InlineData("https://172.20.10.3:5022", "https://172.20.10.3:5022")]
    [InlineData("https://cafe-server", "https://cafe-server")]
    [InlineData(" https://CAFE-server:5022/ ", "https://cafe-server:5022")]
    public void Endpoints_AreNormalizedLikeTheAgentServerUrl(string input, string expected)
    {
        EndpointMigration.NormalizeEndpoint(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("http://cafe-server:5022")]
    [InlineData("https://user:pw@cafe-server:5022")]
    [InlineData("https://cafe-server:5022/api")]
    [InlineData("https://cafe-server:5022/?x=1")]
    [InlineData("")]
    public void UnsafeOrNonHttpsEndpoints_AreRejected(string input)
    {
        EndpointMigration.NormalizeEndpoint(input).Should().BeNull();
    }

    [Fact]
    public async Task Migration_KeepsTheDeviceIdentity_AndUpdatesIdentityAndConfigurationTogether()
    {
        var (deviceId, localId, configPath) = await EnrollAsync("https://192.168.29.98:5022");
        using var output = new StringWriter(); using var error = new StringWriter();

        var exit = await EndpointMigration.MigrateAsync(_dir.FullName, new DeviceIdentityManager(_dir.FullName),
            "https://172.20.10.3:5022", Trusted, output, error);

        exit.Should().Be(EndpointMigration.Migrated, error.ToString());
        var reloaded = new DeviceIdentityManager(_dir.FullName);
        await reloaded.InitializeAsync(allowNewIdentity: false);
        reloaded.Identity.BackendDeviceId.Should().Be(deviceId, "the same registered device continues");
        reloaded.Identity.LocalDeviceId.Should().Be(localId);
        reloaded.Identity.BackendServerUrl.Should().Be("https://172.20.10.3:5022");
        var config = JsonNode.Parse(File.ReadAllText(configPath))!.AsObject();
        config["ServerHost"]!.GetValue<string>().Should().Be("172.20.10.3");
        config["ServerPort"]!.GetValue<int>().Should().Be(5022);
        config["DisplayName"]!.GetValue<string>().Should().Be("PC-07", "unrelated settings are preserved");
        config["BackendDeviceId"]!.GetValue<string>().Should().Be(deviceId.ToString());
        // The Agent compares these two; they must now agree or it would refuse to start its connection.
        new GamingCafe.ClientAgent.Configuration.AgentConfig { ServerHost = "172.20.10.3", ServerPort = 5022 }.ServerBaseUrl
            .Should().Be(reloaded.Identity.BackendServerUrl);
    }

    [Theory]
    [InlineData(EndpointMigration.CertificateNotTrusted)]
    [InlineData(EndpointMigration.ServerUnavailable)]
    public async Task AFailedVerification_ChangesNothing(int verification)
    {
        var (_, _, configPath) = await EnrollAsync("https://192.168.29.98:5022");
        var before = File.ReadAllText(configPath);
        using var output = new StringWriter(); using var error = new StringWriter();

        var exit = await EndpointMigration.MigrateAsync(_dir.FullName, new DeviceIdentityManager(_dir.FullName),
            "https://172.20.10.3:5022", (_, _) => Task.FromResult(verification), output, error);

        exit.Should().Be(verification);
        File.ReadAllText(configPath).Should().Be(before);
        var identity = new DeviceIdentityManager(_dir.FullName);
        await identity.InitializeAsync(allowNewIdentity: false);
        identity.Identity.BackendServerUrl.Should().Be("https://192.168.29.98:5022");
    }

    [Fact]
    public async Task AnUnregisteredPc_IsSentToSetupInsteadOfMigrated()
    {
        File.WriteAllText(Path.Combine(_dir.FullName, "agent_config.json"), "{\"ServerHost\":\"old\",\"ServerPort\":5022,\"UseHttps\":true,\"BackendDeviceId\":null}");
        using var output = new StringWriter(); using var error = new StringWriter();
        var exit = await EndpointMigration.MigrateAsync(_dir.FullName, new DeviceIdentityManager(_dir.FullName), "https://new:5022", Trusted, output, error);
        exit.Should().Be(EndpointMigration.NotRegistered);
        error.ToString().Should().Contain("ClientSetup");
    }

    [Fact]
    public void TheCommandLine_AcceptsExactlyOneValueForTheValueSwitches()
    {
        AgentCommandLine.Parse(["--set-endpoint", "https://cafe-server:5022"]).Should()
            .Be(new AgentCommandLine.Decision(AgentCommandLine.Kind.Administrative, "--set-endpoint", "https://cafe-server:5022"));
        AgentCommandLine.Parse(["--dev-instance", @"C:\dev\agent"]).Kind.Should().Be(AgentCommandLine.Kind.DevInstance);
        AgentCommandLine.Parse(["--set-endpoint"]).Kind.Should().Be(AgentCommandLine.Kind.Unknown);
        AgentCommandLine.Parse(["--dev-instance", "a", "b"]).Kind.Should().Be(AgentCommandLine.Kind.Unknown);
    }

    [Fact]
    public void TheDevelopmentInstance_NeverUsesTheInstalledAgentsLocationsOrPipe()
    {
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        FluentActions.Invoking(() => DevelopmentInstance.ValidateDirectory(Path.Combine(programData, "GamingCafe")))
            .Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => DevelopmentInstance.ValidateDirectory("relative\\dir")).Should().Throw<ArgumentException>();
        var dir = DevelopmentInstance.ValidateDirectory(Path.Combine(_dir.FullName, "dev-agent"));
        DevelopmentInstance.PipeName(dir).Should().StartWith("GamingCafe_IPC_Dev_").And.NotBe("GamingCafe_IPC");
        DevelopmentInstance.PipeName(dir).Should().NotBe(DevelopmentInstance.PipeName(_dir.FullName), "each directory has its own pipe");
    }

    [Theory]
    [InlineData("SHUTDOWN")]
    [InlineData("RESTART")]
    [InlineData("SLEEP")]
    [InlineData("HIBERNATE")]
    [InlineData("UPDATE_CLIENT")]
    [InlineData("CLOSE_APPROVED_APPLICATION")]
    [InlineData("WAKE_ON_LAN")]
    public async Task TheDevelopmentInstance_RefusesPowerUpdateAndProcessCommands(string type)
    {
        var inner = new Mock<ICommandExecutor>(MockBehavior.Strict);
        var ack = await new DevelopmentCommandExecutor(inner.Object).ExecuteCommandAsync(new DeviceCommandDto
        { CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(), CommandType = type, ExpiresAtUtc = DateTime.UtcNow.AddMinutes(1) });
        ack.Status.Should().Be("UNSUPPORTED");
        ack.ErrorMessage.Should().Contain("development Agent");
        inner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TheDevelopmentInstance_PassesHarmlessCommandsThrough()
    {
        var inner = new Mock<ICommandExecutor>();
        inner.Setup(x => x.ExecuteCommandAsync(It.IsAny<DeviceCommandDto>())).ReturnsAsync(new CommandAckDto { Status = "SUCCEEDED" });
        (await new DevelopmentCommandExecutor(inner.Object).ExecuteCommandAsync(new DeviceCommandDto { CommandType = CommandTypes.GetStatus }))
            .Status.Should().Be("SUCCEEDED");
        new DevelopmentCommandExecutor(inner.Object).GetPowerCapabilities().Should().Be(new PowerCapabilities(false, false));
    }

    [Fact]
    public async Task TheBuiltAgent_DevInstanceWithoutConfiguration_ExitsWithoutStartingAHost()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "GamingCafe.ClientAgent.exe");
        using var process = Process.Start(new ProcessStartInfo(exe) { ArgumentList = { "--dev-instance", Path.Combine(_dir.FullName, "empty") },
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var stderr = process.StandardError.ReadToEndAsync();
        _ = process.StandardOutput.ReadToEndAsync();
        process.WaitForExit(30_000).Should().BeTrue();
        process.ExitCode.Should().Be(2);
        (await stderr).Should().Contain("agent_config.json");
        File.Exists(Path.Combine(_dir.FullName, "empty", "identity.bin")).Should().BeFalse("nothing is created before the configuration exists");
    }
}
