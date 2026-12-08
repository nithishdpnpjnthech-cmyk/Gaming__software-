using System.Security.Claims;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Route("api/billing/invoices")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
public sealed class BillingController(BillingService billing) : ControllerBase
{
    public record CashConfirmation(decimal Amount, string IdempotencyKey, bool AllowPartial = false);
    public record PaymentFailureRequest(decimal Amount, string IdempotencyKey, string Reason);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int offset = 0, [FromQuery] int limit = 50, [FromQuery] Guid? sessionId = null, CancellationToken ct = default)
    {
        try { return Ok((await billing.ListInvoicesAsync(offset, limit, ct, sessionId)).Select(ToResponse)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Detail(Guid id, CancellationToken ct)
    {
        var invoice = await billing.GetInvoiceAsync(id, ct);
        return invoice == null ? NotFound() : Ok(ToResponse(invoice));
    }

    [HttpPost("{id:guid}/cash-confirmations")]
    public async Task<IActionResult> ConfirmCash(Guid id, CashConfirmation request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var staffId) || staffId == Guid.Empty) return Forbid();
        try { var payment = await billing.ConfirmCashAsync(id, request.Amount, request.IdempotencyKey, staffId, ct, request.AllowPartial); return Ok(new { payment.Id, payment.InvoiceId, payment.Amount, payment.Currency, payment.PaymentStatus, payment.PaidAt }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("{id:guid}/payment-failures")]
    public async Task<IActionResult> RecordFailure(Guid id, PaymentFailureRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var staffId) || staffId == Guid.Empty) return Forbid();
        try { var payment = await billing.RecordPaymentFailureAsync(id, request.Amount, request.IdempotencyKey, request.Reason, staffId, ct); return Ok(new { payment.Id, payment.InvoiceId, payment.Amount, payment.Currency, payment.PaymentStatus, payment.PaidAt }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("{id:guid}/cash-refunds")]
    public async Task<IActionResult> ConfirmCashRefund(Guid id, CashConfirmation request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var adminId) || adminId == Guid.Empty) return Forbid();
        try { var refund = await billing.ConfirmCashRefundAsync(id, request.Amount, request.IdempotencyKey, adminId, ct); return Ok(new { refund.Id, refund.InvoiceId, refund.Amount, refund.Currency, refund.PaymentStatus, refund.PaidAt }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    private static object ToResponse(GamingCafe.Api.Models.SessionInvoice invoice)
    {
        var paidAmount = decimal.Round(
            invoice.Payments.Where(p => p.PaymentStatus is "PAID" or "REFUNDED").Sum(p => p.Amount), 2);
        var remainingBalance = Math.Max(0m, decimal.Round(invoice.TotalAmount - paidAmount, 2));
        return new
        {
            invoice.Id,
            invoice.SessionId,
            invoice.InvoiceNumber,
            invoice.Subtotal,
            invoice.DiscountAmount,
            invoice.TaxAmount,
            invoice.TaxPercentageSnapshot,
            invoice.TotalAmount,
            PaidAmount = paidAmount,
            RemainingBalance = remainingBalance,
            invoice.Currency,
            invoice.InvoiceStatus,
            invoice.CreatedAtUtc,
            CustomerId = invoice.Session?.CustomerId,
            CustomerName = invoice.Session?.CustomerName,
            CustomerPhone = invoice.Session?.CustomerPhone,
            DeviceCode = invoice.Session?.Device?.DeviceCode,
            DeviceDisplayName = invoice.Session?.Device?.DisplayName,
            PricingType = invoice.Session?.PricingType,
            AppliedRateName = invoice.Session?.AppliedRateName,
            PackageName = invoice.Session?.PackageNameSnapshot,
            AllocatedDurationMinutes = invoice.Session?.AllocatedDurationMinutes,
            SessionStatus = invoice.Session?.SessionStatus,
            SessionPaymentStatus = invoice.Session?.PaymentStatus,
            Payments = invoice.Payments.Select(p => new { p.Id, p.Amount, p.PaymentMethod, p.PaymentStatus, p.PaymentReference, p.PaidAt })
        };
    }
}
