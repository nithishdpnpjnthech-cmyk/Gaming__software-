using System.Security.Claims;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GamingCafe.Api.Controllers;

/// <summary>
/// M02: the single finalized invoice of a completed gaming session.
/// GET reads it; POST creates it if it does not exist yet and is safe to repeat.
/// </summary>
[ApiController]
[Route("api/billing/sessions/{sessionId:guid}/final-invoice")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
public sealed class FinalInvoicesController(InvoiceFinalizationService finalization) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(Guid sessionId, CancellationToken ct)
    {
        var invoice = await finalization.GetAsync(sessionId, ct);
        return invoice is null
            ? NotFound(new { message = "This session has no final invoice." })
            : Ok(ToResponse(invoice, created: false));
    }

    /// <summary>201 with the new invoice; 200 with the existing invoice when the session is already finalized;
    /// 404 for an unknown session; 409 with reasons when the session is not eligible.</summary>
    [HttpPost]
    public async Task<IActionResult> Finalize(Guid sessionId, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId) || actorId == Guid.Empty) return Forbid();
        try
        {
            var result = await finalization.FinalizeAsync(sessionId, actorId, ct);
            var body = ToResponse(result.Invoice, result.Created);
            return result.Created
                ? CreatedAtAction(nameof(Get), new { sessionId }, body)
                : Ok(body);
        }
        catch (KeyNotFoundException) { return NotFound(new { message = "Session not found." }); }
        catch (FinalInvoiceNotEligibleException ex) { return Conflict(new { message = "The session is not eligible for a final invoice.", reasons = ex.Reasons }); }
    }

    private static object ToResponse(SessionFinalInvoice invoice, bool created) => new
    {
        invoice.Id,
        invoice.SessionId,
        invoice.FinalInvoiceNumber,
        Status = "FINALIZED",
        AlreadyFinalized = !created,
        invoice.Currency,
        invoice.BillingPolicy,
        invoice.TaxMethod,
        invoice.Subtotal,
        invoice.DiscountAmount,
        invoice.TaxAmount,
        invoice.TotalAmount,
        invoice.LineCount,
        invoice.SessionCompletedAtUtc,
        invoice.FinalizedAtUtc,
        invoice.FinalizedByUserId,
        invoice.FinalizationSource,
        Lines = invoice.Lines.OrderBy(l => l.LineNumber).Select(l => new
        {
            l.LineNumber, l.LineType, l.Description, l.Quantity, l.UnitPrice, l.LineSubtotal, l.DiscountAmount,
            l.LineTotal, l.TaxMethod, l.TaxPercentage, l.TaxAmount, l.SourceInvoiceId, l.SourceInvoiceNumber
        })
    };
}
