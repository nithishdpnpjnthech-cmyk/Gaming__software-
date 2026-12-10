using System.Security.Claims;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Route("api/notifications")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
public sealed class NotificationsController(NotificationService notifications) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] int offset = 0,
        [FromQuery] int limit = 50,
        [FromQuery] string? status = null,
        [FromQuery] string? type = null,
        CancellationToken ct = default)
    {
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized();
        try
        {
            return Ok(await notifications.ListMyNotificationsAsync(userId, offset, limit, status, type, ct));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("unread-count")]
    public async Task<IActionResult> UnreadCount(CancellationToken ct = default)
    {
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized();
        var unreadCount = await notifications.GetUnreadCountAsync(userId, ct);
        return Ok(new { unreadCount });
    }

    [HttpPost("{id:guid}/read")]
    public async Task<IActionResult> MarkRead(Guid id, CancellationToken ct = default)
    {
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized();
        var updated = await notifications.MarkAsReadAsync(userId, id, ct);
        return updated == null ? NotFound() : Ok(updated);
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllRead(CancellationToken ct = default)
    {
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized();
        var updatedCount = await notifications.MarkAllAsReadAsync(userId, ct);
        return Ok(new { updatedCount });
    }

    private bool TryGetCurrentUserId(out Guid userId) =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId) && userId != Guid.Empty;
}

