using System.Security.Claims;
using System.Text.Json;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GamingCafe.Api.Controllers;

/// <summary>
/// Hosts the Client Setup packages that "Update client" installs. Administrators choose a package from this list; the
/// dashboard never asks for a download address or a hash. Gaming PCs download over their authenticated device session.
/// </summary>
[ApiController]
[Route("api/client-updates")]
public sealed class ClientUpdatesController(
    IClientUpdateCatalog catalog,
    IDeviceRepository devices,
    ILogRepository logs) : ControllerBase
{
    private static object Describe(ClientUpdatePackage p) => new
    {
        p.Version, p.FileName, p.Sha256, p.SizeBytes, p.Signed, p.SignerSha256, p.SignerSubject,
        p.ApprovedSigner, p.Eligible, blocker = p.Blocker, p.UploadedAtUtc, p.UploadedBy
    };

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpGet("packages")]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok((await catalog.ListAsync(ct)).Select(Describe));

    /// <summary>Uploads one Client Setup as the raw request body. The version, hash and publisher come from the file itself.</summary>
    [Authorize(Roles = "SUPER_ADMIN")]
    [HttpPost("packages")]
    [RequestSizeLimit(268_500_000)]
    public async Task<IActionResult> Upload(CancellationToken ct)
    {
        var uploader = User.FindFirstValue(ClaimTypes.Name) ?? User.FindFirstValue("unique_name") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        try
        {
            var package = await catalog.SaveAsync(Request.Body, uploader, ct);
            await Audit("CLIENT_UPDATE_PACKAGE_UPLOADED", new { package.Version, package.Sha256, package.Signed, package.SignerSha256, package.ApprovedSigner });
            return Ok(Describe(package));
        }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [Authorize(Roles = "SUPER_ADMIN")]
    [HttpDelete("packages/{version}")]
    public async Task<IActionResult> Remove(string version, CancellationToken ct)
    {
        if (!await catalog.DeleteAsync(version, ct)) return NotFound(new { message = "No such package." });
        await Audit("CLIENT_UPDATE_PACKAGE_REMOVED", new { version });
        return NoContent();
    }

    /// <summary>The file a gaming PC downloads. Only an enrolled, approved device with a current credential may fetch it.</summary>
    [Authorize(Roles = "Device")]
    [HttpGet("packages/{version}/download")]
    public async Task<IActionResult> Download(string version, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue("device_id"), out var deviceId) || !await DeviceEnrollment.IsCurrentAsync(User, devices, ct))
            return Forbid();
        var device = await devices.GetByIdAsync(deviceId, ct);
        if (device?.RegistrationStatus != RegistrationStatuses.Approved) return Forbid();

        var package = await catalog.GetAsync(version, ct);
        var path = package is null ? null : catalog.FilePathOf(version);
        if (package is null || path is null) return NotFound(new { message = "No such package." });
        if (!package.Eligible)
        {
            await logs.AddSecurityEventAsync(new SecurityEvent
            {
                DeviceId = deviceId, EventType = "CLIENT_UPDATE_DOWNLOAD_REFUSED", Outcome = "DENIED",
                Details = $"Package {version} is not eligible: {package.Blocker}"
            });
            return Conflict(new { message = package.Blocker });
        }
        await logs.AddSecurityEventAsync(new SecurityEvent
        {
            DeviceId = deviceId, EventType = "CLIENT_UPDATE_DOWNLOAD", Outcome = "SUCCESS", Details = $"Package {version} (SHA-256 {package.Sha256})."
        });
        // The device checks the SHA-256 it was told, so the file must be served exactly as stored.
        return PhysicalFile(path, "application/octet-stream", package.FileName, enableRangeProcessing: false);
    }

    private async Task Audit(string action, object details)
    {
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var userId);
        await logs.AddAuditLogAsync(new AuditLog
        {
            UserId = userId == Guid.Empty ? null : userId, Action = action, TargetType = "ClientUpdatePackage",
            Details = JsonSerializer.Serialize(details), OccurredAt = DateTime.UtcNow
        });
    }
}
