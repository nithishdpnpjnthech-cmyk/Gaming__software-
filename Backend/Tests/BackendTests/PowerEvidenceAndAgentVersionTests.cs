using System.Security.Claims;
using FluentAssertions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace GamingCafe.Api.Tests;

/// <summary>A power command is confirmed by evidence that the PC restarted, not by the Agent reconnecting.</summary>
public class PowerEvidenceAndAgentVersionTests
{
    [Theory]
    [InlineData("RESTART")]
    [InlineData("SHUTDOWN")]
    public async Task Reconnecting_WithoutHavingRestarted_DoesNotConfirmAPowerCommand(string commandType)
    {
        await using var station = await Station.CreateAsync(commandType, "SCHEDULED");

        await station.Hub.OnConnectedAsync();
        await station.HeartbeatAsync(uptimeSeconds: 6 * 3600);

        (await station.CommandAsync()).CommandStatus.Should().Be("SCHEDULED");
    }

    [Theory]
    [InlineData("RESTART", "SCHEDULED")]
    [InlineData("SHUTDOWN", "SCHEDULED")]
    [InlineData("RESTART", "UNKNOWN")]
    public async Task ABootAfterTheCommandWasSent_ConfirmsIt(string commandType, string status)
    {
        await using var station = await Station.CreateAsync(commandType, status);

        await station.Hub.OnConnectedAsync();
        await station.HeartbeatAsync(uptimeSeconds: 20);

        var command = await station.CommandAsync();
        command.CommandStatus.Should().Be("SUCCEEDED");
        command.ResultPayload.Should().Contain("bootedAtUtc");
        (await station.Db.DeviceCommandLogs.CountAsync(l => l.CommandId == command.Id && l.EventType == "SUCCEEDED")).Should().Be(1);
    }

    [Fact]
    public async Task ABootLongAfterTheCommandExpired_DoesNotConfirmIt()
    {
        await using var station = await Station.CreateAsync("SHUTDOWN", "UNKNOWN", sentAgo: TimeSpan.FromHours(10));

        await station.Hub.OnConnectedAsync();
        await station.HeartbeatAsync(uptimeSeconds: 30);

        (await station.CommandAsync()).CommandStatus.Should().Be("UNKNOWN");
    }

    [Fact]
    public async Task ASleepRequest_IsReleasedOnReconnectWithoutClaimingSuccess()
    {
        await using var station = await Station.CreateAsync("SLEEP", "UNKNOWN");

        await station.Hub.OnConnectedAsync();

        var command = await station.CommandAsync();
        command.CommandStatus.Should().Be("UNKNOWN");
        command.ExpiresAt.Should().BeOnOrBefore(DateTime.UtcNow, "the awake station can take a new session");
    }

    [Fact]
    public async Task Heartbeat_UpdatesTheAgentVersionShownForTheDevice()
    {
        await using var station = await Station.CreateAsync("RESTART", "SUCCEEDED");

        await station.Hub.OnConnectedAsync();
        await station.HeartbeatAsync(uptimeSeconds: 100_000, agentVersion: "1.0.2.13");

        (await station.Db.Devices.AsNoTracking().SingleAsync()).AgentVersion.Should().Be("1.0.2.13");
    }

    private sealed class Station : IAsyncDisposable
    {
        public required GamingCafeDbContext Db { get; init; }
        public required AgentHub Hub { get; init; }
        public required Guid DeviceId { get; init; }
        private Guid _commandId;

        public static async Task<Station> CreateAsync(string commandType, string status, TimeSpan? sentAgo = null)
        {
            var db = new GamingCafeDbContext(new DbContextOptionsBuilder<GamingCafeDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
            var deviceId = Guid.NewGuid();
            var thumbprint = new string('E', 64);
            var device = new Device { Id = deviceId, DeviceCode = "PC-PWR", DisplayName = "PC", RegistrationStatus = "APPROVED", AgentVersion = "1.0.0.0" };
            device.Status = new DeviceStatus { DeviceId = deviceId };
            device.Credentials.Add(new DeviceCredential { DeviceId = deviceId, CertificateThumbprint = thumbprint, CredentialStatus = "ACTIVE" });
            db.Devices.Add(device);
            var sent = DateTime.UtcNow - (sentAgo ?? TimeSpan.FromSeconds(60));
            var command = new DeviceCommand
            {
                Id = Guid.NewGuid(), DeviceId = deviceId, RequestedBy = Guid.NewGuid(), CommandType = commandType,
                CommandStatus = status, RequestedAt = sent, DispatchedAt = sent, ExpiresAt = sent.AddSeconds(300)
            };
            db.DeviceCommands.Add(command);
            await db.SaveChangesAsync();

            var devices = new Mock<IDeviceRepository>();
            devices.Setup(x => x.GetByIdAsync(deviceId, It.IsAny<CancellationToken>())).ReturnsAsync(device);
            devices.Setup(x => x.HasActiveCredentialAsync(deviceId, thumbprint, It.IsAny<CancellationToken>())).ReturnsAsync(true);
            var commands = new Mock<ICommandRepository>();
            commands.Setup(x => x.GetPendingCommandsForDeviceAsync(deviceId, It.IsAny<CancellationToken>())).ReturnsAsync(new List<DeviceCommand>());
            var context = new Mock<HubCallerContext>();
            context.Setup(x => x.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim("device_id", deviceId.ToString()), new Claim("thumbprint", thumbprint), new Claim("token_type", "device"),
                new Claim(ClaimTypes.Role, "Device")
            }, "test")));
            context.Setup(x => x.ConnectionId).Returns("connection-one");
            context.Setup(x => x.Items).Returns(new Dictionary<object, object?>());
            context.Setup(x => x.Features).Returns(new FeatureCollection());
            var proxy = new Mock<IClientProxy>();
            proxy.Setup(x => x.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            var clients = new Mock<IHubCallerClients>();
            clients.Setup(x => x.Group(It.IsAny<string>())).Returns(proxy.Object);
            var groups = new Mock<IGroupManager>();
            groups.Setup(x => x.AddToGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            var hub = new AgentHub(devices.Object, commands.Object, Mock.Of<ILogRepository>(), Mock.Of<IDeviceCommandService>(),
                NullLogger<AgentHub>.Instance, db: db)
            { Context = context.Object, Clients = clients.Object, Groups = groups.Object };
            return new Station { Db = db, Hub = hub, DeviceId = deviceId, _commandId = command.Id };
        }

        private int _sequence;

        public async Task HeartbeatAsync(long uptimeSeconds, string agentVersion = "1.0.0.0")
        {
            var reply = await Hub.SendHeartbeat(new HeartbeatDto
            {
                DeviceId = DeviceId, ConnectionId = "connection-one", SequenceNumber = ++_sequence,
                UptimeSeconds = uptimeSeconds, AgentVersion = agentVersion
            });
            reply.Status.Should().Be("ACCEPTED");
        }

        public Task<DeviceCommand> CommandAsync() => Db.DeviceCommands.AsNoTracking().SingleAsync(c => c.Id == _commandId);

        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }
}
