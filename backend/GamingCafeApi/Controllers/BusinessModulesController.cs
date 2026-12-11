using System.Security.Claims;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
[Route("api")]
public class BusinessModulesController(
    CashDrawerService cashDrawer,
    ExpenseService expenses,
    OfferService offers,
    PosService pos,
    BookingService bookings,
    GameLibraryService games,
    TournamentService tournaments) : ControllerBase
{
    private Guid CurrentUserId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id) ? id : throw new UnauthorizedAccessException("User identity missing.");
    }

    // --- Cash Drawer ---
    [HttpGet("cash-drawer/current")]
    public async Task<IActionResult> GetCurrentShift(CancellationToken ct) =>
        Ok(await cashDrawer.GetOpenShiftAsync(ct));

    [HttpGet("cash-drawer/shifts")]
    public async Task<IActionResult> ListShifts([FromQuery] int limit = 50, CancellationToken ct = default) =>
        Ok(await cashDrawer.ListShiftsAsync(limit, ct));

    [HttpGet("cash-drawer/reconciliation")]
    public async Task<IActionResult> GetReconciliation([FromQuery] Guid? shiftId = null, [FromQuery] DateTime? dateUtc = null, CancellationToken ct = default) =>
        Ok(await cashDrawer.GetReconciliationSummaryAsync(shiftId, dateUtc, ct));

    [HttpPost("cash-drawer/shifts/open")]
    public async Task<IActionResult> OpenShift([FromBody] OpenShiftRequest req, CancellationToken ct)
    {
        try { return Ok(await cashDrawer.OpenShiftAsync(req.OpeningBalance, req.Notes, CurrentUserId(), ct)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("cash-drawer/shifts/{id:guid}/movements")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> RecordMovement(Guid id, [FromBody] CashMovementRequest req, CancellationToken ct)
    {
        try { return Ok(await cashDrawer.RecordMovementAsync(id, req.MovementType, req.Amount, req.Reason, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("cash-drawer/shifts/{id:guid}/close")]
    public async Task<IActionResult> CloseShift(Guid id, [FromBody] CloseShiftRequest req, CancellationToken ct)
    {
        try { return Ok(await cashDrawer.CloseShiftAsync(id, req.ActualClosingCash, req.Notes, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    // --- Expenses ---
    [HttpGet("expenses/categories")]
    public async Task<IActionResult> ListExpenseCategories(CancellationToken ct) =>
        Ok(await expenses.ListCategoriesAsync(ct));

    [HttpPost("expenses/categories")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> CreateExpenseCategory([FromBody] NameRequest req, CancellationToken ct)
    {
        try { return Ok(await expenses.CreateCategoryAsync(req.Name, CurrentUserId(), ct)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpGet("expenses")]
    public async Task<IActionResult> ListExpenses([FromQuery] DateTime? fromUtc, [FromQuery] DateTime? toUtc, CancellationToken ct) =>
        Ok(await expenses.ListExpensesAsync(fromUtc, toUtc, ct));

    [HttpPost("expenses")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> CreateExpense([FromBody] CreateExpenseRequest req, CancellationToken ct)
    {
        try { return Ok(await expenses.CreateExpenseAsync(req.CategoryId, req.Amount, req.Description, req.ExpenseDateUtc ?? DateTime.UtcNow, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("expenses/{id:guid}/reverse")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> ReverseExpense(Guid id, [FromBody] ReasonRequest req, CancellationToken ct)
    {
        try { return Ok(await expenses.ReverseExpenseAsync(id, req.Reason, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    // --- Offers ---
    [HttpGet("offers")]
    public async Task<IActionResult> ListOffers(CancellationToken ct) =>
        Ok(await offers.ListOffersAsync(ct));

    [HttpPost("offers")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> CreateOffer([FromBody] CreateOfferRequest req, CancellationToken ct)
    {
        try { return Ok(await offers.CreateOfferAsync(req.Name, req.Code, req.DiscountType, req.DiscountValue, req.ValidFromUtc, req.ValidToUtc, CurrentUserId(), ct)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPatch("offers/{id:guid}/active")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> ToggleOffer(Guid id, [FromBody] ToggleActiveRequest req, CancellationToken ct)
    {
        try { return Ok(await offers.SetOfferActiveAsync(id, req.IsActive, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
    }

    [HttpPost("billing/invoices/{invoiceId:guid}/apply-offer")]
    public async Task<IActionResult> ApplyOffer(Guid invoiceId, [FromBody] ApplyOfferRequest req, CancellationToken ct)
    {
        try { return Ok(await offers.ApplyOfferToInvoiceAsync(invoiceId, req.Code, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    // --- Food & POS ---
    [HttpGet("pos/categories")]
    public async Task<IActionResult> ListPosCategories(CancellationToken ct) =>
        Ok(await pos.ListCategoriesAsync(ct));

    [HttpPost("pos/categories")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> CreatePosCategory([FromBody] NameRequest req, CancellationToken ct)
    {
        try { return Ok(await pos.CreateCategoryAsync(req.Name, CurrentUserId(), ct)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpGet("pos/products")]
    public async Task<IActionResult> ListPosProducts(CancellationToken ct) =>
        Ok(await pos.ListProductsAsync(ct));

    [HttpPost("pos/products")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> CreatePosProduct([FromBody] CreatePosProductRequest req, CancellationToken ct)
    {
        try { return Ok(await pos.CreateProductAsync(req.CategoryId, req.Name, req.SellingPrice, req.StockQuantity, req.IsAvailable, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPut("pos/products/{id:guid}")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> UpdatePosProduct(Guid id, [FromBody] UpdatePosProductRequest req, CancellationToken ct)
    {
        try { return Ok(await pos.UpdateProductAsync(id, req.Name, req.SellingPrice, req.IsAvailable, req.RestockDelta, req.Reason, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpGet("pos/orders")]
    public async Task<IActionResult> ListPosOrders([FromQuery] int limit = 50, CancellationToken ct = default) =>
        Ok(await pos.ListOrdersAsync(limit, ct));

    [HttpGet("pos/stock-movements")]
    public async Task<IActionResult> ListStockMovements([FromQuery] Guid? productId, CancellationToken ct) =>
        Ok(await pos.ListStockMovementsAsync(productId, ct));

    [HttpPost("pos/orders/quote")]
    public async Task<IActionResult> QuotePosOrder([FromBody] PosQuoteRequest req, CancellationToken ct)
    {
        try { return Ok(await pos.QuoteOrderAsync(ReadPosItems(req.Items), ct)); }
        catch (PosStockException ex) { return StockConflict(ex); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    private IActionResult StockConflict(PosStockException ex) =>
        Conflict(new { code = "INSUFFICIENT_STOCK", message = ex.Message, ex.ProductId, ex.RequestedQuantity, ex.AvailableQuantity });

    private static List<(Guid ProductId, int Quantity)> ReadPosItems(List<PosOrderItemInput?>? items) =>
        (items ?? []).Select(item => item == null
            ? throw new ArgumentException("Order lines must contain a product and quantity.")
            : (item.ProductId, item.Quantity)).ToList();

    [HttpPost("pos/orders")]
    public async Task<IActionResult> CreatePosOrder([FromBody] CreatePosOrderRequest req, CancellationToken ct)
    {
        try
        {
            return Ok(await pos.CreateOrderAsync(ReadPosItems(req.Items), req.PaymentMethod, req.CustomerId, req.SessionId, CurrentUserId(), ct, req.RequestId, req.ExpectedTotal));
        }
        catch (PosStockException ex) { return StockConflict(ex); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("pos/orders/{id:guid}/cancel")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> CancelPosOrder(Guid id, [FromBody] ReasonRequest req, CancellationToken ct)
    {
        try { return Ok(await pos.CancelOrderAsync(id, req.Reason, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    // --- Bookings ---
    [HttpGet("bookings")]
    public async Task<IActionResult> ListBookings(
        [FromQuery] string? status,
        [FromQuery] DateTime? fromUtc,
        [FromQuery] DateTime? toUtc,
        [FromQuery] Guid? deviceId,
        [FromQuery] Guid? customerId,
        CancellationToken ct) =>
        Ok(await bookings.ListBookingsAsync(status, fromUtc, toUtc, deviceId, customerId, ct));

    [HttpGet("bookings/availability")]
    public async Task<IActionResult> CheckBookingAvailability(
        [FromQuery] DateTime? startTimeUtc,
        [FromQuery] int durationMinutes = 60,
        [FromQuery] Guid? deviceId = null,
        [FromQuery] Guid? excludeBookingId = null,
        CancellationToken ct = default)
    {
        if (!startTimeUtc.HasValue)
            return BadRequest(new { message = "startTimeUtc is required." });

        try { return Ok(await bookings.CheckAvailabilityAsync(startTimeUtc.Value, durationMinutes, deviceId, excludeBookingId, ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("bookings")]
    public async Task<IActionResult> CreateBooking([FromBody] CreateBookingRequest req, CancellationToken ct)
    {
        try { return Ok(await bookings.CreateBookingAsync(req.CustomerId, req.DeviceId, req.StartTimeUtc, req.DurationMinutes, req.Notes, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (BookingConflictException ex) { return Conflict(new { message = ex.Message, conflicts = ex.Conflicts }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPut("bookings/{id:guid}")]
    public async Task<IActionResult> UpdateBooking(Guid id, [FromBody] CreateBookingRequest req, CancellationToken ct)
    {
        try { return Ok(await bookings.UpdateBookingAsync(id, req.CustomerId, req.DeviceId, req.StartTimeUtc, req.DurationMinutes, req.Notes, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (BookingConflictException ex) { return Conflict(new { message = ex.Message, conflicts = ex.Conflicts }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("bookings/{id:guid}/confirm")]
    public async Task<IActionResult> ConfirmBooking(Guid id, CancellationToken ct)
    {
        try { return Ok(await bookings.ConfirmBookingAsync(id, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (BookingConflictException ex) { return Conflict(new { message = ex.Message, conflicts = ex.Conflicts }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("bookings/{id:guid}/cancel")]
    public async Task<IActionResult> CancelBooking(Guid id, [FromBody] OptionalReasonRequest? req, CancellationToken ct)
    {
        try { return Ok(await bookings.CancelBookingAsync(id, req?.Reason, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("bookings/{id:guid}/convert-session")]
    public async Task<IActionResult> ConvertBooking(Guid id, CancellationToken ct)
    {
        try
        {
            var (booking, session) = await bookings.ConvertToSessionAsync(id, CurrentUserId(), ct);
            return Ok(new { booking, session });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    // --- Games Library ---
    [HttpGet("games")]
    public async Task<IActionResult> ListGames([FromQuery] string? search, [FromQuery] string? category, [FromQuery] bool? availableOnly, CancellationToken ct) =>
        Ok(await games.ListGamesAsync(search, category, availableOnly, ct));

    [HttpPost("games")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> CreateGame([FromBody] SaveGameRequest req, CancellationToken ct)
    {
        try { return Ok(await games.CreateGameAsync(req.Title, req.Category, req.Publisher, req.IsAvailable, req.DeviceIds ?? [], CurrentUserId(), ct)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPut("games/{id:guid}")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> UpdateGame(Guid id, [FromBody] SaveGameRequest req, CancellationToken ct)
    {
        try { return Ok(await games.UpdateGameAsync(id, req.Title, req.Category, req.Publisher, req.IsAvailable, req.DeviceIds ?? [], CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    // --- Tournaments ---
    [HttpGet("tournaments")]
    public async Task<IActionResult> ListTournaments(CancellationToken ct) =>
        Ok(await tournaments.ListTournamentsAsync(ct));

    [HttpPost("tournaments")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> CreateTournament([FromBody] CreateTournamentRequest req, CancellationToken ct)
    {
        try { return Ok(await tournaments.CreateTournamentAsync(req.Name, req.GameId, req.ScheduledAtUtc, req.MaxParticipants, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("tournaments/{id:guid}/participants")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> RegisterParticipant(Guid id, [FromBody] RegisterParticipantRequest req, CancellationToken ct)
    {
        try { return Ok(await tournaments.RegisterParticipantAsync(id, req.CustomerId, req.ParticipantName, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpDelete("tournaments/{id:guid}/participants/{participantId:guid}")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> RemoveParticipant(Guid id, Guid participantId, CancellationToken ct)
    {
        try { await tournaments.RemoveParticipantAsync(id, participantId, CurrentUserId(), ct); return NoContent(); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
    }

    [HttpPatch("tournaments/{id:guid}/status")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> UpdateTournamentStatus(Guid id, [FromBody] UpdateTournamentStatusRequest req, CancellationToken ct)
    {
        try { return Ok(await tournaments.UpdateStatusAsync(id, req.Status, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("tournaments/{id:guid}/results")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> RecordTournamentResult(Guid id, [FromBody] RecordTournamentResultRequest req, CancellationToken ct)
    {
        try { return Ok(await tournaments.RecordResultAsync(id, req.WinnerParticipantId, req.ResultNotes, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    public record OpenShiftRequest(decimal OpeningBalance, string? Notes);
    public record CashMovementRequest(string MovementType, decimal Amount, string Reason);
    public record CloseShiftRequest(decimal ActualClosingCash, string? Notes);
    public record NameRequest(string Name);
    public record ReasonRequest(string Reason);
    public record OptionalReasonRequest(string? Reason);
    public record CreateExpenseRequest(Guid CategoryId, decimal Amount, string Description, DateTime? ExpenseDateUtc);
    public record CreateOfferRequest(string Name, string Code, string DiscountType, decimal DiscountValue, DateTime ValidFromUtc, DateTime ValidToUtc);
    public record ToggleActiveRequest(bool IsActive);
    public record ApplyOfferRequest(string Code);
    public record CreatePosProductRequest(Guid CategoryId, string Name, decimal SellingPrice, int StockQuantity, bool IsAvailable = true);
    public record UpdatePosProductRequest(string? Name, decimal? SellingPrice, bool? IsAvailable, int? RestockDelta, string? Reason);
    public record PosOrderItemInput(Guid ProductId, int Quantity);
    public record PosQuoteRequest(List<PosOrderItemInput?> Items);
    public record CreatePosOrderRequest(List<PosOrderItemInput?> Items, string PaymentMethod, Guid? CustomerId, Guid? SessionId, Guid? RequestId = null, decimal? ExpectedTotal = null);
    public record CreateBookingRequest(Guid CustomerId, Guid DeviceId, DateTime StartTimeUtc, int DurationMinutes, string? Notes);
    public record SaveGameRequest(string Title, string Category, string? Publisher, bool IsAvailable, List<Guid>? DeviceIds);
    public record CreateTournamentRequest(string Name, Guid GameId, DateTime ScheduledAtUtc, int MaxParticipants);
    public record RegisterParticipantRequest(Guid? CustomerId, string ParticipantName);
    public record UpdateTournamentStatusRequest(string Status);
    public record RecordTournamentResultRequest(Guid? WinnerParticipantId, string? ResultNotes);
}
