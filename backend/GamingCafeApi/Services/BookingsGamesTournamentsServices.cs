using System.Data;
using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Shared.DTOs;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

public sealed record BookingConflictSlotDto(
    string Source,
    Guid ReferenceId,
    Guid DeviceId,
    string Status,
    DateTime StartTimeUtc,
    DateTime EndTimeUtc,
    string? CustomerName);

public sealed record StationAvailabilityDto(
    Guid DeviceId,
    string DeviceCode,
    string DisplayName,
    bool IsMaintenance,
    bool Available,
    string? UnavailableReason,
    IReadOnlyList<BookingConflictSlotDto> Conflicts);

public sealed record BookingAvailabilityResponseDto(
    DateTime StartTimeUtc,
    DateTime EndTimeUtc,
    int DurationMinutes,
    IReadOnlyList<StationAvailabilityDto> Stations);

public sealed class BookingConflictException(string message, IReadOnlyList<BookingConflictSlotDto> conflicts)
    : InvalidOperationException(message)
{
    public IReadOnlyList<BookingConflictSlotDto> Conflicts { get; } = conflicts;
}

public sealed class BookingService(GamingCafeDbContext db, IGamingSessionService sessionService, SessionPostCommitActions? postCommit = null)
{
    public async Task<List<StationBooking>> ListBookingsAsync(
        string? status,
        DateTime? fromUtc,
        DateTime? toUtc,
        Guid? deviceId = null,
        Guid? customerId = null,
        CancellationToken ct = default)
    {
        var query = db.StationBookings.AsNoTracking().Include(b => b.Customer).Include(b => b.Device).AsQueryable();
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(b => b.Status == status.Trim().ToUpperInvariant());
        if (fromUtc.HasValue) query = query.Where(b => b.EndTimeUtc >= fromUtc.Value);
        if (toUtc.HasValue) query = query.Where(b => b.StartTimeUtc <= toUtc.Value);
        if (deviceId.HasValue) query = query.Where(b => b.DeviceId == deviceId.Value);
        if (customerId.HasValue) query = query.Where(b => b.CustomerId == customerId.Value);
        return await query.OrderByDescending(b => b.StartTimeUtc).Take(200).ToListAsync(ct);
    }

    public async Task<BookingAvailabilityResponseDto> CheckAvailabilityAsync(
        DateTime startTimeUtc,
        int durationMinutes,
        Guid? deviceId = null,
        Guid? excludeBookingId = null,
        CancellationToken ct = default)
    {
        if (durationMinutes <= 0 || durationMinutes > 1440)
            throw new ArgumentException("Duration must be between 1 and 1440 minutes.");

        var start = NormalizeUtc(startTimeUtc);
        var end = start.AddMinutes(durationMinutes);

        var devicesQuery = db.Devices.AsNoTracking()
            .Where(d => d.RegistrationStatus == "APPROVED");
        if (deviceId.HasValue)
            devicesQuery = devicesQuery.Where(d => d.Id == deviceId.Value);

        var devices = await devicesQuery
            .OrderBy(d => d.DisplayName)
            .ThenBy(d => d.DeviceCode)
            .ToListAsync(ct);

        if (deviceId.HasValue && devices.Count == 0)
            throw new KeyNotFoundException("Approved gaming station not found.");

        var deviceIds = devices.Select(d => d.Id).ToList();
        var conflictsByDevice = await FindConflictsByDeviceAsync(deviceIds, start, end, excludeBookingId, ct);

        var stations = devices.Select(d =>
        {
            conflictsByDevice.TryGetValue(d.Id, out var conflicts);
            conflicts ??= [];
            var available = !d.IsMaintenance && conflicts.Count == 0;
            string? reason = d.IsMaintenance
                ? "Station is in maintenance mode."
                : conflicts.Count > 0
                    ? FormatConflictMessage(conflicts[0])
                    : null;
            return new StationAvailabilityDto(
                d.Id,
                d.DeviceCode,
                string.IsNullOrWhiteSpace(d.DisplayName) ? d.DeviceCode : d.DisplayName,
                d.IsMaintenance,
                available,
                reason,
                conflicts);
        }).ToList();

        return new BookingAvailabilityResponseDto(start, end, durationMinutes, stations);
    }

    public Task<StationBooking> CreateBookingAsync(Guid customerId, Guid deviceId, DateTime startTimeUtc, int durationMinutes, string? notes, Guid userId, CancellationToken ct = default)
    {
        if (durationMinutes <= 0 || durationMinutes > 1440)
            throw new ArgumentException("Duration must be between 1 and 1440 minutes.");
        var start = NormalizeUtc(startTimeUtc);
        if (start < DateTime.UtcNow.AddMinutes(-5))
            throw new ArgumentException("Booking start time cannot be in the past.");
        var end = start.AddMinutes(durationMinutes);

        return ExecuteBookingWriteAsync([deviceId], async token =>
        {
            if (!await db.Customers.AnyAsync(c => c.Id == customerId && c.IsActive, token))
                throw new KeyNotFoundException("Active customer not found.");
            var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == deviceId && d.RegistrationStatus == "APPROVED", token)
                ?? throw new KeyNotFoundException("Approved gaming station not found.");
            if (device.IsMaintenance)
                throw new InvalidOperationException("Station is in maintenance mode.");

            var conflicts = await FindDeviceConflictsAsync(deviceId, start, end, excludeBookingId: null, token);
            if (conflicts.Count > 0)
                throw new BookingConflictException(FormatConflictMessage(conflicts[0]), conflicts);

            var now = DateTime.UtcNow;
            var booking = new StationBooking
            {
                Id = Guid.NewGuid(),
                CustomerId = customerId,
                DeviceId = deviceId,
                StartTimeUtc = start,
                DurationMinutes = durationMinutes,
                EndTimeUtc = end,
                Status = "PENDING",
                Notes = TrimNotes(notes),
                CreatedByUserId = userId,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            db.StationBookings.Add(booking);
            db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "BOOKING_CREATED", TargetType = "StationBooking", TargetId = booking.Id, Details = JsonSerializer.Serialize(new { customerId, deviceId, start, durationMinutes }), OccurredAt = now });
            await db.SaveChangesAsync(token);
            return await LoadBookingAsync(booking.Id, token);
        }, ct);
    }

    public async Task<StationBooking> UpdateBookingAsync(
        Guid bookingId,
        Guid customerId,
        Guid deviceId,
        DateTime startTimeUtc,
        int durationMinutes,
        string? notes,
        Guid userId,
        CancellationToken ct = default)
    {
        if (durationMinutes <= 0 || durationMinutes > 1440)
            throw new ArgumentException("Duration must be between 1 and 1440 minutes.");
        var start = NormalizeUtc(startTimeUtc);
        if (start < DateTime.UtcNow.AddMinutes(-5))
            throw new ArgumentException("Booking start time cannot be in the past.");
        var end = start.AddMinutes(durationMinutes);

        var existingDeviceId = await db.StationBookings.AsNoTracking()
            .Where(b => b.Id == bookingId)
            .Select(b => (Guid?)b.DeviceId)
            .FirstOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException("Booking not found.");

        return await ExecuteBookingWriteAsync([existingDeviceId, deviceId], async token =>
        {
            var booking = await LoadBookingForWriteAsync(bookingId, token);
            if (booking.DeviceId != existingDeviceId)
                throw new InvalidOperationException("Booking station changed. Refresh and retry.");
            if (booking.Status is not ("PENDING" or "CONFIRMED"))
                throw new InvalidOperationException("Only pending or confirmed bookings can be modified.");

            if (!await db.Customers.AnyAsync(c => c.Id == customerId && c.IsActive, token))
                throw new KeyNotFoundException("Active customer not found.");
            var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == deviceId && d.RegistrationStatus == "APPROVED", token)
                ?? throw new KeyNotFoundException("Approved gaming station not found.");
            if (device.IsMaintenance)
                throw new InvalidOperationException("Station is in maintenance mode.");

            var conflicts = await FindDeviceConflictsAsync(deviceId, start, end, excludeBookingId: booking.Id, token);
            if (conflicts.Count > 0)
                throw new BookingConflictException(FormatConflictMessage(conflicts[0]), conflicts);

            var now = DateTime.UtcNow;
            booking.CustomerId = customerId;
            booking.DeviceId = deviceId;
            booking.StartTimeUtc = start;
            booking.DurationMinutes = durationMinutes;
            booking.EndTimeUtc = end;
            booking.Notes = TrimNotes(notes);
            booking.UpdatedAtUtc = now;

            db.AuditLogs.Add(new AuditLog
            {
                UserId = userId,
                Action = "BOOKING_UPDATED",
                TargetType = "StationBooking",
                TargetId = booking.Id,
                Details = JsonSerializer.Serialize(new { customerId, deviceId, start, durationMinutes }),
                OccurredAt = now
            });
            await db.SaveChangesAsync(token);
            return await LoadBookingAsync(booking.Id, token);
        }, ct);
    }

    public async Task<StationBooking> ConfirmBookingAsync(Guid bookingId, Guid userId, CancellationToken ct = default)
    {
        var targetDeviceId = await db.StationBookings.AsNoTracking()
            .Where(b => b.Id == bookingId)
            .Select(b => (Guid?)b.DeviceId)
            .FirstOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException("Booking not found.");

        return await ExecuteBookingWriteAsync([targetDeviceId], async token =>
        {
            var booking = await LoadBookingForWriteAsync(bookingId, token);
            if (booking.DeviceId != targetDeviceId)
                throw new InvalidOperationException("Booking station changed. Refresh and retry.");
            if (booking.Status != "PENDING")
                throw new InvalidOperationException("Only pending bookings can be confirmed.");

            var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == booking.DeviceId && d.RegistrationStatus == "APPROVED", token)
                ?? throw new KeyNotFoundException("Approved gaming station not found.");
            if (device.IsMaintenance)
                throw new InvalidOperationException("Station is in maintenance mode.");

            var conflicts = await FindDeviceConflictsAsync(booking.DeviceId, booking.StartTimeUtc, booking.EndTimeUtc, excludeBookingId: booking.Id, token);
            if (conflicts.Count > 0)
                throw new BookingConflictException($"Cannot confirm: {FormatConflictMessage(conflicts[0])}", conflicts);

            booking.Status = "CONFIRMED";
            booking.UpdatedAtUtc = DateTime.UtcNow;
            db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "BOOKING_CONFIRMED", TargetType = "StationBooking", TargetId = booking.Id, OccurredAt = booking.UpdatedAtUtc });
            await db.SaveChangesAsync(token);
            return await LoadBookingAsync(booking.Id, token);
        }, ct);
    }

    public Task<StationBooking> CancelBookingAsync(Guid bookingId, string? reason, Guid userId, CancellationToken ct = default) =>
        ExecuteBookingWriteAsync([], async token =>
        {
            var booking = await LoadBookingForWriteAsync(bookingId, token);
            if (booking.Status is "CANCELLED" or "CONVERTED")
                throw new InvalidOperationException("Booking cannot be cancelled in its current state.");

            booking.Status = "CANCELLED";
            booking.UpdatedAtUtc = DateTime.UtcNow;
            if (!string.IsNullOrWhiteSpace(reason)) booking.Notes = TrimNotes($"{booking.Notes} [Cancelled: {reason.Trim()}]");
            db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "BOOKING_CANCELLED", TargetType = "StationBooking", TargetId = booking.Id, Details = JsonSerializer.Serialize(new { reason }), OccurredAt = booking.UpdatedAtUtc });
            await db.SaveChangesAsync(token);
            return await LoadBookingAsync(booking.Id, token);
        }, ct);

    public async Task<(StationBooking Booking, GamingSessionDto Session)> ConvertToSessionAsync(Guid bookingId, Guid userId, CancellationToken ct = default)
    {
        postCommit?.Begin();
        try
        {
            var result = await ExecuteBookingWriteAsync([], token => ConvertBookingAsync(bookingId, userId, token), ct);
            if (postCommit != null) await postCommit.RunAsync();
            return result;
        }
        finally
        {
            postCommit?.Discard();
        }
    }

    private async Task<(StationBooking Booking, GamingSessionDto Session)> ConvertBookingAsync(Guid bookingId, Guid userId, CancellationToken ct)
    {
        var booking = await LoadBookingForWriteAsync(bookingId, ct);
        if (booking.Status != "CONFIRMED")
            throw new InvalidOperationException("Only confirmed bookings can be converted into a gaming session.");

        await db.Entry(booking).Reference(b => b.Customer).LoadAsync(ct);
        var session = await sessionService.StartSessionAsync(new StartSessionRequestDto
        {
            DeviceId = booking.DeviceId,
            CustomerId = booking.CustomerId,
            CustomerName = booking.Customer?.Name ?? "Booked Guest",
            CustomerPhone = booking.Customer?.Phone,
            PricingType = "HOURLY",
            DurationMinutes = booking.DurationMinutes,
            Notes = $"Converted from booking {booking.Id}"
        }, userId, ct);

        booking.Status = "CONVERTED";
        booking.ConvertedSessionId = session.Id;
        booking.UpdatedAtUtc = DateTime.UtcNow;
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "BOOKING_CONVERTED_TO_SESSION", TargetType = "StationBooking", TargetId = booking.Id, Details = JsonSerializer.Serialize(new { sessionId = session.Id }), OccurredAt = booking.UpdatedAtUtc });
        await db.SaveChangesAsync(ct);
        return (await LoadBookingAsync(booking.Id, ct), session);
    }

    private async Task<StationBooking> LoadBookingForWriteAsync(Guid id, CancellationToken ct)
    {
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM station_bookings WHERE id = {id} FOR UPDATE", ct);

        return await db.StationBookings.FirstOrDefaultAsync(b => b.Id == id, ct)
            ?? throw new KeyNotFoundException("Booking not found.");
    }

    private async Task<StationBooking> LoadBookingAsync(Guid id, CancellationToken ct) =>
        await db.StationBookings.AsNoTracking()
            .Include(b => b.Customer)
            .Include(b => b.Device)
            .FirstAsync(b => b.Id == id, ct);

    private async Task<List<BookingConflictSlotDto>> FindDeviceConflictsAsync(
        Guid deviceId,
        DateTime start,
        DateTime end,
        Guid? excludeBookingId,
        CancellationToken ct)
    {
        var map = await FindConflictsByDeviceAsync([deviceId], start, end, excludeBookingId, ct);
        return map.TryGetValue(deviceId, out var list) ? list : [];
    }

    private async Task<Dictionary<Guid, List<BookingConflictSlotDto>>> FindConflictsByDeviceAsync(
        IReadOnlyCollection<Guid> deviceIds,
        DateTime start,
        DateTime end,
        Guid? excludeBookingId,
        CancellationToken ct)
    {
        if (deviceIds.Count == 0) return [];

        var bookingQuery = db.StationBookings.AsNoTracking()
            .Include(b => b.Customer)
            .Where(b => deviceIds.Contains(b.DeviceId) &&
                        (b.Status == "PENDING" || b.Status == "CONFIRMED") &&
                        b.StartTimeUtc < end &&
                        b.EndTimeUtc > start);
        if (excludeBookingId.HasValue)
            bookingQuery = bookingQuery.Where(b => b.Id != excludeBookingId.Value);

        var overlappingBookings = await bookingQuery
            .OrderBy(b => b.StartTimeUtc)
            .ToListAsync(ct);

        var activeSessions = await db.GamingSessions.AsNoTracking()
            .Where(s => deviceIds.Contains(s.DeviceId) &&
                        (s.SessionStatus == "ACTIVE" || s.SessionStatus == "PAUSED"))
            .ToListAsync(ct);

        var result = new Dictionary<Guid, List<BookingConflictSlotDto>>();
        foreach (var b in overlappingBookings)
        {
            if (!result.TryGetValue(b.DeviceId, out var list))
            {
                list = [];
                result[b.DeviceId] = list;
            }
            list.Add(new BookingConflictSlotDto(
                "BOOKING",
                b.Id,
                b.DeviceId,
                b.Status,
                b.StartTimeUtc,
                b.EndTimeUtc,
                b.Customer?.Name));
        }

        foreach (var s in activeSessions)
        {
            var sStart = s.StartTimeUtc ?? s.CreatedAt;
            var sEnd = s.EndTimeUtc ?? sStart.AddMinutes(Math.Max(1, s.AllocatedDurationMinutes));
            if (sStart < end && sEnd > start)
            {
                if (!result.TryGetValue(s.DeviceId, out var list))
                {
                    list = [];
                    result[s.DeviceId] = list;
                }
                list.Add(new BookingConflictSlotDto(
                    "ACTIVE_SESSION",
                    s.Id,
                    s.DeviceId,
                    s.SessionStatus,
                    sStart,
                    sEnd,
                    s.CustomerName));
            }
        }

        return result;
    }

    private async Task<T> ExecuteBookingWriteAsync<T>(
        IEnumerable<Guid> deviceIds,
        Func<CancellationToken, Task<T>> operation,
        CancellationToken ct)
    {
        if (!db.Database.IsNpgsql() || db.Database.CurrentTransaction != null)
            return await operation(ct);

        var orderedIds = deviceIds.Distinct().OrderBy(id => id).ToList();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            foreach (var id in orderedIds)
            {
                var lockKey = $"gcms_booking:{id:D}";
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({lockKey}))", ct);
            }

            var result = await operation(ct);
            await tx.CommitAsync(ct);
            return result;
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    private static DateTime NormalizeUtc(DateTime value) =>
        value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };

    private static string? TrimNotes(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes)) return null;
        var trimmed = notes.Trim();
        return trimmed.Length > 400 ? trimmed[..400] : trimmed;
    }

    private static string FormatConflictMessage(BookingConflictSlotDto conflict) =>
        conflict.Source == "ACTIVE_SESSION"
            ? $"Selected station has an active gaming session until {conflict.EndTimeUtc:HH:mm} UTC."
            : $"Selected station already has a {conflict.Status.ToLowerInvariant()} booking from {conflict.StartTimeUtc:HH:mm} to {conflict.EndTimeUtc:HH:mm} UTC.";
}

public sealed class GameLibraryService(GamingCafeDbContext db)
{
    public async Task<List<Game>> ListGamesAsync(string? search, string? category, bool? availableOnly, CancellationToken ct = default)
    {
        var query = db.Games.AsNoTracking().Include(g => g.SupportedDevices).ThenInclude(gd => gd.Device).AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(g => g.Title.ToLower().Contains(term) || (g.Publisher != null && g.Publisher.ToLower().Contains(term)));
        }
        if (!string.IsNullOrWhiteSpace(category)) query = query.Where(g => g.Category == category.Trim());
        if (availableOnly == true) query = query.Where(g => g.IsAvailable);
        return await query.OrderBy(g => g.Title).Take(200).ToListAsync(ct);
    }

    public async Task<Game> CreateGameAsync(string title, string category, string? publisher, bool isAvailable, List<Guid> deviceIds, Guid userId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(category))
            throw new ArgumentException("Game title and category are required.");

        var now = DateTime.UtcNow;
        var game = new Game
        {
            Id = Guid.NewGuid(),
            Title = title.Trim(),
            Category = category.Trim(),
            Publisher = string.IsNullOrWhiteSpace(publisher) ? null : publisher.Trim(),
            IsAvailable = isAvailable,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        foreach (var dId in (deviceIds ?? []).Distinct())
        {
            if (await db.Devices.AnyAsync(d => d.Id == dId && d.RegistrationStatus == "APPROVED", ct))
                game.SupportedDevices.Add(new GameDevice { GameId = game.Id, DeviceId = dId });
        }
        db.Games.Add(game);
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "GAME_CREATED", TargetType = "Game", TargetId = game.Id, Details = JsonSerializer.Serialize(new { game.Title, game.Category }), OccurredAt = now });
        await db.SaveChangesAsync(ct);
        return game;
    }

    public async Task<Game> UpdateGameAsync(Guid gameId, string title, string category, string? publisher, bool isAvailable, List<Guid> deviceIds, Guid userId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(category))
            throw new ArgumentException("Game title and category are required.");
        var game = await db.Games.Include(g => g.SupportedDevices).FirstOrDefaultAsync(g => g.Id == gameId, ct)
            ?? throw new KeyNotFoundException("Game not found.");

        game.Title = title.Trim();
        game.Category = category.Trim();
        game.Publisher = string.IsNullOrWhiteSpace(publisher) ? null : publisher.Trim();
        game.IsAvailable = isAvailable;
        game.UpdatedAtUtc = DateTime.UtcNow;

        db.GameDevices.RemoveRange(game.SupportedDevices);
        foreach (var dId in (deviceIds ?? []).Distinct())
        {
            if (await db.Devices.AnyAsync(d => d.Id == dId && d.RegistrationStatus == "APPROVED", ct))
                db.GameDevices.Add(new GameDevice { GameId = game.Id, DeviceId = dId });
        }

        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "GAME_UPDATED", TargetType = "Game", TargetId = game.Id, OccurredAt = game.UpdatedAtUtc });
        await db.SaveChangesAsync(ct);
        return game;
    }
}

public sealed class TournamentService(GamingCafeDbContext db)
{
    public Task<List<Tournament>> ListTournamentsAsync(CancellationToken ct = default) =>
        db.Tournaments.AsNoTracking().Include(t => t.Game).Include(t => t.Participants)
            .OrderByDescending(t => t.ScheduledAtUtc).Take(100).ToListAsync(ct);

    public async Task<Tournament> CreateTournamentAsync(string name, Guid gameId, DateTime scheduledAtUtc, int maxParticipants, Guid userId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Tournament name is required.");
        if (maxParticipants <= 0) throw new ArgumentException("Participant limit must be positive.");
        if (!await db.Games.AnyAsync(g => g.Id == gameId, ct))
            throw new KeyNotFoundException("Game not found.");

        var now = DateTime.UtcNow;
        var tournament = new Tournament
        {
            Id = Guid.NewGuid(),
            Name = name.Trim(),
            GameId = gameId,
            ScheduledAtUtc = scheduledAtUtc.Kind == DateTimeKind.Utc ? scheduledAtUtc : scheduledAtUtc.ToUniversalTime(),
            MaxParticipants = maxParticipants,
            Status = "OPEN",
            CreatedByUserId = userId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        db.Tournaments.Add(tournament);
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "TOURNAMENT_CREATED", TargetType = "Tournament", TargetId = tournament.Id, Details = JsonSerializer.Serialize(new { tournament.Name, tournament.MaxParticipants }), OccurredAt = now });
        await db.SaveChangesAsync(ct);
        return tournament;
    }

    public async Task<TournamentParticipant> RegisterParticipantAsync(Guid tournamentId, Guid? customerId, string participantName, Guid userId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(participantName)) throw new ArgumentException("Participant name is required.");
        var tournament = await db.Tournaments.Include(t => t.Participants).FirstOrDefaultAsync(t => t.Id == tournamentId, ct)
            ?? throw new KeyNotFoundException("Tournament not found.");
        if (tournament.Status is not ("SCHEDULED" or "OPEN"))
            throw new InvalidOperationException("Tournament registration is closed.");
        if (tournament.Participants.Count >= tournament.MaxParticipants)
            throw new InvalidOperationException("Tournament has reached its participant limit.");

        var participant = new TournamentParticipant
        {
            Id = Guid.NewGuid(),
            TournamentId = tournament.Id,
            CustomerId = customerId,
            ParticipantName = participantName.Trim(),
            RegisteredAtUtc = DateTime.UtcNow
        };
        db.TournamentParticipants.Add(participant);
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "TOURNAMENT_PARTICIPANT_REGISTERED", TargetType = "Tournament", TargetId = tournament.Id, Details = JsonSerializer.Serialize(new { participant.ParticipantName }), OccurredAt = participant.RegisteredAtUtc });
        await db.SaveChangesAsync(ct);
        return participant;
    }

    public async Task RemoveParticipantAsync(Guid tournamentId, Guid participantId, Guid userId, CancellationToken ct = default)
    {
        var participant = await db.TournamentParticipants.FirstOrDefaultAsync(p => p.Id == participantId && p.TournamentId == tournamentId, ct)
            ?? throw new KeyNotFoundException("Participant not found.");
        db.TournamentParticipants.Remove(participant);
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "TOURNAMENT_PARTICIPANT_REMOVED", TargetType = "Tournament", TargetId = tournamentId, Details = JsonSerializer.Serialize(new { participant.ParticipantName }), OccurredAt = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
    }

    public async Task<Tournament> UpdateStatusAsync(Guid tournamentId, string status, Guid userId, CancellationToken ct = default)
    {
        var normalized = (status ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized is not ("SCHEDULED" or "OPEN" or "IN_PROGRESS" or "COMPLETED" or "CANCELLED"))
            throw new ArgumentException("Invalid tournament status.");
        var tournament = await db.Tournaments.FirstOrDefaultAsync(t => t.Id == tournamentId, ct)
            ?? throw new KeyNotFoundException("Tournament not found.");
        tournament.Status = normalized;
        tournament.UpdatedAtUtc = DateTime.UtcNow;
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "TOURNAMENT_STATUS_UPDATED", TargetType = "Tournament", TargetId = tournament.Id, Details = JsonSerializer.Serialize(new { normalized }), OccurredAt = tournament.UpdatedAtUtc });
        await db.SaveChangesAsync(ct);
        return tournament;
    }

    public async Task<Tournament> RecordResultAsync(Guid tournamentId, Guid? winnerParticipantId, string? resultNotes, Guid userId, CancellationToken ct = default)
    {
        var tournament = await db.Tournaments.Include(t => t.Participants).FirstOrDefaultAsync(t => t.Id == tournamentId, ct)
            ?? throw new KeyNotFoundException("Tournament not found.");
        if (winnerParticipantId.HasValue && tournament.Participants.All(p => p.Id != winnerParticipantId.Value))
            throw new ArgumentException("Winner must be a registered participant of this tournament.");

        tournament.WinnerParticipantId = winnerParticipantId;
        tournament.ResultNotes = resultNotes?.Trim();
        tournament.Status = "COMPLETED";
        tournament.UpdatedAtUtc = DateTime.UtcNow;
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "TOURNAMENT_RESULT_RECORDED", TargetType = "Tournament", TargetId = tournament.Id, Details = JsonSerializer.Serialize(new { winnerParticipantId, tournament.ResultNotes }), OccurredAt = tournament.UpdatedAtUtc });
        await db.SaveChangesAsync(ct);
        return tournament;
    }
}
