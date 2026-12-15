using FluentAssertions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GamingCafe.Api.Tests;

/// <summary>While a command that changes what the PC is doing is in progress, conflicting commands are refused.</summary>
public class CommandConflictTests
{
    [Theory]
    [InlineData("RESTART", "SCHEDULED", "LAUNCH_GAME")]
    [InlineData("SHUTDOWN", "DISPATCHED", "UPDATE_CLIENT")]
    [InlineData("UPDATE_CLIENT", "ACKNOWLEDGED", "RESTART")]
    [InlineData("ENTER_MAINTENANCE", "DISPATCHED", "EXIT_MAINTENANCE")]
    [InlineData("SHUTDOWN", "SCHEDULED", "CLOSE_APPROVED_APPLICATION")]
    public async Task AConflictingCommand_IsRefused(string running, string status, string next)
    {
        var (service, db, deviceId) = await StationWithAsync(running, status);
        await using var _ = db;

        await FluentActions.Invoking(() => service.DispatchCommandAsync(deviceId, Guid.NewGuid(), next, "Counter request"))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage($"*{running}*already pending*{next}*");
    }

    [Theory]
    [InlineData("RESTART", "SCHEDULED", "GET_STATUS")]
    [InlineData("UPDATE_CLIENT", "DISPATCHED", "LOCK")]
    [InlineData("SHUTDOWN", "SCHEDULED", "PLAYER_MESSAGE")]
    [InlineData("RESTART", "SUCCEEDED", "LAUNCH_GAME")]
    [InlineData("ENTER_MAINTENANCE", "SCHEDULED", "EXIT_MAINTENANCE")] // a maintenance lease, not a command in flight
    [InlineData("LOCK", "DISPATCHED", "RESTART")]
    [InlineData("ENTER_MAINTENANCE", "PENDING", "EXIT_MAINTENANCE")] // queued for an offline PC, not running
    public async Task ASafeOrFollowUpCommand_IsAccepted(string earlier, string status, string next)
    {
        var (service, db, deviceId) = await StationWithAsync(earlier, status);
        await using var _ = db;

        var command = await service.DispatchCommandAsync(deviceId, Guid.NewGuid(), next, "Counter request");

        command!.CommandType.Should().Be(next);
    }

    [Fact]
    public async Task AnExpiredCommand_NoLongerBlocks()
    {
        var (service, db, deviceId) = await StationWithAsync("RESTART", "DISPATCHED", expiresIn: TimeSpan.FromSeconds(-1));
        await using var _ = db;

        (await service.DispatchCommandAsync(deviceId, Guid.NewGuid(), CommandTypes.Unlock, null)).Should().NotBeNull();
    }

    private static async Task<(DeviceCommandService, GamingCafeDbContext, Guid)> StationWithAsync(
        string commandType, string status, TimeSpan? expiresIn = null)
    {
        var db = new GamingCafeDbContext(new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-CONFLICT", DisplayName = "PC", RegistrationStatus = "APPROVED" };
        db.Devices.Add(device);
        var now = DateTime.UtcNow;
        db.DeviceCommands.Add(new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = device.Id, RequestedBy = Guid.NewGuid(), CommandType = commandType,
            CommandStatus = status, RequestedAt = now.AddSeconds(-30), ExpiresAt = now.Add(expiresIn ?? TimeSpan.FromMinutes(5))
        });
        await db.SaveChangesAsync();
        var service = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db),
            sessions: new SessionRepository(db));
        return (service, db, device.Id);
    }
}
