using System.Security.Claims;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GamingCafe.Api.Controllers;

/// <summary>Rate and package management. Read-only lists of active items stay on SessionsController (GET rates/packages).</summary>
[ApiController]
[Route("api/pricing")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN")]
public sealed class PricingAdminController(PricingAdminService pricing) : ControllerBase
{
    private Guid AdminId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    [HttpGet("rates")]
    public async Task<ActionResult<List<SessionRateDto>>> ListRates(CancellationToken ct) => Ok(await pricing.ListRatesAsync(ct));

    [HttpPost("rates")]
    public Task<IActionResult> CreateRate(SaveSessionRateRequest request, CancellationToken ct) =>
        Run(async () => Ok(await pricing.CreateRateAsync(request, AdminId, ct)));

    [HttpPut("rates/{id:guid}")]
    public Task<IActionResult> UpdateRate(Guid id, SaveSessionRateRequest request, CancellationToken ct) =>
        Run(async () => Ok(await pricing.UpdateRateAsync(id, request, AdminId, ct)));

    [HttpGet("packages")]
    public async Task<ActionResult<List<SessionPackageDto>>> ListPackages(CancellationToken ct) => Ok(await pricing.ListPackagesAsync(ct));

    [HttpPost("packages")]
    public Task<IActionResult> CreatePackage(SaveSessionPackageRequest request, CancellationToken ct) =>
        Run(async () => Ok(await pricing.CreatePackageAsync(request, AdminId, ct)));

    [HttpPut("packages/{id:guid}")]
    public Task<IActionResult> UpdatePackage(Guid id, SaveSessionPackageRequest request, CancellationToken ct) =>
        Run(async () => Ok(await pricing.UpdatePackageAsync(id, request, AdminId, ct)));

    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
    }
}
