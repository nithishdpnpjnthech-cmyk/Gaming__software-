using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using GamingCafe.Api.Models.DTOs;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Route("api/customers")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
public sealed class CustomerController(CustomerService customers) : ControllerBase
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
            var (items, totalCount) = await customers.SearchPagedAsync(search, offset, limit, ct, isActive, sortBy, sortDir);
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

    private async Task<ActionResult<CustomerDto>> SaveAsync(Guid? id, SaveCustomerRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor)) return Forbid();
        try
        {
            var customer = await customers.SaveAsync(id, request, actor, ct);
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
