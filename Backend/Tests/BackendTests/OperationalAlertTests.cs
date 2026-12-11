using System.Text.Json;
using FluentAssertions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GamingCafe.Api.Tests;

/// <summary>
/// K05.02: a stuck command, or a PC whose lock screen is not doing what the server asked, must produce exactly
/// one alert, only for the people who may act on it, and must close itself when the problem goes away.
/// </summary>
public class OperationalAlertTests
{
    private static readonly DateTime T0 = new(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Guid BranchA = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
    private static readonly Guid BranchB = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");
    private static readonly OperationalAlertOptions Options = OperationalAlertOptions.Default;

    private static GamingCafeDbContext CreateDb()
    {
        var db = new GamingCafeDbContext(new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Roles.AddRange(
            new Role { Id = Guid.NewGuid(), Code = "SUPER_ADMIN", Name = "Owner", IsSystemRole = true },
            new Role { Id = Guid.NewGuid(), Code = "ADMIN", Name = "Manager", IsSystemRole = true },
            new Role { Id = Guid.NewGuid(), Code = "STAFF", Name = "Cashier", IsSystemRole = true });
        db.SaveChanges();
        return db;
    }

    private static Device AddDevice(GamingCafeDbContext db, Guid branch, string code = "PC-01",
        string desired = "LOCKED", string observed = "LOCKED", string power = "ON", DateTime? lastSeen = null)
    {
        var device = new Device
        {
            Id = Guid.NewGuid(), BranchId = branch, DeviceCode = code, DisplayName = "Station " + code,
            RegistrationStatus = RegistrationStatuses.Approved,
            DesiredKioskState = desired, ObservedKioskState = observed, KioskStateUpdatedAtUtc = lastSeen ?? T0,
            Status = new DeviceStatus { LastSeenAt = lastSeen ?? T0, ReportedPowerState = power },
        };
        db.Devices.Add(device);
        db.SaveChanges();
        return device;
    }

    /// <summary>The PC reports in at <paramref name="now"/>, as the Agent does on every heartbeat.</summary>
    private static void Beat(GamingCafeDbContext db, Device device, DateTime now, string? observed = null)
    {
        device.Status!.LastSeenAt = now;
        device.KioskStateUpdatedAtUtc = now;
        if (observed != null) device.ObservedKioskState = observed;
        db.SaveChanges();
    }

    private static DeviceCommand AddCommand(GamingCafeDbContext db, Device device, string status, DateTime requestedAt,
        DateTime? dispatchedAt = null, string type = "RESTART", DateTime? completedAt = null)
    {
        var command = new DeviceCommand
        {
            Id = Guid.NewGuid(), DeviceId = device.Id, CommandType = type, CommandStatus = status,
            RequestedAt = requestedAt, DispatchedAt = dispatchedAt, CompletedAt = completedAt,
            ExpiresAt = requestedAt.AddHours(2),
        };
        db.DeviceCommands.Add(command);
        db.SaveChanges();
        return command;
    }

    private static Task<int> Run(GamingCafeDbContext db, OperationalAlertState state, DateTime now) =>
        OperationalAlertEvaluator.EvaluateAsync(db, state, Options, now, CancellationToken.None);

    private static List<NotificationOutbox> Events(GamingCafeDbContext db, string type) =>
        db.NotificationOutbox.AsNoTracking().Where(o => o.EventType == type).OrderBy(o => o.CreatedAtUtc).ToList();

    private static JsonElement Payload(NotificationOutbox row) => JsonDocument.Parse(row.PayloadJson).RootElement.Clone();

    // ---- stuck commands -----------------------------------------------------------------------------

    [Theory]
    [InlineData("PENDING", 59, false)]
    [InlineData("PENDING", 60, true)]
    [InlineData("DISPATCHED", 89, false)]
    [InlineData("DISPATCHED", 90, true)]
    [InlineData("ACKNOWLEDGED", 179, false)]
    [InlineData("ACKNOWLEDGED", 180, true)]
    [InlineData("SUCCEEDED", 600, false)]
    [InlineData("FAILED", 600, false)]
    public async Task Command_is_reported_only_once_it_has_been_in_its_state_longer_than_the_threshold(string status, int ageSeconds, bool alert)
    {
        using var db = CreateDb();
        var device = AddDevice(db, BranchA);
        var requested = T0.AddSeconds(-ageSeconds);
        AddCommand(db, device, status, requested, dispatchedAt: status == "PENDING" ? null : requested,
            completedAt: status is "SUCCEEDED" or "FAILED" ? T0 : null);

        var queued = await Run(db, new OperationalAlertState(), T0);

        Events(db, OperationalAlertTypes.CommandStuck).Should().HaveCount(alert ? 1 : 0);
        queued.Should().Be(alert ? 1 : 0);
    }

    [Fact]
    public async Task Stuck_command_alert_is_scoped_to_its_branch_and_names_the_command_and_pc()
    {
        using var db = CreateDb();
        var device = AddDevice(db, BranchA, "PC-07");
        var command = AddCommand(db, device, "DISPATCHED", T0.AddMinutes(-5), T0.AddMinutes(-5), type: "SHUTDOWN");

        await Run(db, new OperationalAlertState(), T0);

        var row = Events(db, OperationalAlertTypes.CommandStuck).Single();
        row.TargetGroup.Should().Be(AdminRealtime.BranchGroup(BranchA));
        row.MethodName.Should().Be(OperationalAlertTypes.HubMethod);
        var payload = Payload(row);
        payload.GetProperty("commandId").GetGuid().Should().Be(command.Id);
        payload.GetProperty("deviceId").GetGuid().Should().Be(device.Id);
        payload.GetProperty("branchId").GetGuid().Should().Be(BranchA);
        payload.GetProperty("alertKey").GetString().Should().Be($"command-stuck:{command.Id}");
        payload.GetProperty("title").GetString().Should().Contain("SHUTDOWN").And.Contain("PC-07");
        payload.GetProperty("message").GetString().Should().Contain("not acknowledged");
    }

    [Fact]
    public async Task Stuck_command_is_reported_once_however_often_the_check_runs_and_across_a_restart()
    {
        using var db = CreateDb();
        var device = AddDevice(db, BranchA);
        AddCommand(db, device, "PENDING", T0.AddMinutes(-10));
        var state = new OperationalAlertState();

        for (var i = 0; i < 5; i++) await Run(db, state, T0.AddSeconds(i * 15));
        await Run(db, new OperationalAlertState(), T0.AddMinutes(2)); // a restarted Backend has no memory of its own

        Events(db, OperationalAlertTypes.CommandStuck).Should().HaveCount(1);
        db.AuditLogs.Count(a => a.Action == "ALERT_RAISED").Should().Be(1);
    }

    [Fact]
    public async Task Stuck_command_alert_resolves_after_the_command_finishes_and_only_once()
    {
        using var db = CreateDb();
        var device = AddDevice(db, BranchA);
        var command = AddCommand(db, device, "DISPATCHED", T0.AddMinutes(-5), T0.AddMinutes(-5));
        var state = new OperationalAlertState();
        await Run(db, state, T0);

        command.CommandStatus = "SUCCEEDED";
        command.CompletedAt = T0.AddSeconds(5);
        db.SaveChanges();

        await Run(db, state, T0.AddSeconds(10));                       // first sees it finished: waits a moment
        Events(db, "COMMAND_STUCK_RESOLVED").Should().BeEmpty();
        await Run(db, state, T0.AddSeconds(10).Add(Options.ResolveAfter));
        await Run(db, state, T0.AddMinutes(2));
        await Run(db, new OperationalAlertState(), T0.AddMinutes(3));

        var resolved = Events(db, "COMMAND_STUCK_RESOLVED").Should().ContainSingle().Subject;
        resolved.TargetGroup.Should().Be(AdminRealtime.BranchGroup(BranchA));
        var payload = Payload(resolved);
        payload.GetProperty("alertKey").GetString().Should().Be($"command-stuck:{command.Id}");
        payload.GetProperty("message").GetString().Should().Contain("SUCCEEDED");
        db.AuditLogs.Where(a => a.Action == "ALERT_RESOLVED").Should().ContainSingle()
            .Which.UserId.Should().BeNull();
    }

    [Fact]
    public async Task A_command_that_finishes_late_does_not_close_and_reopen_the_alert()
    {
        using var db = CreateDb();
        var device = AddDevice(db, BranchA);
        var command = AddCommand(db, device, "PENDING", T0.AddMinutes(-5));
        var state = new OperationalAlertState();
        await Run(db, state, T0);

        // The command finishes, the check notices, then it is seen "stuck" again: no second alert, no resolve.
        command.CommandStatus = "SUCCEEDED"; command.CompletedAt = T0; db.SaveChanges();
        await Run(db, state, T0.AddSeconds(5));
        command.CommandStatus = "PENDING"; command.CompletedAt = null; db.SaveChanges();
        await Run(db, state, T0.AddSeconds(20));
        await Run(db, state, T0.AddMinutes(2));

        Events(db, OperationalAlertTypes.CommandStuck).Should().HaveCount(1);
        Events(db, "COMMAND_STUCK_RESOLVED").Should().BeEmpty();
    }

    [Fact]
    public async Task Command_whose_outcome_was_never_confirmed_is_reported_and_closed_after_a_day()
    {
        using var db = CreateDb();
        var device = AddDevice(db, BranchA);
        AddCommand(db, device, "UNKNOWN", T0.AddMinutes(-20), T0.AddMinutes(-20), completedAt: T0.AddMinutes(-1));
        var state = new OperationalAlertState();

        await Run(db, state, T0);
        Events(db, OperationalAlertTypes.CommandStuck).Should().ContainSingle();

        await Run(db, state, T0.AddHours(23));                          // still unconfirmed: stays open, no new event
        Events(db, "COMMAND_STUCK_RESOLVED").Should().BeEmpty();

        await Run(db, state, T0.AddHours(25));
        await Run(db, state, T0.AddHours(25).Add(Options.ResolveAfter));
        var resolved = Events(db, "COMMAND_STUCK_RESOLVED").Should().ContainSingle().Subject;
        Payload(resolved).GetProperty("message").GetString().Should().Contain("24 hours");
        Events(db, OperationalAlertTypes.CommandStuck).Should().ContainSingle();
    }

    // ---- kiosk and agent ----------------------------------------------------------------------------

    [Fact]
    public async Task Kiosk_mismatch_waits_out_the_debounce_then_alerts_once_with_both_states()
    {
        using var db = CreateDb();
        var device = AddDevice(db, BranchA, desired: "LOCKED", observed: "UNLOCKED");
        var state = new OperationalAlertState();

        for (var second = 0; second < 60; second += 15)
        {
            Beat(db, device, T0.AddSeconds(second));
            await Run(db, state, T0.AddSeconds(second));
        }
        Events(db, OperationalAlertTypes.KioskStateMismatch).Should().BeEmpty();

        for (var second = 60; second <= 150; second += 15)
        {
            Beat(db, device, T0.AddSeconds(second));
            await Run(db, state, T0.AddSeconds(second));
        }

        var row = Events(db, OperationalAlertTypes.KioskStateMismatch).Should().ContainSingle().Subject;
        row.TargetGroup.Should().Be(AdminRealtime.BranchGroup(BranchA));
        var payload = Payload(row);
        payload.GetProperty("desiredKioskState").GetString().Should().Be("LOCKED");
        payload.GetProperty("observedKioskState").GetString().Should().Be("UNLOCKED");
        payload.GetProperty("alertKey").GetString().Should().Be($"kiosk-mismatch:{device.Id}");
        payload.GetProperty("message").GetString().Should().Contain("LOCKED").And.Contain("UNLOCKED");
    }

    [Fact]
    public async Task Kiosk_mismatch_that_fixes_itself_before_the_debounce_never_alerts()
    {
        using var db = CreateDb();
        var device = AddDevice(db, BranchA, desired: "LOCKED", observed: "UNLOCKED");
        var state = new OperationalAlertState();

        Beat(db, device, T0); await Run(db, state, T0);
        Beat(db, device, T0.AddSeconds(30), "LOCKED"); await Run(db, state, T0.AddSeconds(30));
        Beat(db, device, T0.AddSeconds(50), "UNLOCKED"); await Run(db, state, T0.AddSeconds(50));
        Beat(db, device, T0.AddSeconds(100), "UNLOCKED"); await Run(db, state, T0.AddSeconds(100));

        // 100 s after the first sighting, but only 50 s of it unbroken: the timer restarted at +50.
        Events(db, OperationalAlertTypes.KioskStateMismatch).Should().BeEmpty();
    }

    [Fact]
    public async Task Kiosk_mismatch_resolves_when_the_lock_screen_matches_again_and_a_blink_does_not_resolve_it()
    {
        using var db = CreateDb();
        var device = AddDevice(db, BranchA, desired: "LOCKED", observed: "UNLOCKED");
        var state = new OperationalAlertState();
        Beat(db, device, T0); await Run(db, state, T0);
        Beat(db, device, T0.AddSeconds(60)); await Run(db, state, T0.AddSeconds(60));
        Events(db, OperationalAlertTypes.KioskStateMismatch).Should().ContainSingle();

        // Matches for a moment, then drifts again: still one open alert, nothing resolved.
        Beat(db, device, T0.AddSeconds(75), "LOCKED"); await Run(db, state, T0.AddSeconds(75));
        Beat(db, device, T0.AddSeconds(90), "UNLOCKED"); await Run(db, state, T0.AddSeconds(90));
        Events(db, "KIOSK_STATE_MISMATCH_RESOLVED").Should().BeEmpty();

        // Matches and stays matched.
        Beat(db, device, T0.AddSeconds(105), "LOCKED"); await Run(db, state, T0.AddSeconds(105));
        Beat(db, device, T0.AddSeconds(120), "LOCKED"); await Run(db, state, T0.AddSeconds(120));
        Events(db, "KIOSK_STATE_MISMATCH_RESOLVED").Should().BeEmpty();
        Beat(db, device, T0.AddSeconds(140), "LOCKED"); await Run(db, state, T0.AddSeconds(140));

        Events(db, "KIOSK_STATE_MISMATCH_RESOLVED").Should().ContainSingle();
        Events(db, OperationalAlertTypes.KioskStateMismatch).Should().ContainSingle();
    }

    [Theory]
    [InlineData("UNKNOWN")]
    [InlineData("ERROR")]
    public async Task Lock_screen_that_does_not_report_is_flagged_after_two_minutes_as_one_alert(string observed)
    {
        using var db = CreateDb();
        var device = AddDevice(db, BranchA, observed: observed);
        var state = new OperationalAlertState();

        for (var second = 0; second <= 180; second += 15)
        {
            Beat(db, device, T0.AddSeconds(second));
            await Run(db, state, T0.AddSeconds(second));
            if (second < 120) Events(db, OperationalAlertTypes.KioskCompanionUnresponsive).Should().BeEmpty($"at +{second}s");
        }

        var row = Events(db, OperationalAlertTypes.KioskCompanionUnresponsive).Should().ContainSingle().Subject;
        Payload(row).GetProperty("title").GetString().Should().Contain("Lock screen not responding");
        Events(db, OperationalAlertTypes.KioskStateMismatch).Should().BeEmpty("one fault is one alert");
    }

    [Fact]
    public async Task Lock_recovery_that_ran_out_of_retries_alerts_immediately_and_a_failing_one_after_two_minutes()
    {
        using var db = CreateDb();
        var exhausted = AddDevice(db, BranchA, "PC-X", desired: "LOCKED", observed: "UNLOCKED");
        var failing = AddDevice(db, BranchA, "PC-F", desired: "LOCKED", observed: "UNLOCKED");
        foreach (var (device, status, attempts) in new[] { (exhausted, "UNKNOWN", 5), (failing, "FAILED", 1) })
        {
            var command = AddCommand(db, device, status, T0.AddMinutes(-1), type: "LOCK", completedAt: T0.AddSeconds(-30));
            command.CompletionSessionId = Guid.NewGuid();
            command.CompletionDispatchAttempts = attempts;
        }
        db.SaveChanges();
        var state = new OperationalAlertState();

        Beat(db, exhausted, T0); Beat(db, failing, T0);
        await Run(db, state, T0);
        Events(db, OperationalAlertTypes.KioskRecoveryFailed).Should().ContainSingle()
            .Which.PayloadJson.Should().Contain("PC-X");

        for (var second = 15; second <= 135; second += 15)
        {
            Beat(db, exhausted, T0.AddSeconds(second)); Beat(db, failing, T0.AddSeconds(second));
            await Run(db, state, T0.AddSeconds(second));
        }
        Events(db, OperationalAlertTypes.KioskRecoveryFailed).Should().HaveCount(2);
        Events(db, OperationalAlertTypes.KioskStateMismatch).Should().BeEmpty("the failed lock is the one fault");
        Events(db, OperationalAlertTypes.CommandStuck).Should().BeEmpty("an exhausted lock is a recovery failure, not a second alert");
    }

    [Fact]
    public async Task Agent_that_stops_reporting_is_alerted_when_it_matters_and_resolved_when_it_returns()
    {
        using var db = CreateDb();
        var withSession = AddDevice(db, BranchA, "PC-S", power: "SHUTDOWN", lastSeen: T0);
        var poweredOn = AddDevice(db, BranchA, "PC-ON", power: "ON", lastSeen: T0);
        var off = AddDevice(db, BranchA, "PC-OFF", power: "SHUTDOWN", lastSeen: T0);
        db.GamingSessions.Add(new GamingSession
        {
            DeviceId = withSession.Id, BranchId = BranchA, SessionStatus = SessionStatuses.Active, CustomerName = "Walk-in",
            AllocatedDurationMinutes = 60,
        });
        db.SaveChanges();
        var state = new OperationalAlertState();

        await Run(db, state, T0.AddMinutes(4));
        Events(db, OperationalAlertTypes.AgentStale).Should().BeEmpty("5 minutes have not passed");
        await Run(db, state, T0.AddMinutes(6));

        var rows = Events(db, OperationalAlertTypes.AgentStale);
        rows.Should().HaveCount(2);
        rows.Select(r => Payload(r).GetProperty("deviceCode").GetString()).Should().BeEquivalentTo("PC-S", "PC-ON");
        await Run(db, state, T0.AddMinutes(30));
        Events(db, OperationalAlertTypes.AgentStale).Should().HaveCount(2, "no repeat while it stays silent");

        Beat(db, withSession, T0.AddMinutes(31)); Beat(db, poweredOn, T0.AddMinutes(31));
        await Run(db, state, T0.AddMinutes(31));
        await Run(db, state, T0.AddMinutes(31).Add(Options.ResolveAfter));
        Events(db, "AGENT_STALE_RESOLVED").Should().HaveCount(2);
        off.Status!.LastSeenAt.Should().Be(T0);
    }

    [Fact]
    public async Task A_pc_in_maintenance_raises_nothing_and_its_open_alerts_close()
    {
        using var db = CreateDb();
        var device = AddDevice(db, BranchA, desired: "LOCKED", observed: "UNLOCKED");
        var state = new OperationalAlertState();
        Beat(db, device, T0); await Run(db, state, T0);
        Beat(db, device, T0.AddSeconds(60)); await Run(db, state, T0.AddSeconds(60));
        Events(db, OperationalAlertTypes.KioskStateMismatch).Should().ContainSingle();

        device.IsMaintenance = true; device.MaintenanceUntilUtc = T0.AddHours(2); db.SaveChanges();
        Beat(db, device, T0.AddSeconds(90)); await Run(db, state, T0.AddSeconds(90));
        Beat(db, device, T0.AddSeconds(130)); await Run(db, state, T0.AddSeconds(130));

        var resolved = Events(db, "KIOSK_STATE_MISMATCH_RESOLVED").Should().ContainSingle().Subject;
        Payload(resolved).GetProperty("message").GetString().Should().Contain("maintenance");
        Events(db, OperationalAlertTypes.KioskStateMismatch).Should().ContainSingle();
    }

    [Fact]
    public async Task A_pc_in_maintenance_is_not_reported_for_a_silent_lock_screen_or_a_silent_agent()
    {
        using var db = CreateDb();
        var silentLockScreen = AddDevice(db, BranchA, "PC-M1", observed: "UNKNOWN");
        var silentAgent = AddDevice(db, BranchA, "PC-M2", power: "ON", lastSeen: T0);
        foreach (var device in new[] { silentLockScreen, silentAgent })
        {
            device.IsMaintenance = true; device.MaintenanceUntilUtc = T0.AddHours(3);
        }
        db.GamingSessions.Add(new GamingSession
        {
            DeviceId = silentAgent.Id, BranchId = BranchA, SessionStatus = SessionStatuses.Active, CustomerName = "Walk-in",
            AllocatedDurationMinutes = 60,
        });
        db.SaveChanges();
        var state = new OperationalAlertState();

        for (var second = 0; second <= 900; second += 30)
        {
            Beat(db, silentLockScreen, T0.AddSeconds(second));   // only this one keeps reporting; the other stays silent
            await Run(db, state, T0.AddSeconds(second));
        }

        Events(db, OperationalAlertTypes.KioskCompanionUnresponsive).Should().BeEmpty();
        Events(db, OperationalAlertTypes.AgentStale).Should().BeEmpty();
    }

    [Fact]
    public async Task A_revoked_pc_cannot_leave_an_alert_open()
    {
        using var db = CreateDb();
        var device = AddDevice(db, BranchA, observed: "UNKNOWN");
        var state = new OperationalAlertState();
        for (var second = 0; second <= 120; second += 30) { Beat(db, device, T0.AddSeconds(second)); await Run(db, state, T0.AddSeconds(second)); }
        Events(db, OperationalAlertTypes.KioskCompanionUnresponsive).Should().ContainSingle();

        device.RegistrationStatus = RegistrationStatuses.Revoked; db.SaveChanges();
        await Run(db, state, T0.AddSeconds(150));

        var resolved = Events(db, "KIOSK_COMPANION_UNRESPONSIVE_RESOLVED").Should().ContainSingle().Subject;
        Payload(resolved).GetProperty("message").GetString().Should().Contain("no longer in service");
        await Run(db, state, T0.AddSeconds(180));
        Events(db, "KIOSK_COMPANION_UNRESPONSIVE_RESOLVED").Should().ContainSingle();
    }

    [Fact]
    public async Task Healthy_pcs_and_pcs_that_are_simply_offline_raise_nothing()
    {
        using var db = CreateDb();
        var healthy = AddDevice(db, BranchA, "PC-OK", desired: "LOCKED", observed: "LOCKED");
        var unlockedForSession = AddDevice(db, BranchA, "PC-PLAY", desired: "UNLOCKED", observed: "UNLOCKED");
        AddDevice(db, BranchA, "PC-OFF", observed: "LOCKED", power: "SHUTDOWN", lastSeen: T0.AddDays(-2));
        var state = new OperationalAlertState();

        for (var second = 0; second <= 600; second += 15)
        {
            Beat(db, healthy, T0.AddSeconds(second)); Beat(db, unlockedForSession, T0.AddSeconds(second));
            await Run(db, state, T0.AddSeconds(second));
        }

        db.NotificationOutbox.Should().BeEmpty();
        db.AuditLogs.Should().BeEmpty();
    }

    // ---- who gets told ------------------------------------------------------------------------------

    private sealed record People(User Owner, User ManagerA, User ManagerB, User CashierA, User InactiveManagerA);

    private static People AddPeople(GamingCafeDbContext db)
    {
        User Make(string name, string role, Guid branch, bool active = true)
        {
            var user = new User { Id = Guid.NewGuid(), Username = name, PasswordHash = "h", IsActive = active, BranchId = branch };
            user.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = db.Roles.Single(r => r.Code == role).Id });
            db.Users.Add(user);
            return user;
        }
        var people = new People(Make("owner", "SUPER_ADMIN", BranchA), Make("manager-a", "ADMIN", BranchA),
            Make("manager-b", "ADMIN", BranchB), Make("cashier-a", "STAFF", BranchA), Make("manager-a-off", "ADMIN", BranchA, active: false));
        db.SaveChanges();
        return people;
    }

    [Fact]
    public async Task Alert_reaches_the_owner_and_managers_of_its_own_branch_only()
    {
        using var db = CreateDb();
        var people = AddPeople(db);
        var deviceA = AddDevice(db, BranchA, "PC-A");
        var deviceB = AddDevice(db, BranchB, "PC-B");
        AddCommand(db, deviceA, "PENDING", T0.AddMinutes(-5));
        AddCommand(db, deviceB, "PENDING", T0.AddMinutes(-5));
        await Run(db, new OperationalAlertState(), T0);

        await new NotificationService(db).SyncPendingOutboxToInboxAsync();

        string[] Who(string device) => db.UserNotifications.AsNoTracking()
            .Where(n => n.NotificationType == OperationalAlertTypes.CommandStuck && n.Title.Contains(device))
            .Select(n => n.RecipientUserId).ToList()
            .Select(id => db.Users.Single(u => u.Id == id).Username).OrderBy(x => x).ToArray();
        Who("PC-A").Should().Equal("manager-a", "owner");
        Who("PC-B").Should().Equal("manager-b", "owner");
        db.UserNotifications.Any(n => n.RecipientUserId == people.CashierA.Id).Should().BeFalse("cashiers cannot act on an alert");
        db.UserNotifications.Any(n => n.RecipientUserId == people.InactiveManagerA.Id).Should().BeFalse();
        db.UserNotifications.Any(n => n.RecipientUserId == people.ManagerB.Id && n.Title.Contains("PC-A")).Should().BeFalse();
    }

    [Fact]
    public async Task Inbox_entry_carries_the_alert_wording_links_the_command_and_is_not_duplicated_by_repeat_syncs()
    {
        using var db = CreateDb();
        var people = AddPeople(db);
        var device = AddDevice(db, BranchA, "PC-09");
        var command = AddCommand(db, device, "DISPATCHED", T0.AddMinutes(-5), T0.AddMinutes(-5), type: "RESTART");
        await Run(db, new OperationalAlertState(), T0);
        var service = new NotificationService(db);

        await service.SyncPendingOutboxToInboxAsync();
        await service.SyncPendingOutboxToInboxAsync();
        await service.SyncPendingOutboxToInboxAsync();

        var mine = db.UserNotifications.AsNoTracking().Where(n => n.RecipientUserId == people.ManagerA.Id).ToList();
        var entry = mine.Should().ContainSingle().Subject;
        entry.NotificationType.Should().Be(OperationalAlertTypes.CommandStuck);
        entry.Title.Should().Be("Command stuck: RESTART on PC-09");
        entry.Message.Should().Contain("Station PC-09").And.Contain("not acknowledged");
        entry.EntityType.Should().Be("DeviceCommand");
        entry.EntityId.Should().Be(command.Id);
        entry.IsRead.Should().BeFalse();

        var page = await service.ListMyNotificationsAsync(people.ManagerA.Id);
        page.UnreadCount.Should().Be(1);
        (await service.ListMyNotificationsAsync(people.CashierA.Id)).Items.Should().BeEmpty();
        (await service.ListMyNotificationsAsync(people.ManagerB.Id)).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task An_alert_in_the_inbox_can_be_filtered_by_type_and_marked_read_only_by_its_own_recipient()
    {
        using var db = CreateDb();
        var people = AddPeople(db);
        var device = AddDevice(db, BranchA, "PC-12");
        AddCommand(db, device, "PENDING", T0.AddMinutes(-5));
        await Run(db, new OperationalAlertState(), T0);
        var service = new NotificationService(db);
        var entry = (await service.ListMyNotificationsAsync(people.ManagerA.Id, type: OperationalAlertTypes.CommandStuck)).Items.Should().ContainSingle().Subject;
        (await service.ListMyNotificationsAsync(people.ManagerA.Id, type: OperationalAlertTypes.AgentStale)).Items.Should().BeEmpty();

        (await service.MarkAsReadAsync(people.ManagerB.Id, entry.Id)).Should().BeNull("another manager cannot touch it");
        (await service.GetUnreadCountAsync(people.ManagerA.Id)).Should().Be(1);

        (await service.MarkAsReadAsync(people.ManagerA.Id, entry.Id))!.IsRead.Should().BeTrue();
        (await service.GetUnreadCountAsync(people.ManagerA.Id)).Should().Be(0);
        (await service.GetUnreadCountAsync(people.Owner.Id)).Should().Be(1, "the owner's copy is separate");
    }

    [Fact]
    public async Task Resolution_notice_goes_to_the_same_people_as_the_alert()
    {
        using var db = CreateDb();
        var people = AddPeople(db);
        var device = AddDevice(db, BranchA, "PC-11", observed: "UNKNOWN");
        var state = new OperationalAlertState();
        for (var second = 0; second <= 120; second += 30) { Beat(db, device, T0.AddSeconds(second)); await Run(db, state, T0.AddSeconds(second)); }
        Beat(db, device, T0.AddSeconds(150), "LOCKED"); await Run(db, state, T0.AddSeconds(150));
        Beat(db, device, T0.AddSeconds(190), "LOCKED"); await Run(db, state, T0.AddSeconds(190));
        Events(db, "KIOSK_COMPANION_UNRESPONSIVE_RESOLVED").Should().ContainSingle();

        await new NotificationService(db).SyncPendingOutboxToInboxAsync();

        var titles = db.UserNotifications.AsNoTracking().Where(n => n.RecipientUserId == people.ManagerA.Id)
            .OrderBy(n => n.CreatedAtUtc).Select(n => n.Title).ToList();
        titles.Should().HaveCount(2);
        titles[0].Should().Contain("Lock screen not responding");
        titles[1].Should().StartWith("Resolved:");
        db.UserNotifications.Count(n => n.RecipientUserId == people.ManagerB.Id).Should().Be(0);
        db.UserNotifications.Count(n => n.RecipientUserId == people.CashierA.Id).Should().Be(0);
    }

    [Fact]
    public async Task Alert_without_a_branch_reaches_only_the_owner()
    {
        using var db = CreateDb();
        var people = AddPeople(db);
        db.NotificationOutbox.Add(new NotificationOutbox
        {
            EventType = OperationalAlertTypes.AgentStale, TargetGroup = "AdminBranch:" + BranchA,
            MethodName = OperationalAlertTypes.HubMethod, CreatedAtUtc = T0,
            PayloadJson = JsonSerializer.Serialize(new { alertKey = "agent-stale:x", title = "t", message = "m" }),
        });
        db.SaveChanges();

        await new NotificationService(db).SyncPendingOutboxToInboxAsync();

        db.UserNotifications.AsNoTracking().Select(n => n.RecipientUserId).Should().BeEquivalentTo(new[] { people.Owner.Id });
    }

    // ---- settings -----------------------------------------------------------------------------------

    [Fact]
    public void Thresholds_come_from_configuration_and_bad_values_fall_back_to_the_defaults()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OperationalAlerts:PendingCommandSeconds"] = "20",
            ["OperationalAlerts:KioskMismatchSeconds"] = "0",            // out of range
            ["OperationalAlerts:AgentStaleSeconds"] = "not a number",
        }).Build();

        var options = OperationalAlertOptions.From(configuration);

        options.PendingCommandAfter.Should().Be(TimeSpan.FromSeconds(20));
        options.KioskMismatchAfter.Should().Be(OperationalAlertOptions.Default.KioskMismatchAfter);
        options.AgentStaleAfter.Should().Be(OperationalAlertOptions.Default.AgentStaleAfter);
        options.DispatchedCommandAfter.Should().Be(OperationalAlertOptions.Default.DispatchedCommandAfter);
    }

    [Fact]
    public void Every_alert_type_has_a_resolved_twin_and_nothing_else_is_an_alert()
    {
        OperationalAlertTypes.All.Should().HaveCount(OperationalAlertTypes.Raised.Length * 2);
        foreach (var raised in OperationalAlertTypes.Raised)
        {
            OperationalAlertTypes.IsAlert(raised).Should().BeTrue();
            OperationalAlertTypes.IsAlert(OperationalAlertTypes.Resolved(raised)).Should().BeTrue();
        }
        OperationalAlertTypes.IsAlert("COMMAND_DEADLINE_OUTCOME").Should().BeFalse();
        OperationalAlertTypes.IsAlert("PAYMENT_CONFIRMED").Should().BeFalse();
    }
}
