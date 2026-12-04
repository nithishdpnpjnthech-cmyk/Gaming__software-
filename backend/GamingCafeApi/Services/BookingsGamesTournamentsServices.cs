using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Shared.DTOs;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

public sealed class BookingService(GamingCafeDbContext db, IGamingSessionService sessionService)
{
    public async Task<List<StationBooking>> ListBookingsAsync(string? status, DateTime? fromUtc, DateTime? toUtc, CancellationToken ct = default)
    {
        var query = db.StationBookings.AsNoTracking().Include(b => b.Customer).Include(b => b.Device).AsQueryable();
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(b => b.Status == status.Trim().ToUpperInvariant());
        if (fromUtc.HasValue) query = query.Where(b => b.EndTimeUtc >= fromUtc.Value);
        if (toUtc.HasValue) query = query.Where(b => b.StartTimeUtc <= toUtc.Value);
        return await query.OrderByDescending(b => b.StartTimeUtc).Take(200).ToListAsync(ct);
    }

    public async Task<StationBooking> CreateBookingAsync(Guid customerId, Guid deviceId, DateTime startTimeUtc, int durationMinutes, string? notes, Guid userId, CancellationToken ct = default)
    {
        if (durationMinutes <= 0) throw new ArgumentException("Duration must be positive.");
        var start = startTimeUtc.Kind == DateTimeKind.Utc ? startTimeUtc : startTimeUtc.ToUniversalTime();
        var end = start.AddMinutes(durationMinutes);

        if (!await db.Customers.AnyAsync(c => c.Id == customerId && c.IsActive, ct))
            throw new KeyNotFoundException("Active customer not found.");
        var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == deviceId && d.RegistrationStatus == "APPROVED", ct)
            ?? throw new KeyNotFoundException("Approved gaming station not found.");
        if (device.IsMaintenance)
            throw new InvalidOperationException("Station is in maintenance mode.");

        bool overlaps = await db.StationBookings.AnyAsync(b =>
            b.DeviceId == deviceId &&
            (b.Status == "CONFIRMED" || b.Status == "PENDING") &&
            b.StartTimeUtc < end && b.EndTimeUtc > start, ct);
        if (overlaps)
            throw new InvalidOperationException("Selected station already has an overlapping booking in this time window.");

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
            Notes = notes?.Trim(),
            CreatedByUserId = userId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        db.StationBookings.Add(booking);
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "BOOKING_CREATED", TargetType = "StationBooking", TargetId = booking.Id, Details = JsonSerializer.Serialize(new { deviceId, start, durationMinutes }), OccurredAt = now });
        await db.SaveChangesAsync(ct);
        return booking;
    }

    public async Task<StationBooking> ConfirmBookingAsync(Guid bookingId, Guid userId, CancellationToken ct = default)
    {
        var booking = await db.StationBookings.FirstOrDefaultAsync(b => b.Id == bookingId, ct)
            ?? throw new KeyNotFoundException("Booking not found.");
        if (booking.Status != "PENDING")
            throw new InvalidOperationException("Only pending bookings can be confirmed.");

        bool overlapsConfirmed = await db.StationBookings.AnyAsync(b =>
            b.Id != booking.Id && b.DeviceId == booking.DeviceId && b.Status == "CONFIRMED" &&
            b.StartTimeUtc < booking.EndTimeUtc && b.EndTimeUtc > booking.StartTimeUtc, ct);
        if (overlapsConfirmed)
            throw new InvalidOperationException("Cannot confirm: another confirmed booking overlaps this slot.");

        booking.Status = "CONFIRMED";
        booking.UpdatedAtUtc = DateTime.UtcNow;
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "BOOKING_CONFIRMED", TargetType = "StationBooking", TargetId = booking.Id, OccurredAt = booking.UpdatedAtUtc });
        await db.SaveChangesAsync(ct);
        return booking;
    }

    public async Task<StationBooking> CancelBookingAsync(Guid bookingId, string? reason, Guid userId, CancellationToken ct = default)
    {
        var booking = await db.StationBookings.FirstOrDefaultAsync(b => b.Id == bookingId, ct)
            ?? throw new KeyNotFoundException("Booking not found.");
        if (booking.Status is "CANCELLED" or "CONVERTED")
            throw new InvalidOperationException("Booking cannot be cancelled in its current state.");

        booking.Status = "CANCELLED";
        booking.UpdatedAtUtc = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(reason)) booking.Notes = $"{booking.Notes} [Cancelled: {reason.Trim()}]".Trim();
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "BOOKING_CANCELLED", TargetType = "StationBooking", TargetId = booking.Id, Details = JsonSerializer.Serialize(new { reason }), OccurredAt = booking.UpdatedAtUtc });
        await db.SaveChangesAsync(ct);
        return booking;
    }

    public async Task<(StationBooking Booking, GamingSessionDto Session)> ConvertToSessionAsync(Guid bookingId, Guid userId, CancellationToken ct = default)
    {
        var booking = await db.StationBookings.Include(b => b.Customer).FirstOrDefaultAsync(b => b.Id == bookingId, ct)
            ?? throw new KeyNotFoundException("Booking not found.");
        if (booking.Status != "CONFIRMED")
            throw new InvalidOperationException("Only confirmed bookings can be converted into a gaming session.");

        var session = await sessionService.StartSessionAsync(new StartSessionRequestDto
        {
            DeviceId = booking.DeviceId,
            CustomerId = booking.CustomerId,
            CustomerName = booking.Customer?.Name ?? "Booked Guest",
            CustomerPhone = booking.Customer?.Phone,
            PricingType = "HOURLY",
            DurationMinutes = booking.DurationMinutes,
            Notes = $"Converted from booking {booking.Id}"
        }, userId);

        booking.Status = "CONVERTED";
        booking.ConvertedSessionId = session.Id;
        booking.UpdatedAtUtc = DateTime.UtcNow;
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "BOOKING_CONVERTED_TO_SESSION", TargetType = "StationBooking", TargetId = booking.Id, Details = JsonSerializer.Serialize(new { sessionId = session.Id }), OccurredAt = booking.UpdatedAtUtc });
        await db.SaveChangesAsync(ct);
        return (booking, session);
    }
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
