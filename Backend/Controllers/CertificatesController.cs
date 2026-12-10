using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Route("api/certificates")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN")]
public sealed class CertificatesController(LanCertificateService certificates) : ControllerBase
{
    [HttpGet("status")]
    public ActionResult<ServerTlsStatusDto> GetStatus()
        => Ok(certificates.GetStatus());

    [HttpPost("provision")]
    public async Task<IActionResult> ProvisionOrRotate([FromBody] LanTlsProvisionRequestDto request, CancellationToken ct)
    {
        try
        {
            var result = await certificates.ProvisionOrRotateAsync(request, ct);
            return Ok(new
            {
                status = result.Status,
                publicCertificatePath = result.PublicCertificatePath,
                restartRequired = result.RestartRequired,
                message = "LAN TLS certificate provisioned and public trust certificate exported."
            });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("public-trust")]
    public IActionResult DownloadPublicTrustCertificate()
    {
        var bytes = certificates.ReadPublicTrustCertificateBytes(out var fileName);
        if (bytes == null || bytes.Length == 0)
            return NotFound(new { message = "No exported LAN trust certificate is available yet. Generate a certificate first." });

        return File(bytes, "application/pkix-cert", fileName);
    }
}
