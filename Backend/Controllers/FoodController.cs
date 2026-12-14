using System.Security.Claims;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Controllers;

public sealed record FoodStatusRequest(string Status);
public sealed record FoodCancelRequest(string Reason);
public sealed record ProductImageRequest(string ContentBase64);

/// <summary>Kitchen Display and food photos for staff. Gaming PCs order through the customer portal.</summary>
[ApiController]
[Route("api/food")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
public sealed class FoodController(FoodOrderService food, GamingCafeDbContext db, IBranchAccessService? branchAccess = null) : ControllerBase
{
    private Guid Actor => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var id) ? id : Guid.Empty;

    [HttpGet("orders")]
    public async Task<IActionResult> Orders([FromQuery] bool open = true, CancellationToken ct = default)
    {
        var scope = branchAccess != null ? await branchAccess.ResolveScopeAsync(User, null, ct) : null;
        return Ok(await food.ListAsync(open, scope?.FilterBranchId, ct));
    }

    [HttpPost("orders/{id:guid}/status")]
    public Task<IActionResult> SetStatus(Guid id, [FromBody] FoodStatusRequest request, CancellationToken ct) =>
        Run(id, () => food.SetStatusAsync(id, request.Status, Actor, ct), ct);

    [HttpPost("orders/{id:guid}/cancel")]
    public Task<IActionResult> Cancel(Guid id, [FromBody] FoodCancelRequest request, CancellationToken ct) =>
        Run(id, () => food.CancelAsync(id, request.Reason, Actor, ct), ct);

    private async Task<IActionResult> Run(Guid foodOrderId, Func<Task<FoodOrderView>> action, CancellationToken ct)
    {
        if (branchAccess != null)
        {
            var branch = await db.FoodOrders.AsNoTracking().Where(o => o.Id == foodOrderId).Select(o => (Guid?)o.PosOrder!.BranchId).FirstOrDefaultAsync(ct);
            if (branch.HasValue) await branchAccess.EnsureEntityBranchAsync(User, branch.Value, null, ct);
        }
        try { return Ok(await action()); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    /// <summary>Which products have a photo (and its current version).</summary>
    [HttpGet("product-images")]
    public async Task<IActionResult> Images(CancellationToken ct) =>
        Ok(await db.FoodProductImages.AsNoTracking().Select(i => new { i.ProductId, i.Version, i.Width, i.Height, i.UpdatedAtUtc }).ToListAsync(ct));

    [HttpGet("products/{productId:guid}/image")]
    public async Task<IActionResult> GetImage(Guid productId, CancellationToken ct)
    {
        if (await ProductBranchCheckAsync(productId, ct) is { } denied) return denied;
        var image = await db.FoodProductImages.AsNoTracking().Where(i => i.ProductId == productId).Select(i => i.Image).FirstOrDefaultAsync(ct);
        return image is null ? NotFound() : File(image, "image/jpeg");
    }

    [HttpPut("products/{productId:guid}/image")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [RequestSizeLimit(12_000_000)]
    public async Task<IActionResult> PutImage(Guid productId, [FromBody] ProductImageRequest request, CancellationToken ct)
    {
        if (await ProductBranchCheckAsync(productId, ct) is { } denied) return denied;
        ProcessedFoodImage processed;
        try { processed = FoodImageProcessor.Process(Convert.FromBase64String(request.ContentBase64 ?? string.Empty)); }
        catch (FormatException) { return BadRequest(new { message = "The photo could not be read." }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }

        var row = await db.FoodProductImages.FirstOrDefaultAsync(i => i.ProductId == productId, ct);
        if (row is null) db.FoodProductImages.Add(row = new FoodProductImage { ProductId = productId });
        (row.Image, row.Thumbnail, row.Width, row.Height) = (processed.Image, processed.Thumbnail, processed.Width, processed.Height);
        row.Version = Guid.NewGuid();
        row.UpdatedAtUtc = DateTime.UtcNow;
        row.UpdatedByUserId = Actor == Guid.Empty ? null : Actor;
        db.AuditLogs.Add(new AuditLog { UserId = row.UpdatedByUserId, Action = "FOOD_PHOTO_UPDATED", TargetType = "PosProduct", TargetId = productId, OccurredAt = row.UpdatedAtUtc });
        await db.SaveChangesAsync(ct);
        return Ok(new { productId, row.Version, row.Width, row.Height });
    }

    [HttpDelete("products/{productId:guid}/image")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> DeleteImage(Guid productId, CancellationToken ct)
    {
        if (await ProductBranchCheckAsync(productId, ct) is { } denied) return denied;
        var row = await db.FoodProductImages.FirstOrDefaultAsync(i => i.ProductId == productId, ct);
        if (row is null) return NoContent();
        db.FoodProductImages.Remove(row);
        db.AuditLogs.Add(new AuditLog { UserId = Actor == Guid.Empty ? null : Actor, Action = "FOOD_PHOTO_REMOVED", TargetType = "PosProduct", TargetId = productId, OccurredAt = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private async Task<IActionResult?> ProductBranchCheckAsync(Guid productId, CancellationToken ct)
    {
        var branch = await db.PosProducts.AsNoTracking().Where(p => p.Id == productId).Select(p => (Guid?)p.BranchId).FirstOrDefaultAsync(ct);
        if (branch is null) return NotFound(new { message = "Product not found." });
        if (branchAccess != null) await branchAccess.EnsureEntityBranchAsync(User, branch.Value, null, ct);
        return null;
    }
}
