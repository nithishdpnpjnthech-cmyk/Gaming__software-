using System.Security.Claims;
using GamingCafe.Api.Data;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
[Route("api")]
public sealed class WalletAndMembershipController(
    WalletAndMembershipService service,
    GamingCafeDbContext db,
    IBranchAccessService branchAccess) : ControllerBase
{
    public record WalletTopUpRequest(decimal Amount, string PaymentMethod, string IdempotencyKey, string? Notes);
    public record WalletDebitRequest(decimal Amount, string ReferenceType, Guid? ReferenceId, string IdempotencyKey, string? Notes);
    public record AssignMembershipRequest(Guid PlanId, int DurationDays = 30);

    private Guid GetActorUserId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id) ? id : throw new UnauthorizedAccessException("User identity missing.");
    }

    private async Task EnsureCustomerBranchAsync(Guid customerId, CancellationToken ct)
    {
        var cb = await db.Customers.AsNoTracking().Where(c => c.Id == customerId).Select(c => (Guid?)c.BranchId).FirstOrDefaultAsync(ct);
        if (!cb.HasValue) throw new KeyNotFoundException("Customer not found.");
        await branchAccess.EnsureEntityBranchAsync(User, cb.Value, null, ct);
    }

    [HttpGet("memberships/plans")]
    public async Task<IActionResult> ListPlans([FromQuery] bool activeOnly = false, CancellationToken ct = default)
    {
        var scope = await branchAccess.ResolveScopeAsync(User, null, ct);
        return Ok(await service.ListPlansAsync(scope.FilterBranchId, activeOnly, ct));
    }

    [HttpPost("memberships/plans")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> CreatePlan([FromBody] SaveMembershipPlanRequest req, CancellationToken ct)
    {
        var scope = await branchAccess.ResolveScopeAsync(User, null, ct);
        try { return Ok(await service.CreatePlanAsync(req, GetActorUserId(), scope.EffectiveBranchId, ct)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPut("memberships/plans/{id:guid}")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> UpdatePlan(Guid id, [FromBody] SaveMembershipPlanRequest req, CancellationToken ct)
    {
        var planBranch = await db.MembershipPlans.AsNoTracking().Where(p => p.Id == id).Select(p => (Guid?)p.BranchId).FirstOrDefaultAsync(ct);
        if (!planBranch.HasValue) return NotFound(new { message = "Membership plan not found." });
        await branchAccess.EnsureEntityBranchAsync(User, planBranch.Value, null, ct);

        try { return Ok(await service.UpdatePlanAsync(id, req, GetActorUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpGet("customers/benefits/summary")]
    public async Task<IActionResult> ListCustomerBenefitSummaries(CancellationToken ct)
    {
        var scope = await branchAccess.ResolveScopeAsync(User, null, ct);
        var summaries = await service.GetCustomerBenefitSummariesAsync(scope.FilterBranchId, ct);
        return Ok(summaries.Values.ToList());
    }

    [HttpGet("customers/{customerId:guid}/wallet")]
    public async Task<IActionResult> GetCustomerWallet(Guid customerId, CancellationToken ct)
    {
        try
        {
            await EnsureCustomerBranchAsync(customerId, ct);
            return Ok(await service.GetWalletAndMembershipAsync(customerId, ct));
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
    }

    [HttpPost("customers/{customerId:guid}/wallet/topup")]
    public async Task<IActionResult> TopUpWallet(Guid customerId, [FromBody] WalletTopUpRequest req, CancellationToken ct)
    {
        try
        {
            await EnsureCustomerBranchAsync(customerId, ct);
            var tx = await service.TopUpWalletAsync(customerId, req.Amount, req.PaymentMethod, req.IdempotencyKey, req.Notes, GetActorUserId(), ct);
            return Ok(tx);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("customers/{customerId:guid}/wallet/debit")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> DebitWallet(Guid customerId, [FromBody] WalletDebitRequest req, CancellationToken ct)
    {
        try
        {
            await EnsureCustomerBranchAsync(customerId, ct);
            var tx = await service.DebitWalletAsync(customerId, req.Amount, req.ReferenceType, req.ReferenceId, req.IdempotencyKey, req.Notes, GetActorUserId(), ct);
            return Ok(tx);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("customers/{customerId:guid}/membership")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> AssignMembership(Guid customerId, [FromBody] AssignMembershipRequest req, CancellationToken ct)
    {
        try
        {
            await EnsureCustomerBranchAsync(customerId, ct);
            return Ok(await service.AssignMembershipAsync(customerId, req.PlanId, req.DurationDays, GetActorUserId(), ct));
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("customers/{customerId:guid}/membership/{membershipId:guid}/cancel")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> CancelMembership(Guid customerId, Guid membershipId, CancellationToken ct)
    {
        try
        {
            await EnsureCustomerBranchAsync(customerId, ct);
            await service.CancelMembershipAsync(customerId, membershipId, GetActorUserId(), ct);
            return NoContent();
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }
}
