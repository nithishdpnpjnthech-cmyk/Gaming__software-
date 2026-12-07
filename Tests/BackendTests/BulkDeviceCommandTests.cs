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
