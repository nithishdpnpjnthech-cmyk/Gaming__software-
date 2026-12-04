using System.Security.Claims;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
[Route("api/arena")]
public class ArenaActionsController(ArenaActionsService arena) : ControllerBase
{
    private Guid CurrentUserId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id) ? id : throw new UnauthorizedAccessException("User identity missing.");
    }

    [HttpGet("transfers")]
    public async Task<IActionResult> ListTransfers([FromQuery] int limit = 50, CancellationToken ct = default) =>
        Ok(await arena.ListTransfersAsync(limit, ct));

    [HttpPost("transfers")]
    public async Task<IActionResult> TransferSession([FromBody] TransferSessionRequest req, CancellationToken ct)
    {
        try { return Ok(await arena.TransferSessionAsync(req.SessionId, req.TargetDeviceId, req.Reason, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpGet("messages")]
    public async Task<IActionResult> ListMessages([FromQuery] Guid? deviceId, [FromQuery] int limit = 50, CancellationToken ct = default) =>
        Ok(await arena.ListMessagesAsync(deviceId, limit, ct));

    [HttpPost("messages")]
    public async Task<IActionResult> SendMessage([FromBody] SendPlayerMessageRequest req, CancellationToken ct)
    {
        try { return Ok(await arena.SendPlayerMessageAsync(req.DeviceId, req.MessageText, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    public record TransferSessionRequest(Guid SessionId, Guid TargetDeviceId, string? Reason);
    public record SendPlayerMessageRequest(Guid DeviceId, string MessageText);
}
