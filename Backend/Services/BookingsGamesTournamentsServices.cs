using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Shared.DTOs;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

public sealed class BookingService(GamingCafeDbContext db, IGamingSessionService sessionService)
{
    public async Task<List<StationBooking>> ListBookingsAsync(string? status, DateTime? fromUtc, DateTime? toUtc, CancellationToken ct = default, Guid? branchId = null)
    {
        var query = db.StationBookings.AsNoTracking().Include(b => b.Customer).Include(b => b.Device).AsQueryable();
        if (branchId.HasValue) query = query.Where(b => b.BranchId == branchId.Value);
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

        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == customerId && c.IsActive, ct)
            ?? throw new KeyNotFoundException("Active customer not found.");
        var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == deviceId && d.RegistrationStatus == "APPROVED", ct)
            ?? throw new KeyNotFoundException("Approved gaming station not found.");
        if (customer.BranchId != device.BranchId)
            throw new InvalidOperationException("Customer and gaming station must belong to the same branch.");
        // Expiry-aware: a lease that has run out must not keep blocking a booking while the expiry sweep is catching up.
        if (DeviceState.IsInMaintenance(device, DateTime.UtcNow))
            throw new InvalidOperationException("Station is in maintenance mode.");

        var now = DateTime.UtcNow;
        if (start < now.AddMinutes(-1))
            throw new ArgumentException("A booking cannot start in the past.");
        // Serialized with session starts/extensions and other bookings of this station; checked again inside the lock.
        await using var transaction = await DeviceWriteTransaction.BeginAsync(db, StationOccupancyGuard.LockKey(deviceId), ct);
        await StationOccupancyGuard.EnsureBookingFitsAsync(db, deviceId, start, end, excludeBookingId: null, confirmedOnly: false, now, ct);
        var holdMinutes = await StationOccupancyGuard.PendingHoldMinutesAsync(db, ct);

        var booking = new StationBooking
        {
            Id = Guid.NewGuid(),
            BranchId = device.BranchId,
            CustomerId = customerId,
            DeviceId = deviceId,
            StartTimeUtc = start,
            DurationMinutes = durationMinutes,
            EndTimeUtc = end,
            Status = "PENDING",
            HoldExpiresAtUtc = now.AddMinutes(holdMinutes),
            Notes = notes?.Trim(),
            CreatedByUserId = userId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        db.StationBookings.Add(booking);
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "BOOKING_CREATED", TargetType = "StationBooking", TargetId = booking.Id, Details = JsonSerializer.Serialize(new { deviceId, start, durationMinutes, holdExpiresAtUtc = booking.HoldExpiresAtUtc }), OccurredAt = now });
        await db.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        return booking;
    }

    public async Task<StationBooking> ConfirmBookingAsync(Guid bookingId, Guid userId, CancellationToken ct = default)
    {
        var booking = await db.StationBookings.FirstOrDefaultAsync(b => b.Id == bookingId, ct)
            ?? throw new KeyNotFoundException("Booking not found.");
        if (booking.Status != "PENDING")
            throw new InvalidOperationException("Only pending bookings can be confirmed.");

        // A hold that expired may have been taken meanwhile: re-check against every other booking and session, under the lock.
        var now = DateTime.UtcNow;
        await using var transaction = await DeviceWriteTransaction.BeginAsync(db, StationOccupancyGuard.LockKey(booking.DeviceId), ct);
        try
        {
            await StationOccupancyGuard.EnsureBookingFitsAsync(db, booking.DeviceId, booking.StartTimeUtc, booking.EndTimeUtc, booking.Id, confirmedOnly: false, now, ct);
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException("Cannot confirm: " + ex.Message, ex);
        }

        booking.Status = "CONFIRMED";
        booking.UpdatedAtUtc = now;
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "BOOKING_CONFIRMED", TargetType = "StationBooking", TargetId = booking.Id, OccurredAt = booking.UpdatedAtUtc });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23P01" })
        {
            throw new InvalidOperationException("Cannot confirm: another confirmed booking overlaps this slot.", ex);
        }
        if (transaction != null) await transaction.CommitAsync(ct);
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

public sealed record GameDeviceLaunch(Guid DeviceId, string? ExecutablePath, string? WorkingDirectory, List<string>? LaunchArguments);

public sealed class GameLibraryService(GamingCafeDbContext db)
{
    public async Task<List<Game>> ListGamesAsync(string? search, string? category, bool? availableOnly, CancellationToken ct = default, Guid? branchId = null)
    {
        IQueryable<Game> query = db.Games.AsNoTracking();
        if (branchId.HasValue)
        {
            var targetBranch = branchId.Value;
            query = query.Where(g => g.SupportedDevices.Any(gd => gd.Device!.BranchId == targetBranch))
                .Include(g => g.SupportedDevices.Where(gd => gd.Device!.BranchId == targetBranch))
                .ThenInclude(gd => gd.Device);
        }
        else
        {
            query = query.Include(g => g.SupportedDevices).ThenInclude(gd => gd.Device);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(g => g.Title.ToLower().Contains(term) || (g.Publisher != null && g.Publisher.ToLower().Contains(term)));
        }
        if (!string.IsNullOrWhiteSpace(category)) query = query.Where(g => g.Category == category.Trim());
        if (availableOnly == true) query = query.Where(g => g.IsAvailable);
        return await query.OrderBy(g => g.Title).Take(200).ToListAsync(ct);
    }

    public async Task<Game> CreateGameAsync(string title, string category, string? publisher, bool isAvailable, List<Guid> deviceIds, Guid userId,
        IReadOnlyCollection<GameDeviceLaunch>? deviceLaunches = null, string? artworkDataUri = null, CancellationToken ct = default)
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
            ArtworkDataUri = NormalizeArtworkDataUri(artworkDataUri),
            IsAvailable = isAvailable,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        var assignments = await ResolveApprovedDevicesAsync(deviceIds, ct);
        foreach (var dId in assignments)
        {
            game.SupportedDevices.Add(BuildAssignment(game.Id, dId, deviceLaunches));
        }
        db.Games.Add(game);
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "GAME_CREATED", TargetType = "Game", TargetId = game.Id, Details = JsonSerializer.Serialize(new { game.Title, game.Category }), OccurredAt = now });
        await db.SaveChangesAsync(ct);
        return game;
    }

    public async Task<Game> UpdateGameAsync(Guid gameId, string title, string category, string? publisher, bool isAvailable, List<Guid> deviceIds, Guid userId,
        IReadOnlyCollection<GameDeviceLaunch>? deviceLaunches = null, string? artworkDataUri = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(category))
            throw new ArgumentException("Game title and category are required.");
        var game = await db.Games.Include(g => g.SupportedDevices).FirstOrDefaultAsync(g => g.Id == gameId, ct)
            ?? throw new KeyNotFoundException("Game not found.");

        game.Title = title.Trim();
        game.Category = category.Trim();
        game.Publisher = string.IsNullOrWhiteSpace(publisher) ? null : publisher.Trim();
        game.ArtworkDataUri = NormalizeArtworkDataUri(artworkDataUri);
        game.IsAvailable = isAvailable;
        game.UpdatedAtUtc = DateTime.UtcNow;

        var assignments = await ResolveApprovedDevicesAsync(deviceIds, ct);
        db.GameDevices.RemoveRange(game.SupportedDevices);
        foreach (var dId in assignments)
        {
            db.GameDevices.Add(BuildAssignment(game.Id, dId, deviceLaunches));
        }

        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "GAME_UPDATED", TargetType = "Game", TargetId = game.Id, OccurredAt = game.UpdatedAtUtc });
        await db.SaveChangesAsync(ct);
        return game;
    }

    private async Task<Guid[]> ResolveApprovedDevicesAsync(IEnumerable<Guid>? deviceIds, CancellationToken ct)
    {
        var ids = (deviceIds ?? []).Distinct().ToArray();
        if (ids.Any(id => id == Guid.Empty)) throw new ArgumentException("Game assignments contain an invalid gaming PC.");
        if (ids.Length == 0) return [];

        var approvedIds = await db.Devices.AsNoTracking()
            .Where(device => ids.Contains(device.Id) && device.RegistrationStatus == "APPROVED")
            .Select(device => device.Id)
            .ToListAsync(ct);
        if (approvedIds.Count != ids.Length)
            throw new ArgumentException("Every selected gaming PC must exist and be approved.");
        return ids;
    }

    private static GameDevice BuildAssignment(Guid gameId, Guid deviceId, IReadOnlyCollection<GameDeviceLaunch>? settings)
    {
        var launch = settings?.SingleOrDefault(x => x.DeviceId == deviceId);
        if (launch is null || string.IsNullOrWhiteSpace(launch.ExecutablePath))
            return new GameDevice { GameId = gameId, DeviceId = deviceId };

        var executable = ValidateWindowsExecutable(launch.ExecutablePath, "Executable path");
        var workingDirectory = string.IsNullOrWhiteSpace(launch.WorkingDirectory)
            ? Path.GetDirectoryName(executable)!
            : ValidateWindowsDirectory(launch.WorkingDirectory, "Working directory");
        var arguments = launch.LaunchArguments ?? [];
        if (arguments.Count > 32 || arguments.Any(a => string.IsNullOrWhiteSpace(a) || a.Length > 256) || arguments.Sum(a => a.Length) > 2048)
            throw new ArgumentException("Approved launch arguments are invalid.");

        return new GameDevice
        {
            GameId = gameId,
            DeviceId = deviceId,
            ExecutablePath = executable,
            WorkingDirectory = workingDirectory,
            LaunchArgumentsJson = JsonSerializer.Serialize(arguments)
        };
    }

    private static string? NormalizeArtworkDataUri(string? artworkDataUri)
    {
        if (string.IsNullOrWhiteSpace(artworkDataUri)) return null;
        var value = artworkDataUri.Trim();
        const string png = "data:image/png;base64,";
        const string jpeg = "data:image/jpeg;base64,";
        const string webp = "data:image/webp;base64,";
        if (!(value.StartsWith(png, StringComparison.OrdinalIgnoreCase) ||
              value.StartsWith(jpeg, StringComparison.OrdinalIgnoreCase) ||
              value.StartsWith(webp, StringComparison.OrdinalIgnoreCase)) || value.Length > 1_400_000)
            throw new ArgumentException("Artwork must be a PNG, JPEG, or WebP image smaller than 1 MB.");

        try
        {
            var encoded = value[(value.IndexOf(',') + 1)..];
            var bytes = Convert.FromBase64String(encoded);
            if (bytes.Length is < 16 or > 1_000_000 || !HasExpectedArtworkHeader(value, bytes))
                throw new ArgumentException("Artwork must be a PNG, JPEG, or WebP image smaller than 1 MB.");
        }
        catch (FormatException)
        {
            throw new ArgumentException("Artwork is not valid base64 image data.");
        }
        return value;
    }

    private static bool HasExpectedArtworkHeader(string dataUri, byte[] bytes)
    {
        if (dataUri.StartsWith("data:image/png", StringComparison.OrdinalIgnoreCase))
            return bytes.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        if (dataUri.StartsWith("data:image/jpeg", StringComparison.OrdinalIgnoreCase))
            return bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xD8, 0xFF });
        return bytes.AsSpan().StartsWith("RIFF"u8) && bytes.AsSpan(8).StartsWith("WEBP"u8);
    }

    private static string ValidateWindowsExecutable(string path, string label)
    {
        var normalized = ValidateWindowsPath(path, label);
        if (!normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"{label} must reference an .exe file.");
        return normalized;
    }

    private static string ValidateWindowsDirectory(string path, string label) => ValidateWindowsPath(path, label);

    private static string ValidateWindowsPath(string path, string label)
    {
        var value = path.Trim();
        if (value.Length is < 4 or > 1024 || value.StartsWith("\\\\", StringComparison.Ordinal) || value.Contains('\0') ||
            !char.IsAsciiLetter(value[0]) || value[1] != ':' || value[2] is not ('\\' or '/') || value.AsSpan(2).Contains(':'))
            throw new ArgumentException($"{label} must be an absolute local Windows path.");
        return value.Replace('/', '\\');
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
