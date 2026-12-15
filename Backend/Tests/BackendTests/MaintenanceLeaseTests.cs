using System.Text.Json;
using FluentAssertions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GamingCafe.Api.Tests;

/// <summary>
/// Maintenance requested from the dashboard always has an end. A PC whose Lock Screen never confirmed it (or whose
/// Agent was restarted) must not stay "in maintenance" forever, and a second Enter must not be sent while it is active.
/// </summary>
public class MaintenanceLeaseTests
{
    private static readonly DateTime Now = new(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void WithoutAReportedEnd_TheStandingThirtyMinuteWindowApplies()
    {
        MaintenanceLease.ResolveExpiry(null, Now).Should().Be(Now.AddMinutes(30));
        MaintenanceLease.ResolveExpiry("{\"maintenanceMode\":true}", Now).Should().Be(Now.AddMinutes(30));
        MaintenanceLease.ResolveExpiry("not json", Now).Should().Be(Now.AddMinutes(30));
        MaintenanceLease.ResolveExpiry("{\"expiresAtUtc\":42}", Now).Should().Be(Now.AddMinutes(30));
    }

    [Fact]
    public void TheEndTheAgentReported_IsUsed()
    {
        var reported = Now.AddMinutes(25);
        MaintenanceLease.ResolveExpiry(JsonSerializer.Serialize(new { expiresAtUtc = reported }), Now).Should().Be(reported);
    }

    [Fact]
    public void ADistantOrPastEnd_IsKeptWithinBounds()
    {
        MaintenanceLease.ResolveExpiry(JsonSerializer.Serialize(new { expiresAtUtc = Now.AddDays(30) }), Now).Should().Be(Now.AddHours(4));
        MaintenanceLease.ResolveExpiry(JsonSerializer.Serialize(new { expiresAtUtc = Now.AddHours(-3) }), Now).Should().Be(Now.AddMinutes(1));
    }

    [Fact]
    public async Task ConfirmedEnter_RecordsAnEnd_AndExitClearsIt()
    {
        await using var db = NewDb();
        var (device, enter, exit) = await Seed(db);
        var service = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db), db: db);
        var reportedEnd = DateTime.UtcNow.AddMinutes(20);

        (await service.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = enter.Id, DeviceId = device.Id, Status = "SUCCEEDED",
            ResultPayload = JsonSerializer.Serialize(new { maintenanceMode = true, expiresAtUtc = reportedEnd })
        })).Should().BeTrue();
        var inMaintenance = (await db.Devices.FindAsync(device.Id))!;
        inMaintenance.IsMaintenance.Should().BeTrue();
        inMaintenance.MaintenanceUntilUtc.Should().BeCloseTo(reportedEnd, TimeSpan.FromSeconds(1));

        (await service.AcknowledgeCommandAsync(new CommandAckDto { CommandId = exit.Id, DeviceId = device.Id, Status = "SUCCEEDED" })).Should().BeTrue();
        var after = (await db.Devices.FindAsync(device.Id))!;
        after.IsMaintenance.Should().BeFalse();
        after.MaintenanceUntilUtc.Should().BeNull();
    }

    [Fact]
    public async Task ConfirmedEnterWithoutAReportedEnd_StillGetsOne()
    {
        await using var db = NewDb();
        var (device, enter, _) = await Seed(db);
        var service = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db), db: db);

        await service.AcknowledgeCommandAsync(new CommandAckDto { CommandId = enter.Id, DeviceId = device.Id, Status = "SUCCEEDED" });

        (await db.Devices.FindAsync(device.Id))!.MaintenanceUntilUtc.Should().BeCloseTo(DateTime.UtcNow.AddMinutes(30), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task EnterIsRefused_WhileThePcIsAlreadyInMaintenance_ButExitIsNot()
    {
        await using var db = NewDb();
        var device = new Device
        {
            Id = Guid.NewGuid(), DeviceCode = "PC-M", DisplayName = "PC", RegistrationStatus = "APPROVED",
            IsMaintenance = true, MaintenanceUntilUtc = DateTime.UtcNow.AddMinutes(20)
        };
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        var service = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db),
            sessions: new SessionRepository(db));

        await FluentActions.Invoking(() => service.DispatchCommandAsync(device.Id, Guid.NewGuid(), CommandTypes.EnterMaintenance, "again"))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*already in maintenance*Exit maintenance*");
        (await service.DispatchCommandAsync(device.Id, Guid.NewGuid(), CommandTypes.ExitMaintenance, "done")).Should().NotBeNull();
    }

    [Fact]
    public async Task EnterIsAccepted_OnceAnEarlierMaintenanceHasEnded()
    {
        await using var db = NewDb();
        var device = new Device
        {
            Id = Guid.NewGuid(), DeviceCode = "PC-M2", DisplayName = "PC", RegistrationStatus = "APPROVED",
            IsMaintenance = true, MaintenanceUntilUtc = DateTime.UtcNow.AddMinutes(-1)
        };
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        var service = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db),
            sessions: new SessionRepository(db));

        (await service.DispatchCommandAsync(device.Id, Guid.NewGuid(), CommandTypes.EnterMaintenance, "patch")).Should().NotBeNull();
    }

    private static GamingCafeDbContext NewDb() => new(new DbContextOptionsBuilder<GamingCafeDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static async Task<(Device, DeviceCommand, DeviceCommand)> Seed(GamingCafeDbContext db)
    {
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-L", DisplayName = "PC", RegistrationStatus = RegistrationStatuses.Approved };
        DeviceCommand Make(string type) => new()
        {
            Id = Guid.NewGuid(), DeviceId = device.Id, RequestedBy = Guid.NewGuid(), CommandType = type, CommandStatus = "DISPATCHED",
            DispatchedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddMinutes(5)
        };
        var enter = Make(CommandTypes.EnterMaintenance);
        var exit = Make(CommandTypes.ExitMaintenance);
        db.Devices.Add(device);
        db.DeviceCommands.AddRange(enter, exit);
        await db.SaveChangesAsync();
        return (device, enter, exit);
    }
}
