using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Route("api/sessions")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
public class SessionsController : ControllerBase
{
    private readonly IGamingSessionService _sessionService;

    public SessionsController(IGamingSessionService sessionService)
    {
        _sessionService = sessionService;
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
        return Ok(sessions);
    }

    [HttpGet("active")]
    public async Task<ActionResult<List<GamingSessionDto>>> GetActiveSessions()
    {
        var sessions = await _sessionService.GetActiveSessionsAsync();
        return Ok(sessions);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<GamingSessionDto>> GetSessionById(Guid id)
    {
        var session = await _sessionService.GetSessionByIdAsync(id);
        if (session == null) return NotFound(new { message = "Session not found." });
        return Ok(session);
    }

    [HttpGet("device/{deviceId:guid}/active")]
    public async Task<ActionResult<GamingSessionDto>> GetActiveSessionForDevice(Guid deviceId)
    {
        var session = await _sessionService.GetActiveSessionForDeviceAsync(deviceId);
        if (session == null) return NotFound(new { message = "No active session on this device." });
        return Ok(session);
    }

    [HttpPost("{id:guid}/pause")]
    [SessionIdempotency("pause")]
    public async Task<ActionResult<GamingSessionDto>> PauseSession(Guid id)
    {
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

    [HttpPost("{id:guid}/extend")]
    [SessionIdempotency("extend")]
    public async Task<ActionResult<GamingSessionDto>> ExtendSession(Guid id, [FromBody] ExtendSessionRequestDto request)
    {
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

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("{id:guid}/cancel")]
    [SessionIdempotency("cancel")]
    public async Task<ActionResult<GamingSessionDto>> CancelSession(Guid id, [FromQuery] string reason = "ADMIN_CANCELLED")
    {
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
        try
        {
            var result = await _sessionService.RequestAttributedExtensionAsync(id, request.AdditionalMinutes,
                GetCurrentUserId(), null, HttpContext.RequestAborted);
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
        return Ok(requests);
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("extension-requests/{requestId:guid}/review")]
    public async Task<ActionResult<SessionExtensionRequestDto>> ReviewExtensionRequest(Guid requestId, [FromBody] ReviewExtensionRequestDto review)
    {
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
