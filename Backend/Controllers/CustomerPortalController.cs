using System.Security.Claims;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GamingCafe.Api.Controllers;

/// <summary>
/// Customer registration, sign-in and recovery for gaming PCs. Only an approved gaming PC (Device role, through its Agent)
/// can call these routes, so the station is always known from the device token; staff and browser tokens are refused.
/// The customer's own session is the opaque token in the X-GCMS-Customer-Session header, bound to that station.
/// </summary>
[ApiController]
[Route("api/customer-portal")]
[Authorize(Roles = "Device")]
[EnableRateLimiting("StationPortalPolicy")] // passwords and codes are limited much more tightly (AuthPolicy, below)
[RequestSizeLimit(16 * 1024)]
public sealed class CustomerPortalController(CustomerAuthService auth, CustomerSessionService? customerSessions = null, FoodOrderService? food = null) : ControllerBase
{
    public const string SessionHeader = "X-GCMS-Customer-Session";

    public sealed record RegisterRequest(string FullName, string Mobile, string Username, string Password, string ConfirmPassword, string? Email, bool AcceptTerms, string? TermsVersion);
    public sealed record VerifyRequest(Guid ChallengeId, string Code);
    public sealed record LoginRequest(string Identifier, string Password);
    public sealed record RecoveryRequest(string Identifier);
    public sealed record CompleteRecoveryRequest(Guid ChallengeId, string Code, string NewPassword, string ConfirmPassword);
    public sealed record ResendRequest(Guid ChallengeId);
    public sealed record StartSessionRequest(Guid PackageId, string IdempotencyKey);

    private bool TryDevice(out Guid deviceId) =>
        Guid.TryParse(User.FindFirstValue("device_id") ?? User.FindFirstValue(ClaimTypes.NameIdentifier), out deviceId);

    private async Task<IActionResult> Run<T>(Func<Guid, Task<T>> action)
    {
        if (!TryDevice(out var deviceId)) return Forbid();
        try { return Ok(await action(deviceId)); }
        catch (CustomerAuthException ex) { return StatusCode(ex.Status, new { code = ex.Code, message = ex.Message }); }
    }

    [HttpPost("register")]
    [EnableRateLimiting("AuthPolicy")]
    public Task<IActionResult> Register([FromBody] RegisterRequest r) => Run(d => auth.StartRegistrationAsync(d,
        new CustomerRegistrationRequest(r.FullName, r.Mobile, r.Username, r.Password, r.ConfirmPassword, r.Email, r.AcceptTerms, r.TermsVersion), HttpContext.RequestAborted));

    [HttpPost("register/verify")]
    [EnableRateLimiting("AuthPolicy")]
    public Task<IActionResult> VerifyRegistration([FromBody] VerifyRequest r) => Run(d => auth.VerifyRegistrationAsync(d, r.ChallengeId, r.Code, HttpContext.RequestAborted));

    [HttpPost("login")]
    [EnableRateLimiting("AuthPolicy")]
    public Task<IActionResult> Login([FromBody] LoginRequest r) => Run(d => auth.StartLoginAsync(d, r.Identifier, r.Password, HttpContext.RequestAborted));

    [HttpPost("login/verify")]
    [EnableRateLimiting("AuthPolicy")]
    public Task<IActionResult> VerifyLogin([FromBody] VerifyRequest r) => Run(d => auth.VerifyLoginAsync(d, r.ChallengeId, r.Code, HttpContext.RequestAborted));

    [HttpPost("otp/resend")]
    [EnableRateLimiting("AuthPolicy")]
    public Task<IActionResult> Resend([FromBody] ResendRequest r) => Run(d => auth.ResendAsync(d, r.ChallengeId, HttpContext.RequestAborted));

    [HttpPost("recovery")]
    [EnableRateLimiting("AuthPolicy")]
    public Task<IActionResult> StartRecovery([FromBody] RecoveryRequest r) => Run(d => auth.StartRecoveryAsync(d, r.Identifier, HttpContext.RequestAborted));

    [HttpPost("recovery/complete")]
    [EnableRateLimiting("AuthPolicy")]
    public Task<IActionResult> CompleteRecovery([FromBody] CompleteRecoveryRequest r) => Run(async d =>
    {
        await auth.CompleteRecoveryAsync(d, r.ChallengeId, r.Code, r.NewPassword, r.ConfirmPassword, HttpContext.RequestAborted);
        return new { message = "Your password was changed. Sign in with the new password." };
    });

    [HttpGet("me")]
    public async Task<IActionResult> Me()
    {
        if (!TryDevice(out var deviceId)) return Forbid();
        var customer = await auth.GetSessionCustomerAsync(deviceId, Request.Headers[SessionHeader].ToString(), HttpContext.RequestAborted);
        return customer is null ? Unauthorized(new { code = "signed_out", message = "Please sign in again." }) : Ok(customer);
    }

    /// <summary>Packages the signed-in customer can start here now (price, reservation limit, wallet balance).</summary>
    [HttpGet("offers")]
    public async Task<IActionResult> Offers()
    {
        if (!TryDevice(out var deviceId)) return Forbid();
        var customer = await auth.GetSessionCustomerAsync(deviceId, Request.Headers[SessionHeader].ToString(), HttpContext.RequestAborted);
        if (customer is null) return Unauthorized(new { code = "signed_out", message = "Please sign in again." });
        if (customerSessions is null) return StatusCode(503);
        return Ok(await customerSessions.GetOffersAsync(deviceId, customer.CustomerId, HttpContext.RequestAborted));
    }

    /// <summary>Starts a paid session on this station from the customer's wallet (idempotent per request key).</summary>
    [HttpPost("sessions/start")]
    public async Task<IActionResult> StartSession([FromBody] StartSessionRequest request)
    {
        if (!TryDevice(out var deviceId)) return Forbid();
        var customer = await auth.GetSessionCustomerAsync(deviceId, Request.Headers[SessionHeader].ToString(), HttpContext.RequestAborted);
        if (customer is null) return Unauthorized(new { code = "signed_out", message = "Please sign in again." });
        if (customerSessions is null) return StatusCode(503);
        try { return Ok(await customerSessions.StartAsync(deviceId, customer.CustomerId, request.PackageId, request.IdempotencyKey, HttpContext.RequestAborted)); }
        catch (CustomerAuthException ex) { return StatusCode(ex.Status, new { code = ex.Code, message = ex.Message }); }
    }

    public sealed record ExtendSessionRequest(int Minutes, string IdempotencyKey);

    /// <summary>Extension choices for the signed-in customer's running session (limited by a following reservation).</summary>
    [HttpGet("extension-options")]
    public async Task<IActionResult> ExtensionOptions()
    {
        if (!TryDevice(out var deviceId)) return Forbid();
        var customer = await auth.GetSessionCustomerAsync(deviceId, Request.Headers[SessionHeader].ToString(), HttpContext.RequestAborted);
        if (customer is null) return Unauthorized(new { code = "signed_out", message = "Please sign in again." });
        if (customerSessions is null) return StatusCode(503);
        try { return Ok(await customerSessions.GetExtensionOptionsAsync(deviceId, customer.CustomerId, HttpContext.RequestAborted)); }
        catch (CustomerAuthException ex) { return StatusCode(ex.Status, new { code = ex.Code, message = ex.Message }); }
    }

    /// <summary>The signed-in customer's current bill for the running session on this station.</summary>
    [HttpGet("bill")]
    public async Task<IActionResult> Bill()
    {
        if (!TryDevice(out var deviceId)) return Forbid();
        var customer = await auth.GetSessionCustomerAsync(deviceId, Request.Headers[SessionHeader].ToString(), HttpContext.RequestAborted);
        if (customer is null) return Unauthorized(new { code = "signed_out", message = "Please sign in again." });
        if (customerSessions is null) return StatusCode(503);
        try { return Ok(await customerSessions.GetBillAsync(deviceId, customer.CustomerId, HttpContext.RequestAborted)); }
        catch (CustomerAuthException ex) { return StatusCode(ex.Status, new { code = ex.Code, message = ex.Message }); }
    }

    /// <summary>Adds time to the running session, paid from the wallet (idempotent per request key).</summary>
    [HttpPost("sessions/extend")]
    public async Task<IActionResult> Extend([FromBody] ExtendSessionRequest request)
    {
        if (!TryDevice(out var deviceId)) return Forbid();
        var customer = await auth.GetSessionCustomerAsync(deviceId, Request.Headers[SessionHeader].ToString(), HttpContext.RequestAborted);
        if (customer is null) return Unauthorized(new { code = "signed_out", message = "Please sign in again." });
        if (customerSessions is null) return StatusCode(503);
        try { return Ok(await customerSessions.ExtendAsync(deviceId, customer.CustomerId, request.Minutes, request.IdempotencyKey, HttpContext.RequestAborted)); }
        catch (CustomerAuthException ex) { return StatusCode(ex.Status, new { code = ex.Code, message = ex.Message }); }
    }

    public sealed record MenuImageRequest(Guid ProductId);
    public sealed record FoodOrderRequest(List<FoodCartLine> Items, decimal ExpectedTotal, string IdempotencyKey, string? Note);

    /// <summary>The food menu of this station's branch (photos are fetched one by one and cached on the PC).</summary>
    [HttpGet("menu")]
    public Task<IActionResult> Menu() => AsCustomer((device, customer) => food!.GetMenuAsync(device, customer, HttpContext.RequestAborted));

    [HttpPost("menu/image")]
    public Task<IActionResult> MenuImage([FromBody] MenuImageRequest request) => AsCustomer(async (device, _) =>
        (object?)await food!.GetPictureAsync(device, request.ProductId, HttpContext.RequestAborted) ?? new { productId = request.ProductId });

    /// <summary>Orders food to the seat, paid from the wallet (idempotent per request key).</summary>
    [HttpPost("food-orders")]
    public Task<IActionResult> PlaceFoodOrder([FromBody] FoodOrderRequest request) => AsCustomer((device, customer) =>
        food!.PlaceAsync(device, customer, request.Items, request.ExpectedTotal, request.IdempotencyKey, request.Note, HttpContext.RequestAborted));

    [HttpGet("food-orders")]
    public Task<IActionResult> FoodOrders() => AsCustomer((device, customer) => food!.ListForSessionAsync(device, customer, HttpContext.RequestAborted));

    private async Task<IActionResult> AsCustomer<T>(Func<Guid, Guid, Task<T>> action)
    {
        if (!TryDevice(out var deviceId)) return Forbid();
        var customer = await auth.GetSessionCustomerAsync(deviceId, Request.Headers[SessionHeader].ToString(), HttpContext.RequestAborted);
        if (customer is null) return Unauthorized(new { code = "signed_out", message = "Please sign in again." });
        if (food is null) return StatusCode(503);
        try { return Ok(await action(deviceId, customer.CustomerId)); }
        catch (CustomerAuthException ex) { return StatusCode(ex.Status, new { code = ex.Code, message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { code = "not_possible", message = ex.Message }); }
    }

    public sealed record ActivationQuery(Guid SessionId);

    /// <summary>
    /// Activation of a session started on this station: ACTIVATING, ACTIVE, REFUNDED (PC could not be unlocked) or REVIEW.
    /// Device-scoped (no customer session needed): a failed activation signs the customer out.
    /// </summary>
    [HttpPost("sessions/activation")]
    public async Task<IActionResult> Activation([FromBody] ActivationQuery query)
    {
        if (!TryDevice(out var deviceId)) return Forbid();
        if (customerSessions is null) return StatusCode(503);
        var status = await customerSessions.GetActivationAsync(deviceId, query.SessionId, HttpContext.RequestAborted);
        return status is null ? NotFound(new { code = "not_found", message = "Session not found." }) : Ok(status);
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        if (!TryDevice(out var deviceId)) return Forbid();
        await auth.LogoutAsync(deviceId, Request.Headers[SessionHeader].ToString(), HttpContext.RequestAborted);
        return Ok(new { message = "Signed out." });
    }
}

/// <summary>Admin management of device enrollment codes. The code is returned once, at creation.</summary>
[ApiController]
[Route("api/devices/enrollment-codes")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN")]
public sealed class DeviceEnrollmentCodesController(DeviceEnrollmentService enrollment) : ControllerBase
{
    public sealed record CreateRequest(string? StationName, int ValidMinutes = 60, int MaxUses = 1);

    private Guid ActorId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var id) ? id : Guid.Empty;

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateRequest request)
    {
        if (ActorId == Guid.Empty) return Forbid();
        try { return Ok(await enrollment.CreateAsync(ActorId, request.StationName, request.ValidMinutes, request.MaxUses, HttpContext.RequestAborted)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpGet]
    public async Task<IActionResult> List() => Ok(await enrollment.ListAsync(HttpContext.RequestAborted));

    [HttpPost("{id:guid}/revoke")]
    public async Task<IActionResult> Revoke(Guid id)
    {
        if (ActorId == Guid.Empty) return Forbid();
        return await enrollment.RevokeAsync(id, ActorId, HttpContext.RequestAborted) ? Ok(new { message = "Revoked." }) : NotFound();
    }
}
