using System.Security.Claims;
using FluentAssertions;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Controllers;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

using Xunit;

namespace GamingCafe.Api.Tests;

public class AgentHubSequenceTests
{
    [Fact]
    public async Task Heartbeats_RejectDuplicateOutOfOrderAndWrongConnection()
    {
        var deviceId = Guid.NewGuid();
        var thumbprint = new string('B', 64);
        var device = new Device { Id = deviceId, DeviceCode = "PC", RegistrationStatus = "APPROVED" };
        device.Credentials.Add(new DeviceCredential { DeviceId = deviceId, CertificateThumbprint = thumbprint, CredentialStatus = "ACTIVE" });
        var devices = new Mock<IDeviceRepository>();
        devices.Setup(x => x.GetByIdAsync(deviceId, It.IsAny<CancellationToken>())).ReturnsAsync(device);
        var commands = new Mock<ICommandRepository>();
        commands.Setup(x => x.GetPendingCommandsForDeviceAsync(deviceId, It.IsAny<CancellationToken>())).ReturnsAsync(new List<DeviceCommand>());
        var context = new Mock<HubCallerContext>();
        context.Setup(x => x.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("device_id", deviceId.ToString()), new Claim("thumbprint", thumbprint),
            new Claim("token_type", "device")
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
        var hub = new AgentHub(devices.Object, commands.Object, Mock.Of<ILogRepository>(), Mock.Of<IDeviceCommandService>(), NullLogger<AgentHub>.Instance)
        { Context = context.Object, Clients = clients.Object, Groups = groups.Object };
        await hub.OnConnectedAsync();
        var hb = new HeartbeatDto { DeviceId = deviceId, ConnectionId = "connection-one", SequenceNumber = 2 };
        hb.SequenceNumber = 0;
        (await hub.SendHeartbeat(hb)).Status.Should().Be("INVALID_SEQUENCE");
        hb.SequenceNumber = 2;
        (await hub.SendHeartbeat(hb)).Accepted.Should().BeTrue();
        (await hub.SendHeartbeat(hb)).Status.Should().Be("STALE_SEQUENCE");
        hb.SequenceNumber = 1;
        (await hub.SendHeartbeat(hb)).Accepted.Should().BeFalse();
        hb.SequenceNumber = 3;
        hb.ConnectionId = "other-connection";
        (await hub.SendHeartbeat(hb)).Accepted.Should().BeFalse();
        devices.Verify(x => x.AddHeartbeatAsync(It.IsAny<DeviceHeartbeat>(), It.IsAny<CancellationToken>()), Times.Once);
    }
}
