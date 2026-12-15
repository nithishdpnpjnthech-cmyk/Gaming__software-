using System.Text.Json;
using FluentAssertions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace GamingCafe.IntegrationTests;

// The checks read every approved PC and every live command in the database, so no other test class may be
// writing while this one runs. Everything it writes is rolled back.
[CollectionDefinition("Operational alerts on PostgreSQL", DisableParallelization = true)]
public sealed class OperationalAlertsOnPostgreSqlCollection;

/// <summary>
/// K05.02 on the real database engine: the queries the evaluator runs (live commands, the newest lock command of each
/// PC, open alerts read back from the outbox) and the inbox fan-out must behave on PostgreSQL as they do in memory.
/// The whole scenario runs inside one transaction that is rolled back, so nothing is left behind.
/// </summary>
[Collection("Operational alerts on PostgreSQL")]
public sealed class OperationalAlertPostgreSqlTests
{
    [Fact]
    public async Task Alerts_are_raised_once_closed_when_fixed_and_reach_only_the_right_branch_on_PostgreSql()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = deadline.Token;
        var database = Environment.GetEnvironmentVariable("GAMINGCAFE_TEST_TARGET_DATABASE");
        var connection = new NpgsqlConnectionStringBuilder(DatabaseTargetGuard.ValidateIsolatedTestConnection(
            Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"), database, hasExpectedDatabaseEnvVar: true));
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(connection.ConnectionString).Options;
        await using var db = new GamingCafeDbContext(options);
        await DatabaseTargetGuard.AssertConnectedDatabaseAsync(db, database!, connection.Host, connection.Port, connection.Username, ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var branchB = new Branch { Code = $"AL-{Guid.NewGuid():N}"[..15].ToUpperInvariant(), Name = "Alert test branch B" };
            db.Branches.Add(branchB);
            await db.SaveChangesAsync(ct);
            var branchA = BranchDefaults.DefaultBranchId;
            var now = DateTime.UtcNow;

            var deviceA = NewDevice(branchA, "silent lock screen", observed: "UNKNOWN", now);
            var deviceB = NewDevice(branchB.Id, "stuck command", observed: "LOCKED", now);
            db.Devices.AddRange(deviceA, deviceB);
            var managerA = await NewUserAsync(db, "ADMIN", branchA, ct);
            var managerB = await NewUserAsync(db, "ADMIN", branchB.Id, ct);
            var cashierA = await NewUserAsync(db, "STAFF", branchA, ct);
            var owner = await NewUserAsync(db, "SUPER_ADMIN", branchA, ct);
            var session = new GamingSession
            {
                DeviceId = deviceA.Id, BranchId = branchA, CustomerName = "Alert test", SessionStatus = "ACTIVE", PricingType = "HOURLY",
                AppliedRateName = "Test", AllocatedDurationMinutes = 30,
            };
            db.GamingSessions.Add(session);
            await db.SaveChangesAsync(ct);
            var stuck = new DeviceCommand
            {
                DeviceId = deviceB.Id, RequestedBy = managerB.Id, CommandType = "RESTART", CommandStatus = "DISPATCHED",
                RequestedAt = now.AddMinutes(-10), DispatchedAt = now.AddMinutes(-10), ExpiresAt = now.AddHours(1),
            };
            // A lock that ran out of retries on the other PC: the "newest lock command of each PC" query.
            var exhaustedLock = new DeviceCommand
            {
                DeviceId = deviceA.Id, CommandType = "LOCK", CommandStatus = "UNKNOWN", CompletionSessionId = session.Id,
                CompletionDeviceRevision = 1, CompletionNextAttemptUtc = now.AddMinutes(-1),
                CompletionDispatchAttempts = 5, RequestedAt = now.AddMinutes(-3), ExpiresAt = now.AddHours(1), CompletedAt = now.AddMinutes(-1),
            };
            db.DeviceCommands.AddRange(stuck, exhaustedLock);
            await db.SaveChangesAsync(ct);

            var state = new OperationalAlertState();
            var alerts = OperationalAlertOptions.Default;
            await OperationalAlertEvaluator.EvaluateAsync(db, state, alerts, now, ct);
            // The silent lock screen has to stay silent for two minutes; the PCs keep reporting meanwhile.
            foreach (var seconds in new[] { 40, 80, 130 })
            {
                Beat(deviceA, now.AddSeconds(seconds)); Beat(deviceB, now.AddSeconds(seconds));
                await db.SaveChangesAsync(ct);
                await OperationalAlertEvaluator.EvaluateAsync(db, state, alerts, now.AddSeconds(seconds), ct);
            }

            List<(string Type, JsonElement Payload, Guid Id, string Target)> Mine(params Guid[] devices) =>
                db.NotificationOutbox.AsNoTracking().Where(o => OperationalAlertTypes.All.Contains(o.EventType)).ToList()
                    .Select(o => (o.EventType, Payload: JsonDocument.Parse(o.PayloadJson).RootElement.Clone(), o.Id, o.TargetGroup))
                    .Where(o => devices.Contains(o.Payload.GetProperty("deviceId").GetGuid())).ToList();

            var forA = Mine(deviceA.Id).Select(e => e.Type).OrderBy(x => x).ToList();
            forA.Should().Equal(OperationalAlertTypes.KioskCompanionUnresponsive, OperationalAlertTypes.KioskRecoveryFailed);
            Mine(deviceB.Id).Should().ContainSingle().Which.Type.Should().Be(OperationalAlertTypes.CommandStuck);

            // Running the checks again, even from a fresh process, adds nothing.
            Beat(deviceA, now.AddSeconds(145)); Beat(deviceB, now.AddSeconds(145));
            await db.SaveChangesAsync(ct);
            await OperationalAlertEvaluator.EvaluateAsync(db, new OperationalAlertState(), alerts, now.AddSeconds(145), ct);
            Mine(deviceA.Id, deviceB.Id).Should().HaveCount(3);

            // Who is told: the owner, plus the managers of the PC's own branch; never cashiers or other branches.
            var mineIds = Mine(deviceA.Id, deviceB.Id).Select(e => e.Id).ToHashSet();
            List<Guid> Received(Guid user) => db.UserNotifications.AsNoTracking()
                .Where(n => n.RecipientUserId == user && n.SourceOutboxId != null).ToList()
                .Where(n => mineIds.Contains(n.SourceOutboxId!.Value)).Select(n => n.SourceOutboxId!.Value).ToList();
            // A sync handles at most 50 outbox rows. Other integration tests can leave unrelated rows
            // in this scratch database, so exercise successive syncs instead of assuming our three
            // alerts all fit into the first batch. Still fail if delivery does not converge.
            var notificationService = new NotificationService(db);
            for (var attempt = 0; attempt < 20 && Received(owner.Id).Count < mineIds.Count; attempt++)
                await notificationService.SyncPendingOutboxToInboxAsync(ct);
            Received(owner.Id).Should().HaveCount(3);
            Received(managerA.Id).Should().BeEquivalentTo(Mine(deviceA.Id).Select(e => e.Id));
            Received(managerB.Id).Should().BeEquivalentTo(Mine(deviceB.Id).Select(e => e.Id));
            Received(cashierA.Id).Should().BeEmpty();

            // The command finishes, the lock screen comes back and the lock command is replaced: everything closes.
            stuck.CommandStatus = "SUCCEEDED"; stuck.CompletedAt = now.AddSeconds(150);
            deviceA.ObservedKioskState = "LOCKED"; exhaustedLock.CommandStatus = "SUCCEEDED"; exhaustedLock.CompletionDispatchAttempts = 1;
            Beat(deviceA, now.AddSeconds(160)); Beat(deviceB, now.AddSeconds(160));
            await db.SaveChangesAsync(ct);
            await OperationalAlertEvaluator.EvaluateAsync(db, state, alerts, now.AddSeconds(160), ct);
            Beat(deviceA, now.AddSeconds(200)); Beat(deviceB, now.AddSeconds(200));
            await db.SaveChangesAsync(ct);
            await OperationalAlertEvaluator.EvaluateAsync(db, state, alerts, now.AddSeconds(200), ct);

            Mine(deviceA.Id, deviceB.Id).Select(e => e.Type).Should().BeEquivalentTo(new[]
            {
                OperationalAlertTypes.CommandStuck, OperationalAlertTypes.KioskCompanionUnresponsive, OperationalAlertTypes.KioskRecoveryFailed,
                OperationalAlertTypes.Resolved(OperationalAlertTypes.CommandStuck),
                OperationalAlertTypes.Resolved(OperationalAlertTypes.KioskCompanionUnresponsive),
                OperationalAlertTypes.Resolved(OperationalAlertTypes.KioskRecoveryFailed),
            });
            // One audit row per raised and per resolved alert, written by the server itself (no user).
            var audited = new[] { deviceA.Id, stuck.Id };
            db.AuditLogs.AsNoTracking().Where(a => (a.Action == "ALERT_RAISED" || a.Action == "ALERT_RESOLVED") && a.TargetId != null &&
                    audited.Contains(a.TargetId.Value)).ToList()
                .Should().HaveCount(6).And.OnlyContain(a => a.UserId == null);
        }
        finally
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
    }

    private static Device NewDevice(Guid branchId, string label, string observed, DateTime now)
    {
        var device = new Device
        {
            BranchId = branchId, DeviceCode = $"AL-{Guid.NewGuid():N}"[..14], DisplayName = "Alert test: " + label,
            RegistrationStatus = RegistrationStatuses.Approved, DesiredKioskState = "LOCKED", ObservedKioskState = observed,
            KioskStateUpdatedAtUtc = now,
        };
        device.Status = new DeviceStatus { DeviceId = device.Id, LastSeenAt = now, ReportedPowerState = "ON" };
        return device;
    }

    private static void Beat(Device device, DateTime at)
    {
        device.Status!.LastSeenAt = at;
        device.KioskStateUpdatedAtUtc = at;
    }

    private static async Task<User> NewUserAsync(GamingCafeDbContext db, string role, Guid branchId, CancellationToken ct)
    {
        var user = new User { Username = $"alert-{Guid.NewGuid():N}", PasswordHash = "unused", BranchId = branchId };
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        await IntegrationTestUser.AttachRoleAsync(db, user, role, ct);
        return user;
    }
}
