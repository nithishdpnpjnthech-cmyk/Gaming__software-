using System.Security.Claims;
using FluentAssertions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace GamingCafe.Api.Tests;

/// <summary>A PC may report how far its remote update has got, but only for its own unresolved update command.</summary>
public class CommandProgressHubTests
{
    private sealed record Fixture(AgentHub Hub, GamingCafeDbContext Db, Guid DeviceId, Mock<IClientProxy> Proxy);

    private static Fixture Create()
    {
        var deviceId = Guid.NewGuid();
        var thumbprint = new string('C', 64);
        var device = new Device { Id = deviceId, DeviceCode = "PC-P", RegistrationStatus = "APPROVED" };
        device.Credentials.Add(new DeviceCredential { DeviceId = deviceId, CertificateThumbprint = thumbprint, CredentialStatus = "ACTIVE" });
        var devices = new Mock<IDeviceRepository>();
        devices.Setup(x => x.GetByIdAsync(deviceId, It.IsAny<CancellationToken>())).ReturnsAsync(device);
        var db = new GamingCafeDbContext(new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var context = new Mock<HubCallerContext>();
        context.Setup(x => x.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("device_id", deviceId.ToString()), new Claim("thumbprint", thumbprint), new Claim("token_type", "device"),
        }, "test")));
        context.Setup(x => x.ConnectionId).Returns("connection-one");
        context.Setup(x => x.Items).Returns(new Dictionary<object, object?>());
        context.Setup(x => x.Features).Returns(new FeatureCollection());
        context.Setup(x => x.ConnectionAborted).Returns(CancellationToken.None);
        var proxy = new Mock<IClientProxy>();
        proxy.Setup(x => x.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var clients = new Mock<IHubCallerClients>();
        clients.Setup(x => x.Group(It.IsAny<string>())).Returns(proxy.Object);
        var hub = new AgentHub(devices.Object, Mock.Of<ICommandRepository>(), Mock.Of<ILogRepository>(), Mock.Of<IDeviceCommandService>(),
            NullLogger<AgentHub>.Instance, db: db) { Context = context.Object, Clients = clients.Object };
        return new Fixture(hub, db, deviceId, proxy);
    }

    private static async Task<Guid> AddCommandAsync(GamingCafeDbContext db, Guid deviceId, string type, string status)
    {
        var command = new DeviceCommand { DeviceId = deviceId, CommandType = type, CommandStatus = status, ExpiresAt = DateTime.UtcNow.AddMinutes(25) };
        db.DeviceCommands.Add(command);
        await db.SaveChangesAsync();
        return command.Id;
    }

    [Fact]
    public async Task Progress_ForOwnUnresolvedUpdate_IsRecordedAndSentToAdmins()
    {
        var f = Create();
        var id = await AddCommandAsync(f.Db, f.DeviceId, "UPDATE_CLIENT", "ACKNOWLEDGED");

        await f.Hub.ReportCommandProgress(id, "downloading", "Downloading 1.0.2.14.");

        var log = await f.Db.DeviceCommandLogs.SingleAsync(l => l.CommandId == id);
        log.EventType.Should().Be("EXECUTING");
        log.Details.Should().StartWith("DOWNLOADING");
        f.Proxy.Verify(x => x.SendCoreAsync("CommandProgress", It.IsAny<object?[]>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        (await f.Db.DeviceCommands.SingleAsync(c => c.Id == id)).CommandStatus.Should().Be("ACKNOWLEDGED", "progress never completes a command");
    }

    [Theory]
    [InlineData("NOT_A_PHASE")]
    [InlineData("")]
    public async Task Progress_WithUnknownPhase_IsIgnored(string phase)
    {
        var f = Create();
        var id = await AddCommandAsync(f.Db, f.DeviceId, "UPDATE_CLIENT", "ACKNOWLEDGED");
        await f.Hub.ReportCommandProgress(id, phase, "free text");
        (await f.Db.DeviceCommandLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Progress_ForAnotherDevicesCommand_IsIgnored()
    {
        var f = Create();
        var id = await AddCommandAsync(f.Db, Guid.NewGuid(), "UPDATE_CLIENT", "ACKNOWLEDGED");
        await f.Hub.ReportCommandProgress(id, "DOWNLOADING", null);
        (await f.Db.DeviceCommandLogs.CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData("UPDATE_CLIENT", "SUCCEEDED")]
    [InlineData("UPDATE_CLIENT", "UNKNOWN")]
    [InlineData("UPDATE_CLIENT", "EXPIRED")]
    [InlineData("LOCK", "ACKNOWLEDGED")]
    public async Task Progress_ForResolvedOrOtherCommands_IsIgnored(string type, string status)
    {
        var f = Create();
        var id = await AddCommandAsync(f.Db, f.DeviceId, type, status);
        await f.Hub.ReportCommandProgress(id, "COMPLETED", "done");
        (await f.Db.DeviceCommandLogs.CountAsync()).Should().Be(0);
    }
}
