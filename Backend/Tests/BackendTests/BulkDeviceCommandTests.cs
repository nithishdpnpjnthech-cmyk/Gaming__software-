using System.Security.Claims;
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

public class BulkDeviceCommandTests
{
    [Fact]
    public async Task DispatchBulk_WithAnIncompleteCommand_ReportsTheReasonInsteadOfAServerError()
    {
        using var db = CreateDatabase();
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-009", DisplayName = "Station", RegistrationStatus = RegistrationStatuses.Approved };
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        var controller = CreateController(db, Guid.NewGuid());

        var action = Assert.IsType<OkObjectResult>(await controller.DispatchBulk(new([device.Id], CommandTypes.PlayerMessage, null)));

        var result = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<BulkDeviceCommandsController.BulkDispatchResult>>(action.Value));
        Assert.Null(result.CommandId);
        Assert.Contains("message", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DispatchBulk_ReportsEachDistinctTargetAndPersistsDispatchAndAudit()
    {
        using var db = CreateDatabase();
        var approved = new Device
        {
            Id = Guid.NewGuid(),
            DeviceCode = "PC-001",
            DisplayName = "Station 01",
            RegistrationStatus = RegistrationStatuses.Approved
        };
        db.Devices.Add(approved);
        await db.SaveChangesAsync();

        var admin = Guid.NewGuid();
        var unavailable = Guid.NewGuid();
        var controller = CreateController(db, admin);

        var action = Assert.IsType<OkObjectResult>(await controller.DispatchBulk(
            new([approved.Id, unavailable, approved.Id], CommandTypes.GetStatus, "Bulk check")));
        var results = Assert.IsAssignableFrom<IReadOnlyList<BulkDeviceCommandsController.BulkDispatchResult>>(action.Value);

        Assert.Equal(2, results.Count);
        var command = Assert.Single(db.DeviceCommands);
        Assert.Equal(admin, command.RequestedBy);
        Assert.Equal(new(approved.Id, command.Id, "PENDING", "Device offline; command is queued until the agent reconnects.") { ExpiresAt = command.ExpiresAt }, results[0]);
        Assert.Equal(unavailable, results[1].DeviceId);
        Assert.Null(results[1].CommandId);
        Assert.Null(results[1].ExpiresAt);
        Assert.NotNull(results[1].Message);
        Assert.Single(db.DeviceCommandLogs);
        Assert.Single(db.AuditLogs);
    }

    [Fact]
    public async Task DispatchBulk_RejectsInvalidBatchBeforeDispatch()
    {
        using var db = CreateDatabase();
        var controller = CreateController(db, Guid.NewGuid());

        Assert.IsType<BadRequestObjectResult>(await controller.DispatchBulk(
            new([], CommandTypes.GetStatus, null)));
        Assert.IsType<BadRequestObjectResult>(await controller.DispatchBulk(
            new([Guid.NewGuid()], CommandTypes.GetStatus, null, 0)));
        Assert.IsType<BadRequestObjectResult>(await controller.DispatchBulk(
            new([Guid.NewGuid()], "UNKNOWN", null)));
        Assert.Empty(db.DeviceCommands);
    }

    [Fact]
    public async Task SingleDeviceCommandsController_ReturnsNotFoundForMissingDevice_ForbidWithoutUserId_AndConflictForSessionOrActivePowerReservation()
    {
        using var db = CreateDatabase();
        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        db.Devices.Add(new Device
        {
            Id = deviceId,
            DeviceCode = "PC-A02-CTL",
            DisplayName = "Controller Check",
            RegistrationStatus = RegistrationStatuses.Approved
        });
        await db.SaveChangesAsync();

        var cmdRepo = new CommandRepository(db);
        var deviceRepo = new DeviceRepository(db);
        var logRepo = new LogRepository(db);
        var sessionRepo = new SessionRepository(db);
        var service = new DeviceCommandService(cmdRepo, deviceRepo, logRepo, sessions: sessionRepo);

        var anonController = new DeviceCommandsController(service, deviceRepo)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        Assert.IsType<ForbidResult>(await anonController.DispatchCommand(new(deviceId, CommandTypes.GetStatus, null)));

        var controller = new DeviceCommandsController(service, deviceRepo)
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

        Assert.IsType<NotFoundObjectResult>(await controller.GetCommands(Guid.NewGuid()));
        Assert.IsType<NotFoundObjectResult>(await controller.DispatchCommand(new(Guid.NewGuid(), CommandTypes.GetStatus, null)));

        Assert.IsType<OkObjectResult>(await controller.DispatchCommand(new(deviceId, CommandTypes.Restart, "Planned restart")));
        Assert.IsType<ConflictObjectResult>(await controller.DispatchCommand(new(deviceId, CommandTypes.Shutdown, "Duplicate power")));

        db.DeviceCommands.RemoveRange(db.DeviceCommands);
        db.GamingSessions.Add(new GamingSession
        {
            Id = Guid.NewGuid(),
            DeviceId = deviceId,
            SessionStatus = SessionStatuses.Active,
            CustomerName = "Player"
        });
        await db.SaveChangesAsync();
        Assert.IsType<ConflictObjectResult>(await controller.DispatchCommand(new(deviceId, CommandTypes.Restart, "During active session")));
    }

    private static GamingCafeDbContext CreateDatabase() => new(
        new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static BulkDeviceCommandsController CreateController(GamingCafeDbContext db, Guid admin)
    {
        var service = new DeviceCommandService(
            new CommandRepository(db), new DeviceRepository(db), new LogRepository(db));
        return new BulkDeviceCommandsController(service)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new(ClaimTypes.NameIdentifier, admin.ToString())], "test"))
                }
            }
        };
    }
}
