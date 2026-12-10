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
    public record CashConfirmation(decimal Amount, string IdempotencyKey, bool AllowPartial = false, string? Reason = null, string? Reference = null);
    public record PaymentFailureRequest(decimal Amount, string IdempotencyKey, string Reason);
    public record VoidInvoiceRequest(string Reason);

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] int offset = 0,
        [FromQuery] int limit = 50,
        [FromQuery] Guid? sessionId = null,
        [FromQuery] string? status = null,
        [FromQuery] Guid? customerId = null,
        [FromQuery] string? search = null,
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        CancellationToken ct = default)
    {
        try
        {
            var (invoices, totalCount) = await billing.ListInvoicesPagedAsync(offset, limit, ct, sessionId, status, customerId, search, fromUtc, toUtc);
            Response?.Headers["X-Total-Count"] = totalCount.ToString();
            return Ok(invoices.Select(ToResponse));
        }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpGet("payments")]
    public async Task<IActionResult> ListPayments(
        [FromQuery] int offset = 0,
        [FromQuery] int limit = 50,
        [FromQuery] Guid? invoiceId = null,
        [FromQuery] Guid? sessionId = null,
        [FromQuery] Guid? customerId = null,
        [FromQuery] string? status = null,
        [FromQuery] string? paymentMethod = null,
        [FromQuery] string? search = null,
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        CancellationToken ct = default)
    {
        try
        {
            var (payments, totalCount) = await billing.ListPaymentsPagedAsync(offset, limit, ct, invoiceId, sessionId, customerId, status, paymentMethod, search, fromUtc, toUtc);
            Response?.Headers["X-Total-Count"] = totalCount.ToString();
            return Ok(payments.Select(p => new
            {
                p.Id,
                p.InvoiceId,
                InvoiceNumber = p.Invoice?.InvoiceNumber,
                p.SessionId,
                CustomerId = p.Session?.CustomerId,
                CustomerName = p.Session?.CustomerName,
                CustomerPhone = p.Session?.CustomerPhone,
                DeviceCode = p.Session?.Device?.DeviceCode,
                DeviceDisplayName = p.Session?.Device?.DisplayName,
                p.PaymentType,
                p.PaymentMethod,
                p.PaymentReference,
                p.Amount,
                p.Currency,
                p.PaymentStatus,
                p.RecordedByUserId,
                RecordedByUsername = p.RecordedByUser?.Username,
                p.PaidAt,
                p.CreatedAt
            }));
        }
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
        try { var payment = await billing.ConfirmCashAsync(id, request.Amount, request.IdempotencyKey, staffId, ct, request.AllowPartial, request.Reference); return Ok(new { payment.Id, payment.InvoiceId, payment.Amount, payment.Currency, payment.PaymentStatus, payment.PaymentReference, payment.PaidAt }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("{id:guid}/payment-failures")]
    public async Task<IActionResult> RecordFailure(Guid id, PaymentFailureRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var staffId) || staffId == Guid.Empty) return Forbid();
        try { var payment = await billing.RecordPaymentFailureAsync(id, request.Amount, request.IdempotencyKey, request.Reason, staffId, ct); return Ok(new { payment.Id, payment.InvoiceId, payment.Amount, payment.Currency, payment.PaymentStatus, payment.PaymentReference, payment.PaidAt }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("{id:guid}/cash-refunds")]
    public async Task<IActionResult> ConfirmCashRefund(Guid id, CashConfirmation request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var adminId) || adminId == Guid.Empty) return Forbid();
        try { var refund = await billing.ConfirmCashRefundAsync(id, request.Amount, request.IdempotencyKey, adminId, ct, request.Reason, request.Reference); return Ok(new { refund.Id, refund.InvoiceId, refund.Amount, refund.Currency, refund.PaymentStatus, refund.PaymentReference, refund.PaidAt }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("{id:guid}/void")]
    public async Task<IActionResult> VoidInvoice(Guid id, VoidInvoiceRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var adminId) || adminId == Guid.Empty) return Forbid();
        try { var invoice = await billing.VoidInvoiceAsync(id, request.Reason, adminId, ct); return Ok(ToResponse(invoice)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    private static object ToResponse(GamingCafe.Api.Models.SessionInvoice invoice)
    {
        // Derived from the payment ledger (M02): refunds do not reopen what is owed, legacy discount rows reduce it.
        var balance = PaymentLedger.Balance(invoice);
        var paidAmount = balance.NetReceived;
        var remainingBalance = balance.Outstanding;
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
            SettledAmount = balance.Settled,
            RefundedAmount = balance.Refunded,
            AmountDue = balance.AmountDue,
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
            Payments = invoice.Payments
                .OrderByDescending(p => p.PaidAt)
                .Select(p => new
                {
                    p.Id,
                    p.PaymentType,
                    p.Amount,
                    p.PaymentMethod,
                    p.PaymentStatus,
                    p.PaymentReference,
                    p.RelatedPaymentId,
                    p.Reason,
                    ReceiptNumber = p.Receipt?.ReceiptNumber,
                    p.RecordedByUserId,
                    RecordedByUsername = p.RecordedByUser?.Username,
                    p.PaidAt,
                    p.CreatedAt
                })
        };
    }
}
