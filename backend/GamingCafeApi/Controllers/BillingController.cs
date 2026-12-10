using System.Security.Claims;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Route("api/billing/invoices")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
public sealed class BillingController(BillingService billing, IBranchAccessService? branchAccess = null, ReceiptService? receiptService = null) : ControllerBase
{
    public record CashConfirmation(decimal Amount, string IdempotencyKey, bool AllowPartial = false, string? Reason = null, string? Reference = null);
    public record PaymentFailureRequest(decimal Amount, string IdempotencyKey, string Reason);
    public record VoidInvoiceRequest(string Reason);

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] int offset = 0, [FromQuery] int limit = 50, [FromQuery] Guid? sessionId = null,
        [FromQuery] string? status = null, [FromQuery] Guid? customerId = null, [FromQuery] string? search = null,
        [FromQuery] DateTime? fromUtc = null, [FromQuery] DateTime? toUtc = null, CancellationToken ct = default)
    {
        var scope = branchAccess != null ? await branchAccess.ResolveScopeAsync(User, null, ct) : null;
        try
        {
            var (invoices, totalCount) = await billing.ListInvoicesPagedAsync(offset, limit, ct, sessionId, status, customerId, search, fromUtc, toUtc, scope?.FilterBranchId);
            if (ControllerContext?.HttpContext != null)
                Response.Headers["X-Total-Count"] = totalCount.ToString();
            return Ok(invoices.Select(ToResponse));
        }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpGet("payments")]
    public async Task<IActionResult> ListPayments(
        [FromQuery] int offset = 0, [FromQuery] int limit = 50, [FromQuery] Guid? invoiceId = null,
        [FromQuery] Guid? sessionId = null, [FromQuery] Guid? customerId = null, [FromQuery] string? status = null,
        [FromQuery] string? paymentMethod = null, [FromQuery] string? search = null, [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null, CancellationToken ct = default)
    {
        var scope = branchAccess != null ? await branchAccess.ResolveScopeAsync(User, null, ct) : null;
        try
        {
            var (payments, totalCount) = await billing.ListPaymentsPagedAsync(offset, limit, ct, invoiceId, sessionId, customerId, status, paymentMethod, search, fromUtc, toUtc, scope?.FilterBranchId);
            if (ControllerContext?.HttpContext != null)
                Response.Headers["X-Total-Count"] = totalCount.ToString();
            return Ok(payments.Select(payment => new
            {
                payment.Id, payment.InvoiceId, InvoiceNumber = payment.Invoice?.InvoiceNumber, payment.SessionId,
                CustomerId = payment.Session?.CustomerId, CustomerName = payment.Session?.CustomerName,
                CustomerPhone = payment.Session?.CustomerPhone, DeviceCode = payment.Session?.Device?.DeviceCode,
                DeviceDisplayName = payment.Session?.Device?.DisplayName, payment.PaymentType, payment.PaymentMethod,
                payment.PaymentReference, payment.Amount, payment.Currency, payment.PaymentStatus, payment.RecordedByUserId,
                RecordedByUsername = payment.RecordedByUser?.Username, payment.PaidAt, payment.CreatedAt
            }));
        }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Detail(Guid id, CancellationToken ct)
    {
        var invoice = await billing.GetInvoiceAsync(id, ct);
        if (invoice == null) return NotFound();
        if (branchAccess != null && invoice.Session != null)
            await branchAccess.EnsureEntityBranchAsync(User, invoice.Session.BranchId, null, ct);
        return Ok(ToResponse(invoice));
    }

    [HttpPost("{id:guid}/cash-confirmations")]
    public async Task<IActionResult> ConfirmCash(Guid id, CashConfirmation request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var staffId) || staffId == Guid.Empty) return Forbid();
        var existing = await billing.GetInvoiceAsync(id, ct);
        if (existing == null) return NotFound();
        if (branchAccess != null && existing.Session != null)
            await branchAccess.EnsureEntityBranchAsync(User, existing.Session.BranchId, null, ct);
        try { var payment = await billing.ConfirmCashAsync(id, request.Amount, request.IdempotencyKey, staffId, ct, request.AllowPartial, request.Reference); return Ok(new { payment.Id, payment.InvoiceId, payment.Amount, payment.Currency, payment.PaymentStatus, payment.PaymentReference, payment.PaidAt }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("{id:guid}/payment-failures")]
    public async Task<IActionResult> RecordFailure(Guid id, PaymentFailureRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var staffId) || staffId == Guid.Empty) return Forbid();
        var existing = await billing.GetInvoiceAsync(id, ct);
        if (existing == null) return NotFound();
        if (branchAccess != null && existing.Session != null)
            await branchAccess.EnsureEntityBranchAsync(User, existing.Session.BranchId, null, ct);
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
        var existing = await billing.GetInvoiceAsync(id, ct);
        if (existing == null) return NotFound();
        if (branchAccess != null && existing.Session != null)
            await branchAccess.EnsureEntityBranchAsync(User, existing.Session.BranchId, null, ct);
        try { var refund = await billing.ConfirmCashRefundAsync(id, request.Amount, request.IdempotencyKey, adminId, ct, request.Reason, request.Reference); return Ok(new { refund.Id, refund.InvoiceId, refund.Amount, refund.Currency, refund.PaymentStatus, refund.PaymentReference, refund.PaidAt }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpGet("{id:guid}/receipt")]
    public async Task<IActionResult> GetReceipt(Guid id, CancellationToken ct)
    {
        if (receiptService == null) return NotFound();
        var existing = await billing.GetInvoiceAsync(id, ct);
        if (existing == null) return NotFound();
        if (branchAccess != null && existing.Session != null)
            await branchAccess.EnsureEntityBranchAsync(User, existing.Session.BranchId, null, ct);
        var receipt = await receiptService.BuildSessionInvoiceReceiptAsync(id, ct);
        return receipt == null ? NotFound() : Ok(receipt);
    }

    [HttpGet("{id:guid}/receipt.pdf")]
    public async Task<IActionResult> GetReceiptPdf(Guid id, CancellationToken ct)
    {
        if (receiptService == null) return NotFound();
        var existing = await billing.GetInvoiceAsync(id, ct);
        if (existing == null) return NotFound();
        if (branchAccess != null && existing.Session != null)
            await branchAccess.EnsureEntityBranchAsync(User, existing.Session.BranchId, null, ct);
        var receipt = await receiptService.BuildSessionInvoiceReceiptAsync(id, ct);
        if (receipt == null) return NotFound();
        var bytes = ReceiptService.BuildPdf(receipt);
        return File(bytes, "application/pdf", $"{receipt.ReceiptNumber}.pdf");
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("{id:guid}/void")]
    public async Task<IActionResult> VoidInvoice(Guid id, VoidInvoiceRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var adminId) || adminId == Guid.Empty) return Forbid();
        var existing = await billing.GetInvoiceAsync(id, ct);
        if (existing == null) return NotFound();
        if (branchAccess != null && existing.Session != null)
            await branchAccess.EnsureEntityBranchAsync(User, existing.Session.BranchId, null, ct);
        try { return Ok(ToResponse(await billing.VoidInvoiceAsync(id, request.Reason, adminId, ct))); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    private static object ToResponse(GamingCafe.Api.Models.SessionInvoice invoice)
    {
        var paidAmount = decimal.Round(invoice.Payments.Where(payment => payment.PaymentStatus is "PAID" or "REFUNDED").Sum(payment => payment.Amount), 2);
        return new
        {
            invoice.Id, invoice.SessionId, invoice.InvoiceNumber, invoice.Subtotal, invoice.DiscountAmount, invoice.TaxAmount,
            invoice.TaxPercentageSnapshot, invoice.TotalAmount, PaidAmount = paidAmount,
            RemainingBalance = Math.Max(0m, decimal.Round(invoice.TotalAmount - paidAmount, 2)), invoice.Currency,
            invoice.InvoiceStatus, invoice.CreatedAtUtc, CustomerId = invoice.Session?.CustomerId, CustomerName = invoice.Session?.CustomerName,
            CustomerPhone = invoice.Session?.CustomerPhone, DeviceCode = invoice.Session?.Device?.DeviceCode,
            DeviceDisplayName = invoice.Session?.Device?.DisplayName, PricingType = invoice.Session?.PricingType,
            AppliedRateName = invoice.Session?.AppliedRateName, PackageName = invoice.Session?.PackageNameSnapshot,
            AllocatedDurationMinutes = invoice.Session?.AllocatedDurationMinutes, SessionStatus = invoice.Session?.SessionStatus,
            SessionPaymentStatus = invoice.Session?.PaymentStatus,
            Payments = invoice.Payments.OrderByDescending(payment => payment.PaidAt).Select(payment => new
            {
                payment.Id, payment.PaymentType, payment.Amount, payment.PaymentMethod, payment.PaymentStatus,
                payment.PaymentReference, payment.RecordedByUserId, RecordedByUsername = payment.RecordedByUser?.Username,
                payment.PaidAt, payment.CreatedAt
            })
        };
    }
}
