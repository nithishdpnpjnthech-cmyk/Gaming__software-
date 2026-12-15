using System.Security.Claims;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Route("api/branches")]
[Authorize]
public sealed class BranchesController(IBranchManagementService branchService) : ControllerBase
{
    private Guid GetUserId()
    {
        var val = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(val, out var id) ? id : Guid.Empty;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll(CancellationToken ct)
        => Ok(await branchService.GetBranchesAsync(User, ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var item = await branchService.GetBranchByIdAsync(User, id, ct);
        return item == null ? NotFound(new { message = "Branch not found." }) : Ok(item);
    }

    [Authorize(Roles = "SUPER_ADMIN")]
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateBranchRequest request, CancellationToken ct)
    {
        try
        {
            var created = await branchService.CreateBranchAsync(request, GetUserId(), ct);
            return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
        }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [Authorize(Roles = "SUPER_ADMIN")]
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateBranchRequest request, CancellationToken ct)
    {
        try
        {
            return Ok(await branchService.UpdateBranchAsync(id, request, GetUserId(), ct));
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [Authorize(Roles = "SUPER_ADMIN")]
    [HttpPost("{id:guid}/devices/{deviceId:guid}")]
    public async Task<IActionResult> AssignDevice(Guid id, Guid deviceId, CancellationToken ct)
    {
        try
        {
            await branchService.AssignDeviceToBranchAsync(id, deviceId, GetUserId(), ct);
            return Ok(new { branchId = id, deviceId, message = "Device assigned to branch." });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }
}
