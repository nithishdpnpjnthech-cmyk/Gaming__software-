using System.Security.Claims;
using FluentAssertions;
using GamingCafe.Api.Controllers;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GamingCafe.Api.Tests;

public class BatchEMaintenanceLeaseTests
{
    private static GamingCafeDbContext CreateDatabase() => new(
        new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static (DevicesController Controller, DeviceService Service, SessionRepository Sessions, GamingCafeDbContext Db, Guid DeviceId, Guid AdminId) CreateFixture()
    {
        var db = CreateDatabase();
        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        db.Devices.Add(new Device
        {
            Id = deviceId,
            DeviceCode = "PC-LEASE-01",
            DisplayName = "Lease PC 01",
            RegistrationStatus = RegistrationStatuses.Approved
        });
        db.SaveChanges();

        var deviceRepo = new DeviceRepository(db);
        var logRepo = new LogRepository(db);
        var service = new DeviceService(deviceRepo, logRepo, db);
        var controller = new DevicesController(service, db)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new(ClaimTypes.NameIdentifier, adminId.ToString()), new(ClaimTypes.Role, "ADMIN")], "test"))
                }
            }
        };
        return (controller, service, new SessionRepository(db), db, deviceId, adminId);
    }

    [Theory]
    [InlineData("SCHEDULED", "RESTART")]
    [InlineData("SUCCEEDED", null)]
    public async Task DeviceList_SaysWhichPowerCommandIsHoldingAPc(string status, string? expected)
    {
        var (controller, _, _, db, deviceId, adminId) = CreateFixture();
        var now = DateTime.UtcNow;
        db.DeviceCommands.Add(new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, RequestedBy = adminId, CommandType = "RESTART", CommandStatus = status,
            RequestedAt = now, ExpiresAt = now.AddMinutes(5)
        });
        await db.SaveChangesAsync();

        var response = Assert.IsType<OkObjectResult>(await controller.GetAll(null));

        var listed = System.Text.Json.JsonSerializer.SerializeToElement(response.Value)[0];
        Assert.Equal(expected, listed.GetProperty("HeldByCommand").GetString());
    }

    // An administrator lock outlives session creation, so the dashboard has to be able to say so.
    [Theory]
    [InlineData("LOCK SUCCEEDED", true)]
    [InlineData("LOCK FAILED delivered", true)] // the agent stores the lock before the screen confirms it
    [InlineData("LOCK FAILED", false)]
    [InlineData("LOCK SUCCEEDED, UNLOCK FAILED delivered", true)]
    [InlineData("LOCK SUCCEEDED, UNLOCK SUCCEEDED", false)]
    [InlineData("LOCK SUCCEEDED, ENTER_MAINTENANCE SCHEDULED", false)]
    [InlineData("LOCK SUCCEEDED completion", false)] // the automatic lock at session end is not an administrator lock
    public async Task DeviceList_SaysWhetherAnAdministratorLockIsStillInForce(string history, bool expected)
    {
        var (controller, _, _, db, deviceId, adminId) = CreateFixture();
        var requested = DateTime.UtcNow.AddHours(-2);
        foreach (var entry in history.Split(", "))
        {
            var parts = entry.Split(' ');
            requested = requested.AddMinutes(1);
            db.DeviceCommands.Add(new DeviceCommand
            {
                Id = Guid.NewGuid(), DeviceId = deviceId, RequestedBy = adminId, CommandType = parts[0], CommandStatus = parts[1],
                RequestedAt = requested, ExpiresAt = requested.AddMinutes(5),
                CommandLogs = entry.EndsWith("delivered")
                    ? [new DeviceCommandLog { EventType = "ACKNOWLEDGED", Details = DeviceCommandLog.AgentReceipt }]
                    : [],
                CompletionSessionId = entry.EndsWith("completion") ? Guid.NewGuid() : null
            });
        }
        await db.SaveChangesAsync();

        var response = Assert.IsType<OkObjectResult>(await controller.GetAll(null));

        var listed = System.Text.Json.JsonSerializer.SerializeToElement(response.Value)[0];
        Assert.Equal(expected, listed.GetProperty("AdminLocked").GetBoolean());
    }

    [Theory]
    [InlineData(SessionStatuses.Active)]
    [InlineData(SessionStatuses.Paused)]
    public async Task SetMaintenance_IsRefusedWhileAPaidSessionExists(string status)
    {
        var (controller, _, _, db, deviceId, _) = CreateFixture();
        db.GamingSessions.Add(new GamingSession { Id = Guid.NewGuid(), DeviceId = deviceId, CustomerName = "Player", SessionStatus = status });
        await db.SaveChangesAsync();

        var result = await controller.SetMaintenance(deviceId, new DevicesController.MaintenanceModeRequest(true, "Cleaning"));

        Assert.IsType<ConflictObjectResult>(result);
        Assert.False((await db.Devices.AsNoTracking().SingleAsync(d => d.Id == deviceId)).IsMaintenance);
    }

    [Theory]
    [InlineData(SessionStatuses.Active)]
    [InlineData(SessionStatuses.Paused)]
    [InlineData(SessionStatuses.Created)]
    public async Task AcquireMaintenanceLease_ReturnsConflictDuringActivePausedOrCreatedSessions(string status)
    {
        var (controller, _, _, db, deviceId, _) = CreateFixture();
        await using var _ = db;

        db.GamingSessions.Add(new GamingSession
        {
            Id = Guid.NewGuid(),
            DeviceId = deviceId,
            SessionStatus = status,
            CustomerName = "Player"
        });
        await db.SaveChangesAsync();

        var res = await controller.AcquireMaintenanceLease(deviceId, new("Client upgrade", 20));
        res.Should().BeOfType<ConflictObjectResult>();
    }

    [Fact]
    public async Task AcquireAndReleaseMaintenanceLease_BlocksAndRestoresSessionCreationAtomically()
    {
        var (controller, _, sessionRepo, db, deviceId, _) = CreateFixture();
        await using var _ = db;

        var ok = Assert.IsType<OkObjectResult>(
            await controller.AcquireMaintenanceLease(deviceId, new("Signed update v2", 30)));
        var lease = Assert.IsType<MaintenanceLeaseDto>(ok.Value);
        lease.DeviceId.Should().Be(deviceId);
        lease.Purpose.Should().Be("Signed update v2");

        var device = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == deviceId);
        device.IsMaintenance.Should().BeTrue();

        // While maintenance lease is active, starting a paid session must be rejected cleanly
        await FluentActions.Invoking(() => sessionRepo.CreateSessionWithPowerCommandGuardAsync(
            new GamingSession
            {
                Id = Guid.NewGuid(),
                DeviceId = deviceId,
                SessionStatus = SessionStatuses.Created,
                CustomerName = "Blocked Walk-In"
            },
            new AuditLog { Action = "SESSION_CREATE" }))
            .Should().ThrowAsync<InvalidOperationException>();

        // Releasing the lease allows customer sessions again
        Assert.IsType<OkObjectResult>(await controller.ReleaseMaintenanceLease(deviceId, lease.LeaseId));
        var releasedDevice = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == deviceId);
        releasedDevice.IsMaintenance.Should().BeFalse();

        await sessionRepo.CreateSessionWithPowerCommandGuardAsync(
            new GamingSession
            {
                Id = Guid.NewGuid(),
                DeviceId = deviceId,
                SessionStatus = SessionStatuses.Created,
                CustomerName = "Allowed Walk-In"
            },
            new AuditLog { Action = "SESSION_CREATE" });
        (await db.GamingSessions.CountAsync(s => s.DeviceId == deviceId)).Should().Be(1);
    }

    [Fact]
    public async Task ExpiredOrClearedMaintenanceLease_DoesNotBlockSessionStart()
    {
        var (controller, service, sessionRepo, db, deviceId, adminId) = CreateFixture();
        await using var _ = db;

        // 1. Expired maintenance lease & device flags must reconcile cleanly when starting a session
        var expiredLease = new DeviceCommand
        {
            Id = Guid.NewGuid(),
            DeviceId = deviceId,
            RequestedBy = adminId,
            CommandType = CommandTypes.EnterMaintenance,
            CommandStatus = "SCHEDULED",
            RequestedAt = DateTime.UtcNow.AddMinutes(-40),
            DispatchedAt = DateTime.UtcNow.AddMinutes(-40),
            ExpiresAt = DateTime.UtcNow.AddMinutes(-5)
        };
        var device = await db.Devices.SingleAsync(d => d.Id == deviceId);
        device.IsMaintenance = true;
        device.MaintenanceReason = "Expired installer lease";
        device.MaintenanceUntilUtc = DateTime.UtcNow.AddMinutes(-5);
        db.DeviceCommands.Add(expiredLease);
        await db.SaveChangesAsync();

        await sessionRepo.CreateSessionWithPowerCommandGuardAsync(
            new GamingSession
            {
                Id = Guid.NewGuid(),
                DeviceId = deviceId,
                SessionStatus = SessionStatuses.Created,
                CustomerName = "Recovered Player"
            },
            new AuditLog { Action = "SESSION_CREATE" });

        (await db.DeviceCommands.FindAsync(expiredLease.Id))!.CommandStatus.Should().Be("EXPIRED");
        (await db.Devices.FindAsync(deviceId))!.IsMaintenance.Should().BeFalse();

        // A new maintenance lease remains prohibited while the session just
        // created above is active/reserved. End it before verifying the
        // independent manual-clear path.
        var recoveredSession = await db.GamingSessions.SingleAsync(session => session.DeviceId == deviceId);
        recoveredSession.SessionStatus = SessionStatuses.Completed;
        await db.SaveChangesAsync();

        // 2. Clearing maintenance via SetMaintenanceModeAsync releases open SCHEDULED leases immediately
        var secondLease = await service.AcquireMaintenanceLeaseAsync(deviceId, "Floor maintenance check", 30, adminId);
        (await service.SetMaintenanceModeAsync(deviceId, isMaintenance: false, reason: null, adminUserId: adminId)).Should().BeTrue();
        (await db.DeviceCommands.FindAsync(secondLease.LeaseId))!.CommandStatus.Should().Be("SUCCEEDED");
    }
}
