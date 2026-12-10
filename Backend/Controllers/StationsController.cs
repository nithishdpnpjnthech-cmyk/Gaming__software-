using System;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Route("api/stations")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
public class StationsController(GamingCafeDbContext db, IBranchAccessService? branchAccess = null) : ControllerBase
{
    public record CreateStationRequest(Guid BranchId,
        [Required, StringLength(50)] string Code,
        [Required, StringLength(100)] string DisplayName);
    public record AssignDeviceRequest([property: JsonRequired] Guid? DeviceId);
    public record ReviewStationTypeRequest([Required] string StationType);

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var scope = branchAccess != null ? await branchAccess.ResolveScopeAsync(User, null, ct) : null;
        var query = db.Stations.AsNoTracking();
        if (scope?.FilterBranchId is { } filterBranchId)
            query = query.Where(station => station.BranchId == filterBranchId);
        return Ok(await query.OrderBy(station => station.Code).ToListAsync(ct));
    }

    [HttpPost]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> Create(CreateStationRequest request, CancellationToken ct)
    {
        if (branchAccess != null)
            await branchAccess.EnsureEntityBranchAsync(User, request.BranchId, request.BranchId, ct);
        var code = Regex.Replace(request.Code.Trim().ToUpperInvariant(), "[^A-Z0-9]+", "-").Trim('-');
        if (code.Length == 0 || string.IsNullOrWhiteSpace(request.DisplayName))
            return BadRequest(new { message = "Provide a station code and display name." });

        var now = DateTime.UtcNow;
        var station = new Station
        {
            Id = Guid.NewGuid(), BranchId = request.BranchId, Code = code,
            DisplayName = request.DisplayName.Trim(), CreatedAt = now, UpdatedAt = now
        };
        db.Stations.Add(station);
        var error = await SaveAsync(station, "STATION_CREATED", null,
            new { station.BranchId, station.Code, station.DisplayName, station.StationType, station.NeedsTypeReview }, ct);
        return error ?? StatusCode(201, station);
    }

    [HttpPut("{id:guid}/device")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> AssignDevice(Guid id, AssignDeviceRequest request, CancellationToken ct)
    {
        var station = await db.Stations.SingleOrDefaultAsync(value => value.Id == id, ct);
        if (station is null) return NotFound();
        if (branchAccess != null)
            await branchAccess.EnsureEntityBranchAsync(User, station.BranchId, null, ct);
        if (request.DeviceId == Guid.Empty)
            return BadRequest(new { message = "Provide a device ID or null to unlink." });
        if (request.DeviceId == station.DeviceId) return Ok(station);

        var previous = new { station.DeviceId, station.IsActive };
        station.DeviceId = request.DeviceId;
        if (request.DeviceId.HasValue) station.IsActive = true;
        var error = await SaveAsync(station, "STATION_DEVICE_ASSIGNMENT_CHANGED", previous,
            new { station.DeviceId, station.IsActive }, ct);
        return error ?? Ok(station);
    }

    [HttpPatch("{id:guid}/type")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> ReviewType(Guid id, ReviewStationTypeRequest request, CancellationToken ct)
    {
        var stationType = request.StationType.Trim().ToUpperInvariant();
        // Only Windows PCs running the client agent can be stations. Old PS5/XBOX rows stay
        // in the database (the column still allows them) but they can't be chosen again.
        if (stationType is not ("PC_STANDARD" or "PC_HIGH_END" or "VIP"))
            return BadRequest(new { message = "Select a supported station type. Only Windows PC station types are supported." });

        var station = await db.Stations.SingleOrDefaultAsync(value => value.Id == id, ct);
        if (station is null) return NotFound();
        if (branchAccess != null)
            await branchAccess.EnsureEntityBranchAsync(User, station.BranchId, null, ct);
        if (!station.NeedsTypeReview && station.StationType == stationType) return Ok(station);

        var previous = new { station.StationType, station.NeedsTypeReview };
        station.StationType = stationType;
        station.NeedsTypeReview = false;
        var error = await SaveAsync(station, "STATION_TYPE_REVIEWED", previous,
            new { station.StationType, station.NeedsTypeReview }, ct);
        return error ?? Ok(station);
    }

    private async Task<IActionResult?> SaveAsync(Station station, string action, object? before, object after, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor))
            return Forbid();
        station.UpdatedAt = DateTime.UtcNow;
        db.AuditLogs.Add(new AuditLog
        {
            UserId = actor, Action = action, TargetType = "Station", TargetId = station.Id,
            Details = JsonSerializer.Serialize(new { before, after })
        });

        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { message = "The station changed. Reload before retrying." });
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg)
        {
            IActionResult? result = pg.ConstraintName switch
            {
                "uq_stations_branch_code" => Conflict(new { message = "That station code already exists in this branch." }),
                "uq_stations_device" => Conflict(new { message = "The device is already assigned to another station." }),
                "fk_stations_device_branch" => Conflict(new { message = "The device must exist in the same branch." }),
                "stations_branch_id_fkey" => BadRequest(new { message = "The branch does not exist." }),
                "ck_stations_approved_device" => Conflict(new { message = "Only an approved device can be assigned to a station." }),
                "ck_stations_assignment_idle" => Conflict(new { message = "End active or paused sessions before changing the station assignment." }),
                _ => null
            };
            if (result is null) throw;
            return result;
        }
    }
}
