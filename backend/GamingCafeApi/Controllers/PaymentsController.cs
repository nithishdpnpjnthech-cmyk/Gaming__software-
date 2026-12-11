using System.Globalization;
using System.Security.Claims;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GamingCafe.Api.Controllers;

/// <summary>
/// M02 payment recording, receipts and day-end reconciliation.
/// Staff record payments; refunds, voids, corrections and the day-end record need an administrator.
/// Every write takes an idempotency key: a retry with the same key and body returns the first result
/// (header <c>Idempotent-Replayed: true</c>); the same key with a different body returns 409.
/// </summary>
[ApiController]
[Route("api/billing")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
public sealed class PaymentsController(BillingService billing, PaymentReconciliationService reconciliation) : ControllerBase
{
    public sealed record RecordPaymentRequest(decimal Amount, string PaymentMethod, string IdempotencyKey, string? Reference = null, bool AllowPartial = false);
    public sealed record RefundRequest(decimal Amount, string IdempotencyKey, string Reason, string? Reference = null);
    public sealed record VoidRequest(string IdempotencyKey, string Reason);
    public sealed record AdjustmentRequest(decimal Amount, string IdempotencyKey, string Reason);
    public sealed record DayEndRequest(string BusinessDate, string? Notes = null);

    [HttpPost("invoices/{invoiceId:guid}/payments")]
    public Task<IActionResult> RecordPayment(Guid invoiceId, RecordPaymentRequest request, CancellationToken ct) =>
        Run(actor => billing.RecordPaymentAsync(invoiceId, request.Amount, request.PaymentMethod, request.IdempotencyKey, actor, ct,
            request.AllowPartial, request.Reference));

    [HttpGet("invoices/{invoiceId:guid}/balance")]
    public async Task<IActionResult> Balance(Guid invoiceId, CancellationToken ct)
    {
        try
        {
            var (invoice, balance) = await billing.GetBalanceAsync(invoiceId, ct);
            return Ok(BalanceView(invoice, balance));
        }
        catch (KeyNotFoundException) { return NotFound(); }
    }

    [HttpGet("invoices/{invoiceId:guid}/receipts")]
    public async Task<IActionResult> InvoiceReceipts(Guid invoiceId, CancellationToken ct) =>
        Ok((await billing.ListReceiptsForInvoiceAsync(invoiceId, ct)).Select(ReceiptView));

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("payments/{paymentId:guid}/refunds")]
    public Task<IActionResult> Refund(Guid paymentId, RefundRequest request, CancellationToken ct) =>
        Run(actor => billing.RefundPaymentAsync(paymentId, request.Amount, request.IdempotencyKey, request.Reason, actor, ct, request.Reference));

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("payments/{paymentId:guid}/void")]
    public Task<IActionResult> Void(Guid paymentId, VoidRequest request, CancellationToken ct) =>
        Run(actor => billing.VoidPaymentAsync(paymentId, request.IdempotencyKey, request.Reason, actor, ct));

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("payments/{paymentId:guid}/adjustments")]
    public Task<IActionResult> Adjust(Guid paymentId, AdjustmentRequest request, CancellationToken ct) =>
        Run(actor => billing.AdjustPaymentAsync(paymentId, request.Amount, request.IdempotencyKey, request.Reason, actor, ct));

    [HttpGet("payments/{paymentId:guid}/receipt")]
    public async Task<IActionResult> PaymentReceipt(Guid paymentId, CancellationToken ct) =>
        await billing.GetReceiptForPaymentAsync(paymentId, ct) is { } receipt ? Ok(ReceiptView(receipt)) : NotFound();

    [HttpGet("receipts/{receiptNumber}")]
    public async Task<IActionResult> Receipt(string receiptNumber, CancellationToken ct) =>
        await billing.GetReceiptByNumberAsync(receiptNumber, ct) is { } receipt ? Ok(ReceiptView(receipt)) : NotFound();

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpGet("reconciliation/daily")]
    public async Task<IActionResult> PreviewDayEnd([FromQuery] string date, CancellationToken ct)
    {
        if (!TryParseDate(date, out var businessDate)) return BadRequest(new { message = "date must be yyyy-MM-dd." });
        var recorded = await reconciliation.GetRecordedAsync(businessDate, ct);
        return Ok(new { recorded = recorded != null, reconciliation = recorded ?? await reconciliation.PreviewAsync(businessDate, ct) });
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("reconciliation/daily")]
    public async Task<IActionResult> RecordDayEnd(DayEndRequest request, CancellationToken ct)
    {
        if (!TryActor(out var actor)) return Forbid();
        if (!TryParseDate(request.BusinessDate, out var businessDate)) return BadRequest(new { message = "businessDate must be yyyy-MM-dd." });
        try { return Ok(await reconciliation.RecordAsync(businessDate, request.Notes, actor, ct)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    private async Task<IActionResult> Run(Func<Guid, Task<PaymentOutcome>> operation)
    {
        if (!TryActor(out var actor)) return Forbid();
        try
        {
            var outcome = await operation(actor);
            if (outcome.Replayed) Response.Headers["Idempotent-Replayed"] = "true";
            return Ok(OutcomeView(outcome));
        }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (IdempotencyKeyReusedException ex) { return Conflict(new { code = "IDEMPOTENCY_KEY_REUSED", message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    private bool TryActor(out Guid actor) =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out actor) && actor != Guid.Empty;

    private static bool TryParseDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    internal static object OutcomeView(PaymentOutcome outcome) => new
    {
        outcome.Replayed,
        Payment = PaymentView(outcome.Payment),
        Receipt = outcome.Receipt == null ? null : ReceiptView(outcome.Receipt),
        Invoice = BalanceView(outcome.Invoice, outcome.Balance)
    };

    internal static object PaymentView(SessionPayment p) => new
    {
        p.Id,
        p.InvoiceId,
        p.SessionId,
        p.PaymentType,
        p.PaymentMethod,
        p.Amount,
        p.Currency,
        p.PaymentStatus,
        p.PaymentReference,
        p.RelatedPaymentId,
        p.Reason,
        p.IdempotencyKey,
        p.RecordedByUserId,
        p.PaidAt,
        p.CreatedAt
    };

    internal static object ReceiptView(PaymentReceipt r) => new
    {
        r.Id,
        r.ReceiptNumber,
        r.ReceiptType,
        r.PaymentId,
        r.InvoiceId,
        r.Amount,
        r.Currency,
        r.PaymentMethod,
        r.PaymentReference,
        r.PaidAtUtc,
        r.IssuedByUserId,
        IssuedByUsername = r.IssuedByUser?.Username,
        r.InvoiceTotal,
        r.AmountSettledAfter,
        r.AmountRefundedAfter,
        r.OutstandingAfter,
        r.IssuedAtUtc
    };

    internal static object BalanceView(SessionInvoice invoice, InvoiceBalance b) => new
    {
        invoice.Id,
        invoice.InvoiceNumber,
        invoice.InvoiceStatus,
        invoice.Currency,
        b.InvoiceTotal,
        b.LegacyDiscount,
        b.AmountDue,
        b.Settled,
        b.Refunded,
        b.NetReceived,
        b.Outstanding
    };
}
