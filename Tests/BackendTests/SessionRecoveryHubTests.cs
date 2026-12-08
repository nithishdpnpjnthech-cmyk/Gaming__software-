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

namespace GamingCafe.Api.Tests;

public class SessionRecoveryHubTests
{
    [Fact]
    public async Task OrderedRecovery_DistinguishesDatabaseOutageFromUnauthorizedDevice()
    {
        var id = Guid.NewGuid();
        var thumb = new string('A', 64);
        var devices = new Mock<IDeviceRepository>();
        devices.Setup(x => x.GetByIdAsync(id, It.IsAny<CancellationToken>())).ThrowsAsync(new Npgsql.NpgsqlException("test database unavailable"));
        var context = new Mock<HubCallerContext>();
        context.Setup(x => x.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(new[]
            { new Claim("device_id", id.ToString()), new Claim("thumbprint", thumb) }, "test")));
        var hub = new AgentHub(devices.Object, Mock.Of<ICommandRepository>(), Mock.Of<ILogRepository>(),
            Mock.Of<IDeviceCommandService>(), NullLogger<AgentHub>.Instance) { Context = context.Object };
        var unavailable = await hub.GetOrderedSessionSnapshot();
        unavailable.DeviceId.Should().Be(id);
        unavailable.TemporarilyUnavailable.Should().BeTrue();
        unavailable.Session.Should().BeNull();
        devices.Setup(x => x.GetByIdAsync(id, It.IsAny<CancellationToken>())).ReturnsAsync((Device?)null);
        await FluentActions.Invoking(() => hub.GetOrderedSessionSnapshot()).Should().ThrowAsync<HubException>();
    }
    [Fact]
    public async Task HttpAcknowledgement_RejectsRevokedDeviceEvenWithExistingToken()
    {
        var id = Guid.NewGuid();
        var thumb = new string('D', 64);
        var device = new Device { Id = id, RegistrationStatus = "REVOKED" };
        device.Credentials.Add(new DeviceCredential { DeviceId = id, CertificateThumbprint = thumb, CredentialStatus = "ACTIVE" });
        var devices = new Mock<IDeviceRepository>();
        devices.Setup(x => x.GetByIdAsync(id, It.IsAny<CancellationToken>())).ReturnsAsync(device);
        var commands = new Mock<IDeviceCommandService>();
        var controller = new DeviceCommandsController(commands.Object, devices.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.Role, "Device"), new Claim("device_id", id.ToString()), new Claim("thumbprint", thumb)
            }, "test")) } }
        };
        var result = await controller.Acknowledge(new CommandAckDto { DeviceId = id, CommandId = Guid.NewGuid(), Status = "SUCCEEDED" });
        result.Should().BeOfType<ForbidResult>();
        commands.Verify(x => x.AcknowledgeCommandAsync(It.IsAny<CommandAckDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CommandReplay_OnlyQueriesAndSendsForAuthenticatedDevice()
    {
        var id = Guid.NewGuid();
        var thumbprint = new string('C', 64);
        var device = new Device { Id = id, RegistrationStatus = "APPROVED" };
        device.Credentials.Add(new DeviceCredential { DeviceId = id, CertificateThumbprint = thumbprint, CredentialStatus = "ACTIVE" });
        var devices = new Mock<IDeviceRepository>();
        devices.Setup(x => x.GetByIdAsync(id, It.IsAny<CancellationToken>())).ReturnsAsync(device);
        var commands = new Mock<ICommandRepository>();
        var command = new DeviceCommand { Id = Guid.NewGuid(), DeviceId = id, CommandType = "LOCK", ExpiresAt = DateTime.UtcNow.AddMinutes(1) };
        commands.Setup(x => x.GetUnresolvedCommandsForDeviceAsync(id, It.IsAny<CancellationToken>())).ReturnsAsync(new List<DeviceCommand> { command });
        commands.Setup(x => x.MarkDispatchedAsync(command, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var context = new Mock<HubCallerContext>();
        context.Setup(x => x.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("device_id", id.ToString()), new Claim("thumbprint", thumbprint) }, "test")));
        var proxy = new Mock<ISingleClientProxy>();
        proxy.Setup(x => x.SendCoreAsync("ReceiveCommand", It.IsAny<object?[]>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var clients = new Mock<IHubCallerClients>();
        clients.Setup(x => x.Caller).Returns(proxy.Object);
        var hub = new AgentHub(devices.Object, commands.Object, Mock.Of<ILogRepository>(), Mock.Of<IDeviceCommandService>(),
            NullLogger<AgentHub>.Instance, new DeviceConnectionTracker(), new AgentConnections())
        { Context = context.Object, Clients = clients.Object };
        await hub.ReplayOutstandingCommands();
        commands.Verify(x => x.GetUnresolvedCommandsForDeviceAsync(id, It.IsAny<CancellationToken>()), Times.Once);
        commands.Verify(x => x.MarkDispatchedAsync(command, It.IsAny<CancellationToken>()), Times.Once);
        proxy.Verify(x => x.SendCoreAsync("ReceiveCommand", It.Is<object?[]>(args => args.Length == 1 && ((DeviceCommandDto)args[0]!).DeviceId == id), It.IsAny<CancellationToken>()), Times.Once);
        device.RegistrationStatus = "REVOKED";
        await FluentActions.Invoking(() => hub.ReplayOutstandingCommands()).Should().ThrowAsync<HubException>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConnectionInitialization_GatesReadinessAndHeartbeatHandling(bool initializationFails)
    {
        var deviceId = Guid.NewGuid();
        var thumbprint = new string('B', 64);
        var device = new Device { Id = deviceId, DeviceCode = "PC", RegistrationStatus = "APPROVED" };
        device.Credentials.Add(new DeviceCredential { DeviceId = deviceId, CertificateThumbprint = thumbprint, CredentialStatus = "ACTIVE" });
        var devices = new Mock<IDeviceRepository>();
        devices.Setup(x => x.GetByIdAsync(deviceId, It.IsAny<CancellationToken>())).ReturnsAsync(device);
        devices.Setup(x => x.HasActiveCredentialAsync(deviceId, thumbprint, It.IsAny<CancellationToken>())).ReturnsAsync(true);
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
        var groupInitializationEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowGroupInitialization = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        groups.Setup(x => x.AddToGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                groupInitializationEntered.TrySetResult();
                return allowGroupInitialization.Task;
            });
        var connections = new DeviceConnectionTracker();
        var agentConnections = new AgentConnections();
        var hub = new AgentHub(devices.Object, commands.Object, Mock.Of<ILogRepository>(), Mock.Of<IDeviceCommandService>(),
            NullLogger<AgentHub>.Instance, connections, agentConnections)
        { Context = context.Object, Clients = clients.Object, Groups = groups.Object };
        var initialize = hub.OnConnectedAsync();
        try
        {
            await groupInitializationEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            connections.GetConnectionIds(deviceId).Should().BeEmpty();
        }
        finally
        {
            if (initializationFails)
                allowGroupInitialization.TrySetException(new InvalidOperationException("Group initialization failed."));
            else
                allowGroupInitialization.TrySetResult();
        }
        if (initializationFails)
        {
            await FluentActions.Awaiting(() => initialize).Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("Group initialization failed.");
            connections.GetConnectionIds(deviceId).Should().BeEmpty();
            agentConnections.Find(deviceId).Should().BeNull();
            return;
        }
        await initialize;
        connections.GetConnectionIds(deviceId).Should().Equal("connection-one");
        agentConnections.Find(deviceId).Should().Be("connection-one");
        var hb = new HeartbeatDto { DeviceId = deviceId, ConnectionId = "connection-one", SequenceNumber = 2 };
        (await hub.SendHeartbeat(hb)).Accepted.Should().BeTrue();
        (await hub.SendHeartbeat(hb)).Status.Should().Be("STALE_SEQUENCE");
        hb.SequenceNumber = 1;
        (await hub.SendHeartbeat(hb)).Accepted.Should().BeFalse();
        hb.SequenceNumber = 3;
        hb.ConnectionId = "other-connection";
        (await hub.SendHeartbeat(hb)).Accepted.Should().BeFalse();
        devices.Verify(x => x.AddHeartbeatAsync(It.IsAny<DeviceHeartbeat>(), It.IsAny<CancellationToken>()), Times.Once);
        await hub.OnDisconnectedAsync(null);
        connections.GetConnectionIds(deviceId).Should().BeEmpty();
        agentConnections.Find(deviceId).Should().BeNull();
        devices.Verify(x => x.AddConnectionLogAsync(
            It.Is<DeviceConnectionLog>(log => log.DeviceId == deviceId && log.EventType == "DISCONNECTED"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Recovery_UsesAuthenticatedApprovedDeviceAndRejectsRevocation()
    {
        var deviceId = Guid.NewGuid();
        var thumbprint = new string('A', 64);
        var device = new Device { Id = deviceId, RegistrationStatus = "APPROVED" };
        device.Credentials.Add(new DeviceCredential { DeviceId = deviceId, CertificateThumbprint = thumbprint, CredentialStatus = "ACTIVE" });
        var devices = new Mock<IDeviceRepository>();
        devices.Setup(x => x.GetByIdAsync(deviceId, It.IsAny<CancellationToken>())).ReturnsAsync(device);
        var sessions = new Mock<IGamingSessionService>();
        sessions.Setup(x => x.GetActiveSessionForDeviceAsync(deviceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GamingSessionDto { Id = Guid.NewGuid(), DeviceId = deviceId, CustomerName = "Player", SessionStatus = "ACTIVE", RemainingSeconds = 120 });
        using var provider = new ServiceCollection().AddSingleton(sessions.Object).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        var httpFeature = new Mock<IHttpContextFeature>();
        httpFeature.Setup(x => x.HttpContext).Returns(http);
        var features = new FeatureCollection();
        features.Set(httpFeature.Object);
        var context = new Mock<HubCallerContext>();
        context.Setup(x => x.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("device_id", deviceId.ToString()), new Claim("thumbprint", thumbprint)
        }, "test")));
        context.Setup(x => x.Features).Returns(features);
        var hub = new AgentHub(devices.Object, Mock.Of<ICommandRepository>(), Mock.Of<ILogRepository>(),
            Mock.Of<IDeviceCommandService>(), NullLogger<AgentHub>.Instance, new DeviceConnectionTracker(), new AgentConnections())
        { Context = context.Object };

        var result = await hub.GetCurrentSession();
        result.Should().NotBeNull();
        result!.DeviceId.Should().Be(deviceId);
        result.RemainingSeconds.Should().Be(120);
        sessions.Verify(x => x.GetActiveSessionForDeviceAsync(deviceId, It.IsAny<CancellationToken>()), Times.Once);

        device.RegistrationStatus = "REVOKED";
        await FluentActions.Invoking(() => hub.GetCurrentSession()).Should().ThrowAsync<HubException>();
        sessions.Verify(x => x.GetActiveSessionForDeviceAsync(deviceId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Heartbeat_RejectsExpiredCredentialAndAbortsConnection()
    {
        var deviceId = Guid.NewGuid();
        var thumbprint = new string('E', 64);
        var device = new Device { Id = deviceId, DeviceCode = "PC-EXPIRED", RegistrationStatus = "APPROVED" };
        device.Credentials.Add(new DeviceCredential
        {
            DeviceId = deviceId, CertificateThumbprint = thumbprint, CredentialStatus = "ACTIVE",
            ExpiresAt = DateTime.UtcNow.AddSeconds(-1)
        });
        var devices = new Mock<IDeviceRepository>();
        devices.Setup(x => x.GetByIdAsync(deviceId, It.IsAny<CancellationToken>())).ReturnsAsync(device);
        var context = new Mock<HubCallerContext>();
        context.Setup(x => x.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("device_id", deviceId.ToString()), new Claim("thumbprint", thumbprint), new Claim("token_type", "device")
        }, "test")));
        context.Setup(x => x.ConnectionId).Returns("expired-connection");
        context.Setup(x => x.Items).Returns(new Dictionary<object, object?>());
        context.Setup(x => x.Features).Returns(new FeatureCollection());
        var hub = new AgentHub(devices.Object, Mock.Of<ICommandRepository>(), Mock.Of<ILogRepository>(),
            Mock.Of<IDeviceCommandService>(), NullLogger<AgentHub>.Instance, new DeviceConnectionTracker(), new AgentConnections())
        { Context = context.Object };

        var reply = await hub.SendHeartbeat(new HeartbeatDto
        {
            DeviceId = deviceId, ConnectionId = "expired-connection", SequenceNumber = 1
        });

        reply.Status.Should().Be("UNAUTHORIZED");
        context.Verify(x => x.Abort(), Times.Once);
    }
}
