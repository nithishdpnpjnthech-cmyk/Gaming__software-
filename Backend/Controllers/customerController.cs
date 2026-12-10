using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models.DTOs;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Route("api/customers")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
public sealed class CustomerController(CustomerService customers, GamingCafeDbContext? db = null, IBranchAccessService? branchAccess = null) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<List<CustomerDto>>> Search(
        [StringLength(100)] string? search,
        CancellationToken ct,
        [Range(0, int.MaxValue)] int offset = 0,
        [Range(1, 100)] int limit = 25,
        [FromQuery] bool? isActive = null,
        [FromQuery] [StringLength(32)] string? sortBy = null,
        [FromQuery] [StringLength(8)] string? sortDir = null)
    {
        try
        {
            var scope = branchAccess != null ? await branchAccess.ResolveScopeAsync(User, null, ct) : null;
            var (items, totalCount) = await customers.SearchPagedAsync(search, offset, limit, ct, isActive, sortBy, sortDir, scope?.FilterBranchId);
            Response?.Headers["X-Total-Count"] = totalCount.ToString();
            return Ok(items);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public Task<ActionResult<CustomerDto>> Create(SaveCustomerRequest request, CancellationToken ct)
        => SaveAsync(null, request, ct);

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public Task<ActionResult<CustomerDto>> Update(Guid id, SaveCustomerRequest request, CancellationToken ct)
        => SaveAsync(id, request, ct);

    [HttpGet("{id:guid}/sessions")]
    public async Task<ActionResult<List<CustomerSessionDto>>> Sessions(Guid id, CancellationToken ct,
        [Range(0, int.MaxValue)] int offset = 0, [Range(1, 100)] int limit = 25)
    {
        if (db != null && branchAccess != null)
        {
            var customerBranch = await db.Customers.AsNoTracking().Where(customer => customer.Id == id)
                .Select(customer => (Guid?)customer.BranchId).FirstOrDefaultAsync(ct);
            if (!customerBranch.HasValue) return NotFound();
            await branchAccess.EnsureEntityBranchAsync(User, customerBranch.Value, null, ct);
        }
        try
        {
            var result = await customers.GetSessionsPagedAsync(id, offset, limit, ct);
            if (result is null) return NotFound();
            Response?.Headers["X-Total-Count"] = result.Value.TotalCount.ToString();
            return Ok(result.Value.Items);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("{id:guid}/payments")]
    public async Task<ActionResult<CustomerPaymentHistoryResponseDto>> Payments(
        Guid id,
        CancellationToken ct,
        [FromQuery] string? method = null,
        [FromQuery] string? status = null,
        [FromQuery] string? sort = "date_desc",
        [Range(0, int.MaxValue)] int offset = 0,
        [Range(1, 100)] int limit = 25)
    {
        if (db != null && branchAccess != null)
        {
            var customerBranch = await db.Customers.AsNoTracking().Where(c => c.Id == id).Select(c => (Guid?)c.BranchId).FirstOrDefaultAsync(ct);
            if (!customerBranch.HasValue) return NotFound();
            await branchAccess.EnsureEntityBranchAsync(User, customerBranch.Value, null, ct);
        }
        var result = await customers.GetPaymentsAsync(id, method, status, sort, offset, limit, ct);
        return result is null ? NotFound() : Ok(result);
    }

    private async Task<ActionResult<CustomerDto>> SaveAsync(Guid? id, SaveCustomerRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor)) return Forbid();
        try
        {
            Guid? targetBranch = null;
            if (branchAccess != null)
            {
                if (id.HasValue && db != null)
                {
                    var existingBranch = await db.Customers.AsNoTracking().Where(customer => customer.Id == id.Value)
                        .Select(customer => (Guid?)customer.BranchId).FirstOrDefaultAsync(ct);
                    if (!existingBranch.HasValue) return NotFound();
                    await branchAccess.EnsureEntityBranchAsync(User, existingBranch.Value, null, ct);
                }
                else
                    targetBranch = (await branchAccess.ResolveScopeAsync(User, null, ct)).EffectiveBranchId;
            }
            var customer = await customers.SaveAsync(id, request, actor, ct, targetBranch);
            if (customer is null) return NotFound();
            return id.HasValue ? Ok(customer) : StatusCode(StatusCodes.Status201Created, customer);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }
}
