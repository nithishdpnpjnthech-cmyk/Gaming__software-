using System.Security.Claims;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
public sealed class WalletController(CustomerWalletService wallets) : ControllerBase
{
    public record ProvisionWalletRequest(string? Currency = "INR");
    public record WalletTopUpRequest(decimal Amount, string IdempotencyKey, string? Reference = null, string? Reason = null);
    public record WalletDebitRequest(decimal Amount, string IdempotencyKey, bool AllowPartial = false, string? Reference = null);
    public record WalletRefundRequest(decimal Amount, string IdempotencyKey, string Reason, string? Reference = null);

    [HttpGet("api/customers/{customerId:guid}/wallet")]
    public async Task<IActionResult> GetWallet(Guid customerId, CancellationToken ct)
    {
        try { return Ok(await wallets.GetWalletStatusAsync(customerId, ct)); }
        catch (KeyNotFoundException) { return NotFound(); }
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("api/customers/{customerId:guid}/wallet")]
    public async Task<IActionResult> ProvisionWallet(Guid customerId, [FromBody] ProvisionWalletRequest? request, CancellationToken ct)
    {
        if (!TryGetActorUserId(out var actorId)) return Forbid();
        try { return Ok(await wallets.ProvisionWalletAsync(customerId, request?.Currency, actorId, ct)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpGet("api/customers/{customerId:guid}/wallet/transactions")]
    public async Task<IActionResult> ListTransactions(
        Guid customerId,
        [FromQuery] int offset = 0,
        [FromQuery] int limit = 50,
        [FromQuery] string? type = null,
        CancellationToken ct = default)
    {
        try { return Ok(await wallets.ListTransactionsAsync(customerId, offset, limit, type, ct)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (KeyNotFoundException) { return NotFound(); }
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("api/customers/{customerId:guid}/wallet/top-ups")]
    public async Task<IActionResult> TopUpCash(Guid customerId, [FromBody] WalletTopUpRequest request, CancellationToken ct)
    {
        if (!TryGetActorUserId(out var actorId)) return Forbid();
        try { return Ok(await wallets.TopUpCashAsync(customerId, request.Amount, request.IdempotencyKey, actorId, request.Reference, request.Reason, ct)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("api/billing/invoices/{invoiceId:guid}/wallet-debits")]
    public async Task<IActionResult> DebitForInvoice(Guid invoiceId, [FromBody] WalletDebitRequest request, CancellationToken ct)
    {
        if (!TryGetActorUserId(out var actorId)) return Forbid();
        try { return Ok(await wallets.DebitForInvoiceAsync(invoiceId, request.Amount, request.IdempotencyKey, actorId, request.AllowPartial, request.Reference, ct)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("api/billing/invoices/{invoiceId:guid}/wallet-refunds")]
    public async Task<IActionResult> RefundToWallet(Guid invoiceId, [FromBody] WalletRefundRequest request, CancellationToken ct)
    {
        if (!TryGetActorUserId(out var actorId)) return Forbid();
        try { return Ok(await wallets.RefundToWalletAsync(invoiceId, request.Amount, request.IdempotencyKey, actorId, request.Reason, request.Reference, ct)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    private bool TryGetActorUserId(out Guid userId) =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId) && userId != Guid.Empty;
}

