using System.Security.Claims;
using FluentAssertions;
using GamingCafe.Api.Controllers;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GamingCafe.Api.Tests;

public class BatchBCommandLifecycleTests
{
    private static GamingCafeDbContext CreateDatabase() => new(
        new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static (DeviceCommandService Service, GamingCafeDbContext Db, Guid DeviceId, Guid AdminId) CreateFixture()
    {
        var db = CreateDatabase();
        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        db.Devices.Add(new Device
        {
            Id = deviceId,
            DeviceCode = "PC-BATCHB-01",
            DisplayName = "Batch B PC",
            RegistrationStatus = RegistrationStatuses.Approved
        });
        db.SaveChanges();

        var service = new DeviceCommandService(
            new CommandRepository(db),
            new DeviceRepository(db),
            new LogRepository(db),
            sessions: new SessionRepository(db));
        return (service, db, deviceId, adminId);
    }

    [Fact]
    public async Task DispatchCommandAsync_NormalizesWakeOnLanToWake()
    {
        var (service, db, deviceId, adminId) = CreateFixture();
        await using var _ = db;

        var cmd = await service.DispatchCommandAsync(deviceId, adminId, CommandTypes.WakeOnLan, "Operator wake");

        cmd.Should().NotBeNull();
        cmd!.CommandType.Should().Be(CommandTypes.Wake);
    }

    [Fact]
    public async Task DispatchCommandAsync_PlayerMessageRequiresNonEmptyMessageAndForwardsJson()
    {
        var (service, db, deviceId, adminId) = CreateFixture();
        await using var _ = db;

        await FluentActions.Invoking(() =>
            service.DispatchCommandAsync(deviceId, adminId, CommandTypes.PlayerMessage, null))
            .Should().ThrowAsync<ArgumentException>();

        var cmd = await service.DispatchCommandAsync(
            deviceId, adminId, CommandTypes.PlayerMessage, null, payloadJson: "{\"message\":\"5 mins left\"}");

        cmd.Should().NotBeNull();
        cmd!.PayloadJson.Should().Be("{\"message\":\"5 mins left\"}");

        var reasonFallbackCmd = await service.DispatchCommandAsync(
            deviceId, adminId, CommandTypes.PlayerMessage, "Counter greeting");

        reasonFallbackCmd.Should().NotBeNull();
        reasonFallbackCmd!.PayloadJson.Should().Contain("Counter greeting");
    }

    [Theory]
    [InlineData(SessionStatuses.Active)]
    [InlineData(SessionStatuses.Paused)]
    [InlineData(SessionStatuses.Created)]
    [InlineData("ENTER_MAINTENANCE", SessionStatuses.Active)]
    public async Task DispatchCommandAsync_BlocksMaintenanceAndUpdateDuringActiveOrReservedSessions(
        string sessionStatusOrCommand, string? maybeSessionStatus = null)
    {
        var commandType = maybeSessionStatus == null ? CommandTypes.UpdateClient : sessionStatusOrCommand;
        var sessionStatus = maybeSessionStatus ?? sessionStatusOrCommand;

        var (service, db, deviceId, adminId) = CreateFixture();
        await using var _ = db;

        db.GamingSessions.Add(new GamingSession
        {
            Id = Guid.NewGuid(),
            DeviceId = deviceId,
            SessionStatus = sessionStatus,
            CustomerName = "Active Gamer"
        });
        await db.SaveChangesAsync();

        await FluentActions.Invoking(() =>
            service.DispatchCommandAsync(deviceId, adminId, commandType, "Blocked by session"))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task DispatchCommandAsync_And_BulkDispatch_SupportAllBatchBCommandsWithPayloads()
    {
        var (service, db, deviceId, adminId) = CreateFixture();
        await using var _ = db;

        var controller = new BulkDeviceCommandsController(service)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new(ClaimTypes.NameIdentifier, adminId.ToString())], "test"))
                }
            }
        };

        var commands = new (string Type, string? Reason, string? Payload)[]
        {
            (CommandTypes.EnterMaintenance, "Patch window", null),
            (CommandTypes.ExitMaintenance, "Patch complete", null),
            (CommandTypes.RefreshConfiguration, "Sync catalog", null),
            (CommandTypes.CloseApprovedApplication, null, "{\"title\":\"Counter-Strike 2\"}"),
            (CommandTypes.UpdateClient, "Upgrade", "{\"version\":\"1.2.0\",\"packageUrl\":\"https://cafe.local/setup.exe\",\"sha256\":\"" + new string('A', 64) + "\"}"),
            (CommandTypes.PlayerMessage, null, "{\"message\":\"Tournament starts soon\"}"),
            (CommandTypes.WakeOnLan, "Wake batch", null)
        };

        foreach (var (type, reason, payload) in commands)
        {
            var action = Assert.IsType<OkObjectResult>(await controller.DispatchBulk(
                new([deviceId], type, reason, 300, payload)));
            var results = Assert.IsAssignableFrom<IReadOnlyList<BulkDeviceCommandsController.BulkDispatchResult>>(action.Value);
            results.Should().ContainSingle();
            results[0].CommandId.Should().NotBeNull();
        }

        var stored = await db.DeviceCommands.OrderBy(c => c.RequestedAt).ToListAsync();
        stored.Should().HaveCount(commands.Length);
        stored.Select(c => c.CommandType).Should().Contain(CommandTypes.Wake);
        stored.Should().Contain(c => c.CommandType == CommandTypes.CloseApprovedApplication && c.PayloadJson == "{\"title\":\"Counter-Strike 2\"}");
    }
}
