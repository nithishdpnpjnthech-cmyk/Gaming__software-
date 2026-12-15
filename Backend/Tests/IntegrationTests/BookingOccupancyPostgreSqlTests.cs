using GamingCafe.Api.Data;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GamingCafe.IntegrationTests;

/// <summary>
/// Reservation conflict protection on real PostgreSQL (scratch schema per test): the database refuses overlapping confirmed
/// bookings even when the application is bypassed; bookings, session starts and extensions of one station are serialized
/// by the occupancy lock; a rejected extension changes nothing and charges nothing.
/// </summary>
[Collection("Branch and station migrations")]
public sealed class BookingOccupancyPostgreSqlTests
{
    private sealed record Seed(Guid Staff, Device Device, Customer Owner, Customer Other);

    private static async Task InSchemaAsync(Func<DbContextOptions<GamingCafeDbContext>, Seed, Task> body)
    {
        var config = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(BranchFoundationMigrationTests.ConnectionVariable)!) { Pooling = false };
        Assert.Contains(config.Host, new[] { "127.0.0.1", "localhost" });
        Assert.StartsWith("gcms_branch_stage1_test_", config.Database, StringComparison.Ordinal);
        var schema = $"occupancy_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(config.ConnectionString);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", admin)) await create.ExecuteNonQueryAsync();
        config.SearchPath = schema;
        try
        {
            var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(config.ConnectionString).Options;
            var staff = Guid.NewGuid();
            var device = new Device { Id = Guid.NewGuid(), DeviceCode = $"OCC-{Guid.NewGuid():N}"[..16], DisplayName = "PC 1", RegistrationStatus = "APPROVED", DesiredKioskState = "LOCKED" };
            var owner = new Customer { Id = Guid.NewGuid(), CustomerCode = $"C-{Guid.NewGuid():N}"[..12], Name = "Session Owner", Phone = "9000000001" };
            var other = new Customer { Id = Guid.NewGuid(), CustomerCode = $"C-{Guid.NewGuid():N}"[..12], Name = "Next Customer", Phone = "9000000002" };
            await using (var seed = new GamingCafeDbContext(options))
            {
                await seed.Database.MigrateAsync();
                seed.Users.Add(new User { Id = staff, Username = $"occ-{Guid.NewGuid():N}"[..24], PasswordHash = "test" });
                seed.Devices.Add(device);
                seed.Customers.AddRange(owner, other);
                await seed.SaveChangesAsync();
            }
            await body(options, new Seed(staff, device, owner, other));
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static GamingSession NewSession(Guid deviceId, Guid? customerId, DateTime start, int minutes) => new()
    {
        Id = Guid.NewGuid(), DeviceId = deviceId, CustomerId = customerId, CustomerName = "Session Owner", SessionStatus = "ACTIVE",
        PricingType = "HOURLY", AppliedRateName = "Test", AppliedHourlyRate = 100, AllocatedDurationMinutes = minutes,
        GstPercentageSnapshot = 18, TotalAmount = 100, StartTimeUtc = start, EndTimeUtc = start.AddMinutes(minutes),
        CreatedAt = start, UpdatedAt = start,
    };

    private static async Task<GamingSession> StartAsync(DbContextOptions<GamingCafeDbContext> options, Seed seed, Guid? customerId, DateTime start, int minutes)
    {
        var session = NewSession(seed.Device.Id, customerId, start, minutes);
        await using var db = new GamingCafeDbContext(options);
        await new SessionRepository(db).CreateSessionWithPowerCommandGuardAsync(session,
            new AuditLog { UserId = seed.Staff, Action = "SESSION_STARTED", TargetType = "GamingSession", TargetId = session.Id, OccurredAt = start }, default);
        return session;
    }

    /// <summary>Extends through the real repository save path (the occupancy check runs under the lock right before saving).</summary>
    private static async Task ExtendAsync(DbContextOptions<GamingCafeDbContext> options, Seed seed, Guid sessionId, int minutes)
    {
        await using var db = new GamingCafeDbContext(options);
        var repo = new SessionRepository(db);
        var session = await db.GamingSessions.SingleAsync(s => s.Id == sessionId);
        session.AllocatedDurationMinutes += minutes;
        session.EndTimeUtc = session.EndTimeUtc!.Value.AddMinutes(minutes);
        session.TotalAmount += 50;
        var now = DateTime.UtcNow;
        await repo.SaveExtensionAsync(session, null,
            new SessionInvoice { Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = $"INV-T-{Guid.NewGuid():N}"[..20], Subtotal = 50, TotalAmount = 50, Currency = "INR", InvoiceStatus = "ISSUED", CreatedAtUtc = now, UpdatedAtUtc = now },
            new SessionEvent { SessionId = session.Id, DeviceId = session.DeviceId, EventType = "EXTENSION_APPROVED", ActorType = "ADMIN", TriggeredByUserId = seed.Staff, OccurredAt = now },
            new AuditLog { UserId = seed.Staff, Action = "SESSION_EXTENDED", TargetType = "GamingSession", TargetId = session.Id, OccurredAt = now }, default);
    }

    private static BookingService Bookings(GamingCafeDbContext db) => new(db, null!);

    private static DateTime Minute(DateTime t) => new(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, DateTimeKind.Utc);

    [BranchFoundationFact]
    public Task Database_RefusesOverlappingConfirmedBookings_EvenWhenTheApplicationIsBypassed() => InSchemaAsync(async (options, seed) =>
    {
        var start = Minute(DateTime.UtcNow.AddDays(1));
        await using var db = new GamingCafeDbContext(options);
        async Task InsertAsync(DateTime s, DateTime e, string status) => await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO station_bookings (id, branch_id, customer_id, device_id, start_time_utc, duration_minutes, end_time_utc, status, created_by_user_id, created_at_utc, updated_at_utc)
            VALUES ({Guid.NewGuid()}, {seed.Device.BranchId}, {seed.Other.Id}, {seed.Device.Id}, {s}, {(int)(e - s).TotalMinutes}, {e}, {status}, {seed.Staff}, now(), now())
            """);
        await InsertAsync(start, start.AddHours(1), "CONFIRMED");
        await InsertAsync(start.AddHours(1), start.AddHours(2), "CONFIRMED"); // back-to-back is allowed
        await InsertAsync(start.AddMinutes(30), start.AddMinutes(90), "CANCELLED"); // non-confirmed rows are not constrained
        var error = await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(start.AddMinutes(30), start.AddMinutes(90), "CONFIRMED"));
        Assert.Equal("23P01", error.SqlState);
        Assert.Equal("ex_station_bookings_confirmed_no_overlap", error.ConstraintName);
        var check = await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(start.AddHours(5), start.AddHours(5), "PENDING"));
        Assert.Equal("ck_station_bookings_end_after_start", check.ConstraintName);
    });

    [BranchFoundationFact]
    public Task Extension_IsLimitedByTheNextBookingAndBuffer_ARejectedExtensionChangesAndChargesNothing() => InSchemaAsync(async (options, seed) =>
    {
        // The specification's example: the session ends at 16:00, the next booking starts at 16:30, 5 minutes preparation:
        // latest permitted end 16:25, at most 25 minutes; 15 is allowed, 30 is rejected.
        var now = DateTime.UtcNow;
        var session = await StartAsync(options, seed, seed.Owner.Id, now, 60);
        var sessionEnd = session.EndTimeUtc!.Value;
        await using (var db = new GamingCafeDbContext(options))
        {
            var booking = await Bookings(db).CreateBookingAsync(seed.Other.Id, seed.Device.Id, sessionEnd.AddMinutes(30), 60, null, seed.Staff);
            await Bookings(db).ConfirmBookingAsync(booking.Id, seed.Staff);
        }

        await using (var db = new GamingCafeDbContext(options))
        {
            var stored = await db.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
            var limit = await StationOccupancyGuard.GetExtensionLimitAsync(db, stored, DateTime.UtcNow, default);
            Assert.Equal(25, limit.MaxAdditionalMinutes);
            Assert.Equal(sessionEnd.AddMinutes(25), limit.LatestPermittedEndUtc!.Value, TimeSpan.FromSeconds(1));
            Assert.NotNull(limit.Restriction);
            Assert.DoesNotContain("Next Customer", limit.Restriction); // never reveals who booked
        }

        var invoicesBefore = await CountAsync(options, db => db.SessionInvoices.CountAsync(i => i.SessionId == session.Id));
        var rejected = await Assert.ThrowsAsync<SessionConflictException>(() => ExtendAsync(options, seed, session.Id, 30));
        Assert.Contains("nothing was charged", rejected.Message, StringComparison.OrdinalIgnoreCase);
        await using (var db = new GamingCafeDbContext(options))
        {
            var unchanged = await db.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
            Assert.Equal(sessionEnd, unchanged.EndTimeUtc!.Value, TimeSpan.FromMilliseconds(1));
            Assert.Equal(60, unchanged.AllocatedDurationMinutes);
            Assert.Equal(100, unchanged.TotalAmount);
            Assert.Equal(invoicesBefore, await db.SessionInvoices.CountAsync(i => i.SessionId == session.Id));
            Assert.Equal(0, await db.SessionEvents.CountAsync(e => e.SessionId == session.Id && e.EventType == "EXTENSION_APPROVED"));
        }

        await ExtendAsync(options, seed, session.Id, 15);   // fits
        await ExtendAsync(options, seed, session.Id, 10);   // exactly to the permitted boundary (16:25)
        await Assert.ThrowsAsync<SessionConflictException>(() => ExtendAsync(options, seed, session.Id, 1));
        await using (var db = new GamingCafeDbContext(options))
            Assert.Equal(sessionEnd.AddMinutes(25), (await db.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id)).EndTimeUtc!.Value, TimeSpan.FromMilliseconds(1));
    });

    [BranchFoundationFact]
    public Task SessionStart_ConflictingWithAnotherCustomersBooking_IsRejected_TheBookingCustomerMayStart() => InSchemaAsync(async (options, seed) =>
    {
        var now = Minute(DateTime.UtcNow); // whole minutes: PostgreSQL stores microseconds, so sub-microsecond ticks would round the limit down
        await using (var db = new GamingCafeDbContext(options))
        {
            var booking = await Bookings(db).CreateBookingAsync(seed.Other.Id, seed.Device.Id, now.AddMinutes(40), 60, null, seed.Staff);
            await Bookings(db).ConfirmBookingAsync(booking.Id, seed.Staff);
        }
        var error = await Assert.ThrowsAsync<SessionConflictException>(() => StartAsync(options, seed, seed.Owner.Id, now, 60));
        Assert.Contains("at most 35 minutes", error.Message);
        await StartAsync(options, seed, seed.Owner.Id, now, 35);                       // fits before the booking minus buffer
        await using (var db = new GamingCafeDbContext(options))
            Assert.Equal(1, await db.GamingSessions.CountAsync(s => s.DeviceId == seed.Device.Id));
    });

    [BranchFoundationFact]
    public Task BookedCustomer_StartsOwnReservedSlot_GuestCannotTakeIt() => InSchemaAsync(async (options, seed) =>
    {
        var now = DateTime.UtcNow;
        await using (var db = new GamingCafeDbContext(options))
        {
            var booking = await Bookings(db).CreateBookingAsync(seed.Other.Id, seed.Device.Id, now.AddMinutes(1), 60, null, seed.Staff);
            await Bookings(db).ConfirmBookingAsync(booking.Id, seed.Staff);
        }
        var guest = await Assert.ThrowsAsync<SessionConflictException>(() => StartAsync(options, seed, null, now.AddMinutes(2), 30));
        Assert.Contains("reserved right now", guest.Message);
        await StartAsync(options, seed, seed.Other.Id, now.AddMinutes(2), 60);        // the booking's own customer
    });

    [BranchFoundationFact]
    public Task Booking_CannotShortenAPaidSession_AndRespectsTheBuffer() => InSchemaAsync(async (options, seed) =>
    {
        var now = DateTime.UtcNow;
        var session = await StartAsync(options, seed, seed.Owner.Id, now, 60);
        var end = session.EndTimeUtc!.Value;
        await using var db = new GamingCafeDbContext(options);
        var inside = await Assert.ThrowsAsync<InvalidOperationException>(() => Bookings(db).CreateBookingAsync(seed.Other.Id, seed.Device.Id, end.AddMinutes(-10), 60, null, seed.Staff));
        Assert.Contains("in use until", inside.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Bookings(db).CreateBookingAsync(seed.Other.Id, seed.Device.Id, end.AddMinutes(3), 60, null, seed.Staff));
        var ok = await Bookings(db).CreateBookingAsync(seed.Other.Id, seed.Device.Id, end.AddMinutes(5), 60, null, seed.Staff); // exactly after the buffer
        Assert.Equal("PENDING", ok.Status);
        Assert.NotNull(ok.HoldExpiresAtUtc);
    });

    [BranchFoundationFact]
    public Task PendingHolds_AreBounded_ExpiredHoldNoLongerBlocks_LegacyHoldStillBlocks() => InSchemaAsync(async (options, seed) =>
    {
        var start = Minute(DateTime.UtcNow.AddDays(2));
        await using var db = new GamingCafeDbContext(options);
        var first = await Bookings(db).CreateBookingAsync(seed.Owner.Id, seed.Device.Id, start, 60, null, seed.Staff);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Bookings(db).CreateBookingAsync(seed.Other.Id, seed.Device.Id, start, 60, null, seed.Staff));

        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE station_bookings SET hold_expires_at_utc = now() - interval '1 minute' WHERE id = {first.Id}");
        db.ChangeTracker.Clear();
        var second = await Bookings(db).CreateBookingAsync(seed.Other.Id, seed.Device.Id, start, 60, null, seed.Staff);
        await Bookings(db).ConfirmBookingAsync(second.Id, seed.Staff);
        // The late payment for the expired hold cannot take the slot back.
        var late = await Assert.ThrowsAsync<InvalidOperationException>(() => Bookings(db).ConfirmBookingAsync(first.Id, seed.Staff));
        Assert.StartsWith("Cannot confirm", late.Message);

        // A PENDING booking created before holds existed (NULL expiry) keeps blocking: conservative.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO station_bookings (id, branch_id, customer_id, device_id, start_time_utc, duration_minutes, end_time_utc, status, created_by_user_id, created_at_utc, updated_at_utc)
            VALUES ({Guid.NewGuid()}, {seed.Device.BranchId}, {seed.Owner.Id}, {seed.Device.Id}, {start.AddHours(3)}, 60, {start.AddHours(4)}, 'PENDING', {seed.Staff}, now(), now())
            """);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Bookings(db).CreateBookingAsync(seed.Other.Id, seed.Device.Id, start.AddHours(3), 30, null, seed.Staff));
    });

    [BranchFoundationFact]
    public Task ConcurrentBookingsForTheSameSlot_ExactlyOneSucceeds() => InSchemaAsync(async (options, seed) =>
    {
        var start = Minute(DateTime.UtcNow.AddDays(3));
        var attempts = Enumerable.Range(0, 8).Select(async i =>
        {
            await using var db = new GamingCafeDbContext(options);
            try { await Bookings(db).CreateBookingAsync(i % 2 == 0 ? seed.Owner.Id : seed.Other.Id, seed.Device.Id, start.AddMinutes(i), 60, null, seed.Staff); return true; }
            catch (InvalidOperationException) { return false; }
        }).ToArray();
        var results = await Task.WhenAll(attempts);
        Assert.Equal(1, results.Count(r => r));
        await using var verify = new GamingCafeDbContext(options);
        Assert.Equal(1, await verify.StationBookings.CountAsync(b => b.DeviceId == seed.Device.Id));
    });

    [BranchFoundationFact]
    public Task ConcurrentBookingAndExtension_NeverLeaveAnOverlap() => InSchemaAsync(async (options, seed) =>
    {
        for (var round = 0; round < 5; round++)
        {
            await using (var reset = new GamingCafeDbContext(options))
            {
                await reset.Database.ExecuteSqlRawAsync("DELETE FROM station_bookings; DELETE FROM session_events; DELETE FROM session_invoices; DELETE FROM audit_logs; DELETE FROM gaming_sessions;");
            }
            var now = DateTime.UtcNow;
            var session = await StartAsync(options, seed, seed.Owner.Id, now, 60);
            var end = session.EndTimeUtc!.Value;
            var book = Task.Run(async () =>
            {
                await using var db = new GamingCafeDbContext(options);
                try { await Bookings(db).CreateBookingAsync(seed.Other.Id, seed.Device.Id, end.AddMinutes(10), 60, null, seed.Staff); return true; }
                catch (InvalidOperationException) { return false; }
            });
            var extend = Task.Run(async () =>
            {
                try { await ExtendAsync(options, seed, session.Id, 20); return true; }
                catch (SessionConflictException) { return false; }
            });
            var (booked, extended) = (await book, await extend);
            Assert.True(booked ^ extended, $"round {round}: exactly one of the competing writes must win (booked {booked}, extended {extended})");

            await using var verify = new GamingCafeDbContext(options);
            var stored = await verify.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
            var booking = await verify.StationBookings.AsNoTracking().SingleOrDefaultAsync(b => b.DeviceId == seed.Device.Id);
            if (booking != null)
                Assert.True(stored.EndTimeUtc!.Value.AddMinutes(StationOccupancyGuard.DefaultPreparationBufferMinutes) <= booking.StartTimeUtc,
                    "a booking may only exist when the session plus preparation ends before it");
        }
    });

    [BranchFoundationFact]
    public Task StationTransfer_RejectsATargetBookedBeforeTheRemainingTimeEnds_AndKeepsTheSession() => InSchemaAsync(async (options, seed) =>
    {
        var now = DateTime.UtcNow;
        var target = new Device { Id = Guid.NewGuid(), DeviceCode = $"TGT-{Guid.NewGuid():N}"[..16], DisplayName = "PC 2", RegistrationStatus = "APPROVED", DesiredKioskState = "LOCKED" };
        await using (var db = new GamingCafeDbContext(options)) { db.Devices.Add(target); await db.SaveChangesAsync(); }
        var session = await StartAsync(options, seed, seed.Owner.Id, now, 60);
        await using (var db = new GamingCafeDbContext(options))
        {
            var booking = await Bookings(db).CreateBookingAsync(seed.Other.Id, target.Id, now.AddMinutes(20), 60, null, seed.Staff);
            await Bookings(db).ConfirmBookingAsync(booking.Id, seed.Staff);
        }
        var tracker = new GamingCafe.Api.Hubs.DeviceConnectionTracker();
        tracker.Add("target-connection", target.Id);
        await using (var db = new GamingCafeDbContext(options))
        {
            var arena = new ArenaActionsService(db, new SessionTransferRaceTests.HubContextDouble(allowSends: false), tracker);
            var error = await Assert.ThrowsAsync<SessionConflictException>(() => arena.TransferSessionAsync(session.Id, target.Id, "Move", seed.Staff));
            Assert.Contains("does not fit on the destination", error.Message);
        }
        await using (var verify = new GamingCafeDbContext(options))
        {
            Assert.Equal(seed.Device.Id, (await verify.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id)).DeviceId);
            Assert.Equal(0, await verify.SessionTransfers.CountAsync());
            // Move the booking far enough out: the same transfer now fits.
            await verify.Database.ExecuteSqlInterpolatedAsync($"UPDATE station_bookings SET start_time_utc = start_time_utc + interval '60 minutes', end_time_utc = end_time_utc + interval '60 minutes' WHERE device_id = {target.Id}");
        }
        await using (var db = new GamingCafeDbContext(options))
        {
            var arena = new ArenaActionsService(db, new SessionTransferRaceTests.HubContextDouble(allowSends: true), tracker);
            await arena.TransferSessionAsync(session.Id, target.Id, "Move", seed.Staff);
        }
        await using (var after = new GamingCafeDbContext(options))
            Assert.Equal(target.Id, (await after.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id)).DeviceId);
    });

    [BranchFoundationFact]
    public Task CustomerExtensionRequest_BeyondTheReservationLimit_IsRefusedAtOnce_AndNothingIsStored() => InSchemaAsync(async (options, seed) =>
    {
        var now = DateTime.UtcNow;
        var session = await StartAsync(options, seed, seed.Owner.Id, now, 60);
        await using (var db = new GamingCafeDbContext(options))
        {
            var booking = await Bookings(db).CreateBookingAsync(seed.Other.Id, seed.Device.Id, session.EndTimeUtc!.Value.AddMinutes(20), 60, null, seed.Staff);
            await Bookings(db).ConfirmBookingAsync(booking.Id, seed.Staff);
        }
        async Task RequestAsync(int minutes)
        {
            await using var db = new GamingCafeDbContext(options);
            var tracked = await db.GamingSessions.SingleAsync(s => s.Id == session.Id);
            await new SessionRepository(db).AddExtensionRequestAsync(tracked, new SessionExtensionRequest
            {
                Id = Guid.NewGuid(), SessionId = tracked.Id, DeviceId = tracked.DeviceId, RequestedDurationMinutes = minutes,
                CalculatedAmount = 10, RequestStatus = "PENDING", RequestedAt = DateTime.UtcNow,
            });
        }
        var refused = await Assert.ThrowsAsync<SessionConflictException>(() => RequestAsync(30));
        Assert.Contains("up to 15 minutes", refused.Message);
        Assert.DoesNotContain("Next Customer", refused.Message);
        await RequestAsync(15);
        await using var verify = new GamingCafeDbContext(options);
        Assert.Equal(new[] { 15 }, await verify.SessionExtensionRequests.Where(r => r.SessionId == session.Id).Select(r => r.RequestedDurationMinutes).ToArrayAsync());
    });

    private static async Task<int> CountAsync(DbContextOptions<GamingCafeDbContext> options, Func<GamingCafeDbContext, Task<int>> query)
    {
        await using var db = new GamingCafeDbContext(options);
        return await query(db);
    }
}
