using System.Security.Claims;
using GamingCafe.Api.Data;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
[Route("api/arena")]
public class ArenaActionsController(ArenaActionsService arena, GamingCafeDbContext? db = null, IBranchAccessService? branchAccess = null) : ControllerBase
{
    private Guid CurrentUserId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id) ? id : throw new UnauthorizedAccessException("User identity missing.");
    }

    [HttpGet("transfers")]
    public async Task<IActionResult> ListTransfers([FromQuery] int limit = 50, CancellationToken ct = default)
    {
        var list = await arena.ListTransfersAsync(limit, ct);
        if (db != null && branchAccess != null)
        {
            var scope = await branchAccess.ResolveScopeAsync(User, null, ct);
            if (scope.FilterBranchId is { } branchId && list.Count > 0)
            {
                var sessionIds = list.Select(t => t.SessionId).Distinct().ToList();
                var allowed = (await db.GamingSessions.AsNoTracking()
                    .Where(s => sessionIds.Contains(s.Id) && s.BranchId == branchId)
                    .Select(s => s.Id).ToListAsync(ct)).ToHashSet();
                list = list.Where(t => allowed.Contains(t.SessionId)).ToList();
            }
        }
        return Ok(list);
    }

    [HttpPost("transfers")]
    public async Task<IActionResult> TransferSession([FromBody] TransferSessionRequest req, CancellationToken ct)
    {
        if (db != null && branchAccess != null)
        {
            var sBranch = await db.GamingSessions.AsNoTracking().Where(s => s.Id == req.SessionId).Select(s => (Guid?)s.BranchId).FirstOrDefaultAsync(ct);
            if (sBranch.HasValue) await branchAccess.EnsureEntityBranchAsync(User, sBranch.Value, null, ct);
            var dBranch = await db.Devices.AsNoTracking().Where(d => d.Id == req.TargetDeviceId).Select(d => (Guid?)d.BranchId).FirstOrDefaultAsync(ct);
            if (dBranch.HasValue) await branchAccess.EnsureEntityBranchAsync(User, dBranch.Value, null, ct);
        }
        try { return Ok(await arena.TransferSessionAsync(req.SessionId, req.TargetDeviceId, req.Reason, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpGet("messages")]
    public async Task<IActionResult> ListMessages([FromQuery] Guid? deviceId, [FromQuery] int limit = 50, CancellationToken ct = default)
    {
        if (deviceId.HasValue && db != null && branchAccess != null)
        {
            var dBranch = await db.Devices.AsNoTracking().Where(d => d.Id == deviceId.Value).Select(d => (Guid?)d.BranchId).FirstOrDefaultAsync(ct);
            if (dBranch.HasValue) await branchAccess.EnsureEntityBranchAsync(User, dBranch.Value, null, ct);
        }
        var list = await arena.ListMessagesAsync(deviceId, limit, ct);
        if (db != null && branchAccess != null)
        {
            var scope = await branchAccess.ResolveScopeAsync(User, null, ct);
            if (scope.FilterBranchId is { } branchId && list.Count > 0)
            {
                var deviceIds = list.Select(m => m.DeviceId).Distinct().ToList();
                var allowed = (await db.Devices.AsNoTracking()
                    .Where(d => deviceIds.Contains(d.Id) && d.BranchId == branchId)
                    .Select(d => d.Id).ToListAsync(ct)).ToHashSet();
                list = list.Where(m => allowed.Contains(m.DeviceId)).ToList();
            }
        }
        return Ok(list);
    }

    [HttpPost("messages")]
    public async Task<IActionResult> SendMessage([FromBody] SendPlayerMessageRequest req, CancellationToken ct)
    {
        if (db != null && branchAccess != null)
        {
            var dBranch = await db.Devices.AsNoTracking().Where(d => d.Id == req.DeviceId).Select(d => (Guid?)d.BranchId).FirstOrDefaultAsync(ct);
            if (dBranch.HasValue) await branchAccess.EnsureEntityBranchAsync(User, dBranch.Value, null, ct);
        }
        try { return Ok(await arena.SendPlayerMessageAsync(req.DeviceId, req.MessageText, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    public record TransferSessionRequest(Guid SessionId, Guid TargetDeviceId, string? Reason);
    public record SendPlayerMessageRequest(Guid DeviceId, string MessageText);
}
