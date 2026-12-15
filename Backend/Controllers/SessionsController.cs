using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using GamingCafe.Api.Data;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Route("api/sessions")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
public class SessionsController : ControllerBase
{
    private readonly IGamingSessionService _sessionService;
    private readonly GamingCafeDbContext? _db;
    private readonly IBranchAccessService? _branchAccess;
    private readonly ReceiptService? _receiptService;

    public SessionsController(
        IGamingSessionService sessionService,
        GamingCafeDbContext? db = null,
        IBranchAccessService? branchAccess = null,
        ReceiptService? receiptService = null)
    {
        _sessionService = sessionService;
        _db = db;
        _branchAccess = branchAccess;
        _receiptService = receiptService;
    }

    private async Task EnsureSessionBranchAsync(Guid sessionId, CancellationToken ct)
    {
        if (_db == null || _branchAccess == null) return;
        var branchId = await _db.GamingSessions.AsNoTracking()
            .Where(s => s.Id == sessionId)
            .Select(s => (Guid?)s.BranchId)
            .FirstOrDefaultAsync(ct);
        if (branchId.HasValue)
            await _branchAccess.EnsureEntityBranchAsync(User, branchId.Value, null, ct);
    }

    private async Task EnsureDeviceBranchAsync(Guid deviceId, CancellationToken ct)
    {
        if (_db == null || _branchAccess == null) return;
        var branchId = await _db.Devices.AsNoTracking()
            .Where(d => d.Id == deviceId)
            .Select(d => (Guid?)d.BranchId)
            .FirstOrDefaultAsync(ct);
        if (branchId.HasValue)
            await _branchAccess.EnsureEntityBranchAsync(User, branchId.Value, null, ct);
    }

    private Guid GetCurrentUserId()
    {
        var idClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(idClaim, out var id) ? id : Guid.Empty;
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("start")]
    [SessionIdempotency("start")]
    public async Task<ActionResult<GamingSessionDto>> StartSession([FromBody] StartSessionRequestDto request)
    {
        try
        {
            var ct = HttpContext?.RequestAborted ?? default;
            if (request.StationId is Guid stationId && _db != null && _branchAccess != null)
            {
                var stBranch = await _db.Stations.AsNoTracking().Where(s => s.Id == stationId).Select(s => (Guid?)s.BranchId).FirstOrDefaultAsync(ct);
                if (stBranch.HasValue) await _branchAccess.EnsureEntityBranchAsync(User, stBranch.Value, null, ct);
            }
            else if (request.DeviceId != Guid.Empty)
            {
                await EnsureDeviceBranchAsync(request.DeviceId, ct);
            }

            var adminId = GetCurrentUserId();
            var session = await _sessionService.StartSessionAsync(request, adminId);
            return Ok(session);
        }
        catch (PricingConfigurationException ex)
        {
            return Conflict(ex.ToResponse());
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (SessionConflictException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet]
    public async Task<ActionResult<List<GamingSessionDto>>> GetAllSessions([FromQuery] string? status, [FromQuery] int limit = 100)
    {
        var sessions = await _sessionService.GetAllSessionsAsync(status, limit);
        if (_db != null && _branchAccess != null)
        {
            var scope = await _branchAccess.ResolveScopeAsync(User, null, HttpContext?.RequestAborted ?? default);
            if (scope.FilterBranchId is { } branchId && sessions.Count > 0)
            {
                var ids = sessions.Select(s => s.Id).ToHashSet();
                var allowedIds = (await _db.GamingSessions.AsNoTracking()
                    .Where(s => ids.Contains(s.Id) && s.BranchId == branchId)
                    .Select(s => s.Id)
                    .ToListAsync(HttpContext?.RequestAborted ?? default)).ToHashSet();
                sessions = sessions.Where(s => allowedIds.Contains(s.Id)).ToList();
            }
        }
        return Ok(sessions);
    }

    [HttpGet("active")]
    public async Task<ActionResult<List<GamingSessionDto>>> GetActiveSessions()
    {
        var sessions = await _sessionService.GetActiveSessionsAsync();
        if (_db != null && _branchAccess != null)
        {
            var scope = await _branchAccess.ResolveScopeAsync(User, null, HttpContext?.RequestAborted ?? default);
            if (scope.FilterBranchId is { } branchId && sessions.Count > 0)
            {
                var ids = sessions.Select(s => s.Id).ToHashSet();
                var allowedIds = (await _db.GamingSessions.AsNoTracking()
                    .Where(s => ids.Contains(s.Id) && s.BranchId == branchId)
                    .Select(s => s.Id)
                    .ToListAsync(HttpContext?.RequestAborted ?? default)).ToHashSet();
                sessions = sessions.Where(s => allowedIds.Contains(s.Id)).ToList();
            }
        }
        return Ok(sessions);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<GamingSessionDto>> GetSessionById(Guid id)
    {
        await EnsureSessionBranchAsync(id, HttpContext?.RequestAborted ?? default);
        var session = await _sessionService.GetSessionByIdAsync(id);
        if (session == null) return NotFound(new { message = "Session not found." });
        return Ok(session);
    }

    [HttpGet("device/{deviceId:guid}/active")]
    public async Task<ActionResult<GamingSessionDto>> GetActiveSessionForDevice(Guid deviceId)
    {
        await EnsureDeviceBranchAsync(deviceId, HttpContext?.RequestAborted ?? default);
        var session = await _sessionService.GetActiveSessionForDeviceAsync(deviceId);
        if (session == null) return NotFound(new { message = "No active session on this device." });
        return Ok(session);
    }

    [HttpPost("{id:guid}/pause")]
    [SessionIdempotency("pause")]
    public async Task<ActionResult<GamingSessionDto>> PauseSession(Guid id)
    {
        await EnsureSessionBranchAsync(id, HttpContext?.RequestAborted ?? default);
        try
        {
            var adminId = GetCurrentUserId();
            var session = await _sessionService.PauseSessionAsync(id, adminId);
            return Ok(session);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (SessionConflictException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("{id:guid}/resume")]
    [SessionIdempotency("resume")]
    public async Task<ActionResult<GamingSessionDto>> ResumeSession(Guid id)
    {
        await EnsureSessionBranchAsync(id, HttpContext?.RequestAborted ?? default);
        try
        {
            var adminId = GetCurrentUserId();
            var session = await _sessionService.ResumeSessionAsync(id, adminId);
            return Ok(session);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (SessionConflictException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// How far the session may be extended before the next blocking reservation (minus the preparation buffer). Never
    /// includes who booked the station. Used by the extend dialogs so unavailable durations are not offered.
    /// </summary>
    [HttpGet("{id:guid}/extension-limits")]
    public async Task<ActionResult<ExtensionLimit>> GetExtensionLimits(Guid id)
    {
        var ct = HttpContext?.RequestAborted ?? default;
        await EnsureSessionBranchAsync(id, ct);
        if (_db is null) return StatusCode(503, new { message = "Extension limits need the database." });
        var session = await _db.GamingSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (session is null) return NotFound(new { message = "Session not found." });
        if (session.SessionStatus is not (SessionStatuses.Active or SessionStatuses.Paused))
            return Conflict(new { message = "Only an active or paused session can be extended." });
        return Ok(await StationOccupancyGuard.GetExtensionLimitAsync(_db, session, DateTime.UtcNow, ct));
    }

    [HttpPost("{id:guid}/extend")]
    [SessionIdempotency("extend")]
    public async Task<ActionResult<GamingSessionDto>> ExtendSession(Guid id, [FromBody] ExtendSessionRequestDto request)
    {
        await EnsureSessionBranchAsync(id, HttpContext?.RequestAborted ?? default);
        try
        {
            var adminId = GetCurrentUserId();
            var session = await _sessionService.ExtendSessionAsync(id, request, adminId);
            return Ok(session);
        }
        catch (PricingConfigurationException ex)
        {
            return Conflict(ex.ToResponse());
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (SessionConflictException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("{id:guid}/end")]
    [SessionIdempotency("end")]
    public async Task<ActionResult<GamingSessionDto>> EndSession(Guid id, [FromQuery] string reason = "ADMIN_ENDED")
    {
        await EnsureSessionBranchAsync(id, HttpContext?.RequestAborted ?? default);
        try
        {
            var adminId = GetCurrentUserId();
            var session = await _sessionService.EndSessionAsync(id, adminId, reason);
            return Ok(session);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (SessionConflictException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    [HttpGet("{id:guid}/receipt")]
    public async Task<IActionResult> GetSessionReceipt(Guid id, CancellationToken ct)
    {
        if (_db == null || _receiptService == null) return NotFound();
        await EnsureSessionBranchAsync(id, ct);
        var invoiceId = await _db.SessionInvoices.AsNoTracking()
            .Where(i => i.SessionId == id)
            .OrderByDescending(i => i.CreatedAtUtc)
            .Select(i => (Guid?)i.Id)
            .FirstOrDefaultAsync(ct);
        if (!invoiceId.HasValue) return NotFound(new { message = "No invoice found for session." });
        var receipt = await _receiptService.BuildSessionInvoiceReceiptAsync(invoiceId.Value, ct);
        return receipt == null ? NotFound() : Ok(receipt);
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("{id:guid}/cancel")]
    [SessionIdempotency("cancel")]
    public async Task<ActionResult<GamingSessionDto>> CancelSession(Guid id, [FromQuery] string reason = "ADMIN_CANCELLED")
    {
        await EnsureSessionBranchAsync(id, HttpContext?.RequestAborted ?? default);
        try
        {
            var adminId = GetCurrentUserId();
            var session = await _sessionService.CancelSessionAsync(id, adminId, reason);
            return Ok(session);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (SessionConflictException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("{id:guid}/discount")]
    public async Task<ActionResult<GamingSessionDto>> ApplyDiscount(Guid id, [FromBody] ApplyDiscountRequestDto request)
    {
        await EnsureSessionBranchAsync(id, HttpContext?.RequestAborted ?? default);
        try
        {
            var adminId = GetCurrentUserId();
            var session = await _sessionService.ApplyDiscountAsync(id, request, adminId);
            return Ok(session);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("rates")]
    public async Task<ActionResult<List<SessionRateDto>>> GetRates()
    {
        var rates = await _sessionService.GetRatesAsync();
        return Ok(rates);
    }

    [HttpGet("{id:guid}/events")]
    public async Task<ActionResult<List<SessionEventDto>>> GetSessionEvents(Guid id)
    {
        await EnsureSessionBranchAsync(id, HttpContext?.RequestAborted ?? default);
        var events = await _sessionService.GetSessionEventsAsync(id);
        return Ok(events);
    }

    [HttpGet("packages")]
    public async Task<ActionResult<List<SessionPackageDto>>> GetPackages()
    {
        var packages = await _sessionService.GetPackagesAsync();
        return Ok(packages);
    }

    [HttpGet("calculate-price")]
    public async Task<ActionResult<PriceCalculationResultDto>> CalculatePrice(
        [FromQuery] string pricingType,
        [FromQuery] int durationMinutes,
        [FromQuery] Guid? packageId = null,
        [FromQuery] decimal discount = 0,
        [FromQuery] Guid? rateId = null,
        [FromQuery] Guid? deviceId = null,
        [FromQuery] Guid? customerId = null)
    {
        try
        {
            var ct = HttpContext?.RequestAborted ?? default;
            if (User?.IsInRole("SUPER_ADMIN") == true || User?.IsInRole("ADMIN") == true)
            {
                Response.Headers.CacheControl = "no-store";
                return Ok(await _sessionService.CreateQuoteAsync(new CreateQuoteRequestDto
                {
                    PricingType = pricingType,
                    DurationMinutes = durationMinutes,
                    PackageId = packageId,
                    DiscountAmount = discount,
                    RateId = rateId,
                    DeviceId = deviceId,
                    CustomerId = customerId
                }, GetCurrentUserId(), ct));
            }
            return Ok(await _sessionService.CalculatePriceAsync(pricingType, durationMinutes, packageId, discount, ct, rateId));
        }
        catch (PricingConfigurationException ex) { return Conflict(ex.ToResponse()); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    /// <summary>Creates a binding, persisted quote. Pass its id as quoteId when starting the session.</summary>
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("quotes")]
    public async Task<ActionResult<PriceCalculationResultDto>> CreateQuote([FromBody] CreateQuoteRequestDto request)
    {
        try
        {
            var quote = await _sessionService.CreateQuoteAsync(request, GetCurrentUserId());
            return Ok(quote);
        }
        catch (PricingConfigurationException ex) { return Conflict(ex.ToResponse()); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpGet("quotes/{quoteId:guid}")]
    public async Task<ActionResult<PriceCalculationResultDto>> GetQuote(Guid quoteId)
    {
        var quote = await _sessionService.GetQuoteAsync(quoteId);
        return quote == null ? NotFound(new { message = "Quote not found." }) : Ok(quote);
    }

    // -------------------------------------------------------------
    // Extension Requests Workflow
    // -------------------------------------------------------------

    [HttpPost("{id:guid}/extension-requests")]
    public async Task<ActionResult<SessionExtensionRequestDto>> RequestExtension(Guid id, [FromBody] ClientExtensionRequestDto request)
    {
        await EnsureSessionBranchAsync(id, HttpContext?.RequestAborted ?? default);
        try
        {
            var result = await _sessionService.RequestExtensionAsync(id, request.AdditionalMinutes);
            return Ok(result);
        }
        catch (PricingConfigurationException ex)
        {
            return Conflict(ex.ToResponse());
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (SessionConflictException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("extension-requests/pending")]
    public async Task<ActionResult<List<SessionExtensionRequestDto>>> GetPendingExtensionRequests()
    {
        var requests = await _sessionService.GetPendingExtensionRequestsAsync();
        if (_db != null && _branchAccess != null)
        {
            var scope = await _branchAccess.ResolveScopeAsync(User, null, HttpContext?.RequestAborted ?? default);
            if (scope.FilterBranchId is { } branchId && requests.Count > 0)
            {
                var ids = requests.Select(r => r.SessionId).ToHashSet();
                var allowedIds = (await _db.GamingSessions.AsNoTracking()
                    .Where(s => ids.Contains(s.Id) && s.BranchId == branchId)
                    .Select(s => s.Id)
                    .ToListAsync(HttpContext?.RequestAborted ?? default)).ToHashSet();
                requests = requests.Where(r => allowedIds.Contains(r.SessionId)).ToList();
            }
        }
        return Ok(requests);
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("extension-requests/{requestId:guid}/review")]
    public async Task<ActionResult<SessionExtensionRequestDto>> ReviewExtensionRequest(Guid requestId, [FromBody] ReviewExtensionRequestDto review)
    {
        if (_db != null && _branchAccess != null)
        {
            var extBranch = await _db.SessionExtensionRequests.AsNoTracking()
                .Where(e => e.Id == requestId)
                .Select(e => e.Session != null ? (Guid?)e.Session.BranchId : null)
                .FirstOrDefaultAsync(HttpContext?.RequestAborted ?? default);
            if (extBranch.HasValue)
                await _branchAccess.EnsureEntityBranchAsync(User, extBranch.Value, null, HttpContext?.RequestAborted ?? default);
        }
        try
        {
            var adminId = GetCurrentUserId();
            var result = await _sessionService.ReviewExtensionRequestAsync(requestId, review, adminId);
            return Ok(result);
        }
        catch (PricingConfigurationException ex)
        {
            return Conflict(ex.ToResponse());
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (SessionConflictException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }
}
