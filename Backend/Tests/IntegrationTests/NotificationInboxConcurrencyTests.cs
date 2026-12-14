using FluentAssertions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Xunit;

namespace GamingCafe.IntegrationTests;

/// <summary>
/// The inbox sync runs on every notification request, so overlapping syncs are normal. When two of them fan out
/// the same outbox row, uq_user_notifications_outbox_recipient makes one of them lose. That loser used to drop its
/// whole batch, including outbox rows the winner had never seen, so the request that had just created a row could
/// not find its own notification (the Task11 notifications test failed about one run in three on a shared database).
/// </summary>
public sealed class NotificationInboxConcurrencyTests
{
    private const int MaxScenarioAttempts = 5;

    [Fact]
    public async Task Sync_WhenARivalLinksAnEarlierRowFirst_StillLinksTheLaterRow()
    {
        var database = Environment.GetEnvironmentVariable("GAMINGCAFE_TEST_TARGET_DATABASE");
        var connection = new NpgsqlConnectionStringBuilder(DatabaseTargetGuard.ValidateIsolatedTestConnection(
            Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"), database, hasExpectedDatabaseEnvVar: true));
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(connection.ConnectionString).Options;

        await using var seed = new GamingCafeDbContext(options);
        var recipient = await IntegrationTestUser.CreateAsync(seed, "ADMIN");
        var createdOutboxIds = new List<Guid>();
        var conflictProvoked = false;

        try
        {
            // The database is shared with every other test host, and any of them may sync (and so link our rows) between
            // our seeding and our sync. When that happens the conflict this test is about never occurs, so the scenario is
            // simply repeated with fresh rows until it does.
            for (var attempt = 1; attempt <= MaxScenarioAttempts && !conflictProvoked; attempt++)
            {
                var earlier = NewOutboxRow(DateTime.UtcNow.AddSeconds(-2));
                var later = NewOutboxRow(DateTime.UtcNow);
                createdOutboxIds.AddRange([earlier.Id, later.Id]);
                seed.NotificationOutbox.AddRange(earlier, later);
                await seed.SaveChangesAsync();

                // Just before the sync under test writes, a rival sync commits the notification for the EARLIER row.
                // The sync's batch now violates the unique index on that row, and used to be thrown away entirely.
                var rival = new RivalWriter(async () =>
                {
                    await using var other = new GamingCafeDbContext(options);
                    other.UserNotifications.Add(new UserNotification
                    {
                        RecipientUserId = recipient.Id,
                        SourceOutboxId = earlier.Id,
                        Title = "rival",
                        Message = "linked first by another request",
                        NotificationType = earlier.EventType,
                        CreatedAtUtc = earlier.CreatedAtUtc
                    });
                    try { await other.SaveChangesAsync(); }
                    catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                    {
                        // A concurrent sync from another test host linked this row first: the same situation, one step earlier.
                    }
                });
                var syncOptions = new DbContextOptionsBuilder<GamingCafeDbContext>()
                    .UseNpgsql(connection.ConnectionString).AddInterceptors(rival).Options;
                await using (var syncDb = new GamingCafeDbContext(syncOptions))
                    await new NotificationService(syncDb).SyncPendingOutboxToInboxAsync();

                // Other tests' outbox rows may be linked in the same sync, so check that OURS are, not that they are the only ones.
                var linked = await seed.UserNotifications.AsNoTracking()
                    .Where(n => n.RecipientUserId == recipient.Id)
                    .Select(n => n.SourceOutboxId)
                    .ToListAsync();
                linked.Should().Contain(new Guid?[] { earlier.Id, later.Id },
                    "a lost race on one outbox row must not drop the notification for another");

                conflictProvoked = rival.Fired;
            }

            conflictProvoked.Should().BeTrue(
                $"the scenario must actually reach the sync's write within {MaxScenarioAttempts} attempts, otherwise this test proves nothing");
        }
        finally
        {
            await using var cleanup = new GamingCafeDbContext(options);
            await cleanup.UserNotifications.Where(n => n.RecipientUserId == recipient.Id).ExecuteDeleteAsync();
            await cleanup.NotificationOutbox.Where(o => createdOutboxIds.Contains(o.Id)).ExecuteDeleteAsync();
            await cleanup.UserRoles.Where(ur => ur.UserId == recipient.Id).ExecuteDeleteAsync();
            await cleanup.Users.Where(u => u.Id == recipient.Id).ExecuteDeleteAsync();
        }
    }

    private static NotificationOutbox NewOutboxRow(DateTime createdAtUtc) => new()
    {
        Id = Guid.NewGuid(),
        EventType = "PAYMENT_CONFIRMED",
        TargetGroup = "AdminDashboard",
        MethodName = "PaymentConfirmed",
        PayloadJson = "{\"amount\":225.00}",
        Status = "DELIVERED",
        CreatedAtUtc = createdAtUtc,
        DeliveredAtUtc = createdAtUtc
    };

    /// <summary>Runs <paramref name="rival"/> once, immediately before the first SaveChanges of the context it is attached to.</summary>
    private sealed class RivalWriter(Func<Task> rival) : SaveChangesInterceptor
    {
        private int _fired;
        public bool Fired => Volatile.Read(ref _fired) == 1;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _fired, 1) == 0) await rival();
            return result;
        }
    }
}
