using GamingCafe.Api.Data;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

/// <summary>
/// Pure reservation/occupancy rules. Intervals are half-open [start, end): a session may end exactly at
/// (next booking start - preparation buffer), and back-to-back bookings do not overlap.
/// </summary>
public static class StationOccupancyRules
{
    public readonly record struct Interval(DateTime StartUtc, DateTime EndUtc);

    public static bool Overlaps(Interval a, Interval b) => a.StartUtc < b.EndUtc && b.StartUtc < a.EndUtc;

    /// <summary>
    /// Latest time an occupancy that already runs until <paramref name="currentEndUtc"/> may end: the start of the first
    /// blocking booking that has not ended by then, minus the preparation buffer. Null when nothing blocks.
    /// </summary>
    public static DateTime? LatestPermittedEnd(DateTime currentEndUtc, IEnumerable<Interval> blocking, TimeSpan buffer)
    {
        var next = blocking.Where(b => b.EndUtc > currentEndUtc).OrderBy(b => b.StartUtc).Select(b => (DateTime?)b.StartUtc).FirstOrDefault();
        return next is null ? null : next.Value - buffer;
    }

    /// <summary>Whole minutes an occupancy ending at <paramref name="currentEndUtc"/> may still be extended (0 when blocked).</summary>
    public static int MaxAdditionalMinutes(DateTime currentEndUtc, DateTime? latestPermittedEndUtc, int cap = 480)
    {
        if (latestPermittedEndUtc is null) return cap;
        var minutes = (int)Math.Floor((latestPermittedEndUtc.Value - currentEndUtc).TotalMinutes);
        return Math.Clamp(minutes, 0, cap);
    }

    /// <summary>A session occupying [start, end) also needs the preparation buffer before the next booking.</summary>
    public static Interval WithBuffer(Interval occupancy, TimeSpan buffer) => new(occupancy.StartUtc, occupancy.EndUtc + buffer);
}

public sealed record ExtensionLimit(
    DateTime CurrentEndUtc,
    DateTime? LatestPermittedEndUtc,
    int MaxAdditionalMinutes,
    int PreparationBufferMinutes,
    string? Restriction);

/// <summary>
/// Database enforcement of the occupancy rules. Every caller holds the per-station advisory lock
/// (<see cref="LockKey"/>) inside its transaction, so bookings, session starts and extensions of one station are
/// serialized: two concurrent writers can never both pass the check. CONFIRMED bookings are additionally protected by the
/// ex_station_bookings_confirmed_no_overlap exclusion constraint.
/// </summary>
public static class StationOccupancyGuard
{
    public const string PreparationBufferSetting = "booking.preparation_buffer_minutes";
    public const string PendingHoldSetting = "booking.pending_hold_minutes";
    public const int DefaultPreparationBufferMinutes = 5;
    public const int DefaultPendingHoldMinutes = 15;

    public static string LockKey(Guid deviceId) => $"occupancy:{deviceId}";

    public static async Task LockAsync(GamingCafeDbContext db, Guid deviceId, CancellationToken ct)
    {
        if (db.Database.IsNpgsql()) await DeviceWriteTransaction.LockAsync(db, LockKey(deviceId), ct);
    }

    public static async Task<int> ReadMinutesSettingAsync(GamingCafeDbContext db, string key, int fallback, int max, CancellationToken ct)
    {
        var raw = await db.SystemSettings.AsNoTracking().Where(s => s.SettingKey == key).Select(s => s.SettingValue).FirstOrDefaultAsync(ct);
        if (raw is null) return fallback;
        var text = raw.Trim().Trim('"');
        return int.TryParse(text, out var value) && value >= 0 && value <= max ? value : fallback;
    }

    public static Task<int> PreparationBufferMinutesAsync(GamingCafeDbContext db, CancellationToken ct) =>
        ReadMinutesSettingAsync(db, PreparationBufferSetting, DefaultPreparationBufferMinutes, 240, ct);

    public static Task<int> PendingHoldMinutesAsync(GamingCafeDbContext db, CancellationToken ct) =>
        ReadMinutesSettingAsync(db, PendingHoldSetting, DefaultPendingHoldMinutes, 1440, ct);

    /// <summary>
    /// Bookings that block the station at <paramref name="nowUtc"/>: CONFIRMED, or PENDING whose hold has not expired.
    /// A booking of <paramref name="ownCustomerId"/> never blocks that customer's own session (their reservation).
    /// </summary>
    public static IQueryable<StationBooking> BlockingBookings(GamingCafeDbContext db, Guid deviceId, DateTime nowUtc,
        Guid? ownCustomerId = null, Guid? excludeBookingId = null) =>
        db.StationBookings.AsNoTracking().Where(b =>
            b.DeviceId == deviceId &&
            (b.Status == "CONFIRMED" || (b.Status == "PENDING" && (b.HoldExpiresAtUtc == null || b.HoldExpiresAtUtc > nowUtc))) &&
            (ownCustomerId == null || b.CustomerId != ownCustomerId) &&
            (excludeBookingId == null || b.Id != excludeBookingId));

    private enum BookingSchema { None, WithoutHolds, Current }

    /// <summary>
    /// Which booking schema the connected database has, read from the catalogue without raising an error (a failed statement
    /// would abort the caller's transaction). A schema built from the legacy SQL scripts has no station_bookings table, so no
    /// bookings can conflict. A schema migrated before BookingOccupancyProtection has the table but no hold column: every
    /// PENDING booking then keeps blocking (the conservative pre-hold rule). Otherwise the full rules apply.
    /// </summary>
    private static async Task<BookingSchema> BookingSchemaAsync(GamingCafeDbContext db, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return BookingSchema.Current;
        var state = await db.Database.SqlQueryRaw<int>("""
            SELECT CASE
                WHEN to_regclass('station_bookings') IS NULL THEN 0
                WHEN EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = to_regclass('station_bookings')
                             AND attname = 'hold_expires_at_utc' AND NOT attisdropped) THEN 2
                ELSE 1 END AS "Value"
            """).SingleAsync(ct);
        return (BookingSchema)state;
    }

    private static async Task<List<StationOccupancyRules.Interval>> BlockingIntervalsAsync(GamingCafeDbContext db, Guid deviceId,
        DateTime nowUtc, DateTime fromUtc, Guid? ownCustomerId, CancellationToken ct)
    {
        var schema = await BookingSchemaAsync(db, ct);
        if (schema == BookingSchema.None) return [];
        var query = schema == BookingSchema.Current
            ? BlockingBookings(db, deviceId, nowUtc, ownCustomerId)
            : db.StationBookings.AsNoTracking().Where(b => b.DeviceId == deviceId && (b.Status == "CONFIRMED" || b.Status == "PENDING") &&
                (ownCustomerId == null || b.CustomerId != ownCustomerId));
        return (await query
            .Where(b => b.EndTimeUtc > fromUtc)
            .Select(b => new { b.StartTimeUtc, b.EndTimeUtc })
            .ToListAsync(ct))
            .Select(b => new StationOccupancyRules.Interval(DateTime.SpecifyKind(b.StartTimeUtc, DateTimeKind.Utc), DateTime.SpecifyKind(b.EndTimeUtc, DateTimeKind.Utc)))
            .ToList();
    }

    /// <summary>Refuses a session that would run into a booking (plus the preparation buffer) of another customer.</summary>
    public static async Task EnsureSessionFitsAsync(GamingCafeDbContext db, Guid deviceId, Guid? customerId, DateTime startUtc, DateTime endUtc, CancellationToken ct)
    {
        var buffer = TimeSpan.FromMinutes(await PreparationBufferMinutesAsync(db, ct));
        var occupancy = StationOccupancyRules.WithBuffer(new(startUtc, endUtc), buffer);
        var blocking = await BlockingIntervalsAsync(db, deviceId, startUtc, startUtc, customerId, ct);
        var conflict = blocking.Where(b => StationOccupancyRules.Overlaps(occupancy, b)).OrderBy(b => b.StartUtc).FirstOrDefault();
        if (conflict == default) return;
        if (conflict.StartUtc <= startUtc)
            throw new SessionConflictException("This station is reserved right now for another customer. Choose another station.");
        var latest = conflict.StartUtc - buffer;
        var minutes = Math.Max(0, (int)Math.Floor((latest - startUtc).TotalMinutes));
        throw new SessionConflictException(
            $"This station is reserved from {conflict.StartUtc:HH:mm} UTC. A session here can last at most {minutes} minutes " +
            $"(until {latest:HH:mm} UTC, including the {buffer.TotalMinutes:0}-minute preparation time). Choose a shorter duration or another station.");
    }

    /// <summary>
    /// Longest new session (minutes) that may start now on the station for this customer: 0 while another customer's
    /// booking is in progress, otherwise up to the next blocking booking minus the preparation buffer (null = no limit).
    /// </summary>
    public static async Task<int?> GetMaxNewSessionMinutesAsync(GamingCafeDbContext db, Guid deviceId, Guid? customerId, DateTime nowUtc, CancellationToken ct)
    {
        var buffer = TimeSpan.FromMinutes(await PreparationBufferMinutesAsync(db, ct));
        var blocking = await BlockingIntervalsAsync(db, deviceId, nowUtc, nowUtc, customerId, ct);
        if (blocking.Any(b => b.StartUtc <= nowUtc)) return 0;
        var latest = StationOccupancyRules.LatestPermittedEnd(nowUtc, blocking, buffer);
        return latest is null ? null : Math.Max(0, (int)Math.Floor((latest.Value - nowUtc).TotalMinutes));
    }

    /// <summary>How far an active or paused session may be extended without running into another customer's booking.</summary>
    public static async Task<ExtensionLimit> GetExtensionLimitAsync(GamingCafeDbContext db, GamingSession session, DateTime nowUtc, CancellationToken ct)
    {
        var bufferMinutes = await PreparationBufferMinutesAsync(db, ct);
        var currentEnd = CurrentOccupancyEnd(session, nowUtc);
        var blocking = await BlockingIntervalsAsync(db, session.DeviceId, nowUtc, currentEnd, session.CustomerId, ct);
        var latest = StationOccupancyRules.LatestPermittedEnd(currentEnd, blocking, TimeSpan.FromMinutes(bufferMinutes));
        var max = StationOccupancyRules.MaxAdditionalMinutes(currentEnd, latest);
        string? restriction = latest is null ? null : max == 0
            ? "This station is reserved after your session; it cannot be extended. Ask staff about another station."
            : $"This station is reserved after your session; you can extend by up to {max} minutes.";
        return new ExtensionLimit(currentEnd, latest, max, bufferMinutes, restriction);
    }

    /// <summary>Refuses an extension beyond the latest permitted end. Called under the station lock before anything is charged.</summary>
    public static async Task EnsureExtensionFitsAsync(GamingCafeDbContext db, GamingSession session, int additionalMinutes, DateTime nowUtc, CancellationToken ct)
    {
        var limit = await GetExtensionLimitAsync(db, session, nowUtc, ct);
        if (additionalMinutes <= limit.MaxAdditionalMinutes) return;
        throw new SessionConflictException(limit.MaxAdditionalMinutes == 0
            ? "The station is reserved after this session, so it cannot be extended. Nothing was charged."
            : $"The station is reserved after this session: it can be extended by at most {limit.MaxAdditionalMinutes} minutes " +
              $"(until {limit.LatestPermittedEndUtc:HH:mm} UTC). Nothing was charged.");
    }

    /// <summary>
    /// Final check of an extension under the station lock, right before it is saved: the session's new end (plus the
    /// preparation buffer) must not reach another customer's blocking booking. Throws before anything is written.
    /// </summary>
    public static async Task EnsureExtendedEndFitsAsync(GamingCafeDbContext db, GamingSession session, DateTime nowUtc, CancellationToken ct)
    {
        var buffer = TimeSpan.FromMinutes(await PreparationBufferMinutesAsync(db, ct));
        var newEnd = CurrentOccupancyEnd(session, nowUtc);
        var occupancy = StationOccupancyRules.WithBuffer(new(nowUtc, newEnd), buffer);
        var blocking = await BlockingIntervalsAsync(db, session.DeviceId, nowUtc, nowUtc, session.CustomerId, ct);
        var conflict = blocking.Where(b => StationOccupancyRules.Overlaps(occupancy, b)).OrderBy(b => b.StartUtc).FirstOrDefault();
        if (conflict == default) return;
        throw new SessionConflictException(
            $"The station is reserved from {conflict.StartUtc:HH:mm} UTC; this session can run until {conflict.StartUtc - buffer:HH:mm} UTC at most " +
            $"({buffer.TotalMinutes:0} minutes preparation). The extension was rejected and nothing was charged.");
    }

    /// <summary>
    /// Refuses a booking that overlaps a blocking booking or the remaining time of an active/paused session (plus the
    /// preparation buffer). A paid session is never shortened to make room for a booking.
    /// </summary>
    public static async Task EnsureBookingFitsAsync(GamingCafeDbContext db, Guid deviceId, DateTime startUtc, DateTime endUtc, Guid? excludeBookingId,
        bool confirmedOnly, DateTime nowUtc, CancellationToken ct)
    {
        if (endUtc <= startUtc) throw new ArgumentException("The booking must end after it starts.");
        var bookings = BlockingBookings(db, deviceId, nowUtc, excludeBookingId: excludeBookingId);
        if (confirmedOnly) bookings = bookings.Where(b => b.Status == "CONFIRMED");
        if (await bookings.AnyAsync(b => b.StartTimeUtc < endUtc && b.EndTimeUtc > startUtc, ct))
            throw new InvalidOperationException("Selected station already has an overlapping booking in this time window.");

        var buffer = TimeSpan.FromMinutes(await PreparationBufferMinutesAsync(db, ct));
        var sessions = await db.GamingSessions.AsNoTracking()
            .Where(s => s.DeviceId == deviceId && (s.SessionStatus == SessionStatuses.Active || s.SessionStatus == SessionStatuses.Paused))
            .ToListAsync(ct);
        foreach (var session in sessions)
        {
            var occupancy = StationOccupancyRules.WithBuffer(new(session.StartTimeUtc ?? nowUtc, CurrentOccupancyEnd(session, nowUtc)), buffer);
            if (StationOccupancyRules.Overlaps(occupancy, new(startUtc, endUtc)))
                throw new InvalidOperationException(
                    $"The station is in use until {occupancy.EndUtc - buffer:HH:mm} UTC (plus {buffer.TotalMinutes:0} minutes preparation). " +
                    $"Book from {occupancy.EndUtc:HH:mm} UTC or choose another station.");
        }
    }

    /// <summary>When the station becomes free: the end of an active session, or now + remaining time for a paused one.</summary>
    public static DateTime CurrentOccupancyEnd(GamingSession session, DateTime nowUtc)
    {
        var end = session.EndTimeUtc.HasValue ? DateTime.SpecifyKind(session.EndTimeUtc.Value, DateTimeKind.Utc) : nowUtc;
        if (session.SessionStatus == SessionStatuses.Paused)
        {
            var remaining = Math.Max(0L, (long)session.AllocatedDurationMinutes * 60 - session.ElapsedSeconds);
            end = nowUtc.AddSeconds(remaining);
        }
        return end < nowUtc ? nowUtc : end;
    }
}
