using System.Security.Claims;
using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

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
    TournamentService tournaments,
    GamingCafeDbContext? db = null,
    IBranchAccessService? branchAccess = null,
    ReceiptService? receiptService = null) : ControllerBase
{
    private Guid CurrentUserId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id) ? id : throw new UnauthorizedAccessException("User identity missing.");
    }

    // --- Cash Drawer ---
    [HttpGet("cash-drawer/current")]
    public async Task<IActionResult> GetCurrentShift(CancellationToken ct)
    {
        var scope = branchAccess != null ? await branchAccess.ResolveScopeAsync(User, null, ct) : null;
        return Ok(await cashDrawer.GetOpenShiftAsync(ct, scope?.FilterBranchId));
    }

    [HttpGet("cash-drawer/shifts")]
    public async Task<IActionResult> ListShifts([FromQuery] int limit = 50, CancellationToken ct = default)
    {
        var scope = branchAccess != null ? await branchAccess.ResolveScopeAsync(User, null, ct) : null;
        return Ok(await cashDrawer.ListShiftsAsync(limit, ct, scope?.FilterBranchId));
    }

    [HttpGet("cash-drawer/reconciliation")]
    public async Task<IActionResult> GetReconciliation([FromQuery] Guid? shiftId = null, [FromQuery] DateTime? dateUtc = null, CancellationToken ct = default) =>
        Ok(await cashDrawer.GetReconciliationSummaryAsync(shiftId, dateUtc, ct));

    [HttpPost("cash-drawer/shifts/open")]
    public async Task<IActionResult> OpenShift([FromBody] OpenShiftRequest req, CancellationToken ct)
    {
        var scope = branchAccess != null ? await branchAccess.ResolveScopeAsync(User, null, ct) : null;
        try { return Ok(await cashDrawer.OpenShiftAsync(req.OpeningBalance, req.Notes, CurrentUserId(), ct, scope?.EffectiveBranchId)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("cash-drawer/shifts/{id:guid}/movements")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> RecordMovement(Guid id, [FromBody] CashMovementRequest req, CancellationToken ct)
    {
        if (db != null && branchAccess != null)
        {
            var sb = await db.CashDrawerShifts.AsNoTracking().Where(s => s.Id == id).Select(s => (Guid?)s.BranchId).FirstOrDefaultAsync(ct);
            if (sb.HasValue) await branchAccess.EnsureEntityBranchAsync(User, sb.Value, null, ct);
        }
        try { return Ok(await cashDrawer.RecordMovementAsync(id, req.MovementType, req.Amount, req.Reason, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("cash-drawer/shifts/{id:guid}/close")]
    public async Task<IActionResult> CloseShift(Guid id, [FromBody] CloseShiftRequest req, CancellationToken ct)
    {
        if (db != null && branchAccess != null)
        {
            var sb = await db.CashDrawerShifts.AsNoTracking().Where(s => s.Id == id).Select(s => (Guid?)s.BranchId).FirstOrDefaultAsync(ct);
            if (sb.HasValue) await branchAccess.EnsureEntityBranchAsync(User, sb.Value, null, ct);
        }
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
    public async Task<IActionResult> ListExpenses([FromQuery] DateTime? fromUtc, [FromQuery] DateTime? toUtc, CancellationToken ct)
    {
        var scope = branchAccess != null ? await branchAccess.ResolveScopeAsync(User, null, ct) : null;
        return Ok(await expenses.ListExpensesAsync(fromUtc, toUtc, ct, scope?.FilterBranchId));
    }

    [HttpPost("expenses")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> CreateExpense([FromBody] CreateExpenseRequest req, CancellationToken ct)
    {
        var scope = branchAccess != null ? await branchAccess.ResolveScopeAsync(User, null, ct) : null;
        try { return Ok(await expenses.CreateExpenseAsync(req.CategoryId, req.Amount, req.Description, req.ExpenseDateUtc ?? DateTime.UtcNow, CurrentUserId(), ct, scope?.EffectiveBranchId)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("expenses/{id:guid}/reverse")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> ReverseExpense(Guid id, [FromBody] ReasonRequest req, CancellationToken ct)
    {
        if (db != null && branchAccess != null)
        {
            var eb = await db.Expenses.AsNoTracking().Where(e => e.Id == id).Select(e => (Guid?)e.BranchId).FirstOrDefaultAsync(ct);
            if (eb.HasValue) await branchAccess.EnsureEntityBranchAsync(User, eb.Value, null, ct);
        }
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
        if (db != null && branchAccess != null)
        {
            var ib = await db.SessionInvoices.AsNoTracking().Where(i => i.Id == invoiceId).Select(i => i.Session != null ? (Guid?)i.Session.BranchId : null).FirstOrDefaultAsync(ct);
            if (ib.HasValue) await branchAccess.EnsureEntityBranchAsync(User, ib.Value, null, ct);
        }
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
    public async Task<IActionResult> ListPosProducts(CancellationToken ct)
    {
        var scope = branchAccess != null ? await branchAccess.ResolveScopeAsync(User, null, ct) : null;
        return Ok(await pos.ListProductsAsync(ct, scope?.FilterBranchId));
    }

    [HttpPost("pos/products")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> CreatePosProduct([FromBody] CreatePosProductRequest req, CancellationToken ct)
    {
        var scope = branchAccess != null ? await branchAccess.ResolveScopeAsync(User, null, ct) : null;
        try { return Ok(await pos.CreateProductAsync(req.CategoryId, req.Name, req.SellingPrice, req.StockQuantity, req.IsAvailable, CurrentUserId(), ct, scope?.EffectiveBranchId)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPut("pos/products/{id:guid}")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> UpdatePosProduct(Guid id, [FromBody] UpdatePosProductRequest req, CancellationToken ct)
    {
        if (db != null && branchAccess != null)
        {
            var pb = await db.PosProducts.AsNoTracking().Where(p => p.Id == id).Select(p => (Guid?)p.BranchId).FirstOrDefaultAsync(ct);
            if (pb.HasValue) await branchAccess.EnsureEntityBranchAsync(User, pb.Value, null, ct);
        }
        try { return Ok(await pos.UpdateProductAsync(id, req.Name, req.SellingPrice, req.IsAvailable, req.RestockDelta, req.Reason, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpGet("pos/orders")]
    public async Task<IActionResult> ListPosOrders([FromQuery] int limit = 50, CancellationToken ct = default)
    {
        var scope = branchAccess != null ? await branchAccess.ResolveScopeAsync(User, null, ct) : null;
        return Ok(await pos.ListOrdersAsync(limit, ct, scope?.FilterBranchId));
    }

    [HttpGet("pos/stock-movements")]
    public async Task<IActionResult> ListStockMovements([FromQuery] Guid? productId, CancellationToken ct)
    {
        var scope = branchAccess != null ? await branchAccess.ResolveScopeAsync(User, null, ct) : null;
        return Ok(await pos.ListStockMovementsAsync(productId, ct, scope?.FilterBranchId));
    }

    [HttpPost("pos/orders")]
    public async Task<IActionResult> CreatePosOrder([FromBody] CreatePosOrderRequest req, CancellationToken ct)
    {
        var scope = branchAccess != null ? await branchAccess.ResolveScopeAsync(User, null, ct) : null;
        if (db != null && branchAccess != null)
        {
            if (req.CustomerId.HasValue)
            {
                var cb = await db.Customers.AsNoTracking().Where(c => c.Id == req.CustomerId.Value).Select(c => (Guid?)c.BranchId).FirstOrDefaultAsync(ct);
                if (cb.HasValue) await branchAccess.EnsureEntityBranchAsync(User, cb.Value, null, ct);
            }
            if (req.SessionId.HasValue)
            {
                var sb = await db.GamingSessions.AsNoTracking().Where(s => s.Id == req.SessionId.Value).Select(s => (Guid?)s.BranchId).FirstOrDefaultAsync(ct);
                if (sb.HasValue) await branchAccess.EnsureEntityBranchAsync(User, sb.Value, null, ct);
            }
        }
        try
        {
            var items = (req.Items ?? []).Select(i => (i.ProductId, i.Quantity)).ToList();
            return Ok(await pos.CreateOrderAsync(items, req.PaymentMethod, req.CustomerId, req.SessionId, CurrentUserId(), ct, scope?.EffectiveBranchId));
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("pos/orders/{id:guid}/cancel")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> CancelPosOrder(Guid id, [FromBody] ReasonRequest req, CancellationToken ct)
    {
        if (db != null && branchAccess != null)
        {
            var ob = await db.PosOrders.AsNoTracking().Where(o => o.Id == id).Select(o => (Guid?)o.BranchId).FirstOrDefaultAsync(ct);
            if (ob.HasValue) await branchAccess.EnsureEntityBranchAsync(User, ob.Value, null, ct);
        }
        try { return Ok(await pos.CancelOrderAsync(id, req.Reason, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpGet("pos/orders/{id:guid}/receipt")]
    public async Task<IActionResult> GetPosOrderReceipt(Guid id, CancellationToken ct)
    {
        if (db == null || receiptService == null) return NotFound();
        var ob = await db.PosOrders.AsNoTracking().Where(o => o.Id == id).Select(o => (Guid?)o.BranchId).FirstOrDefaultAsync(ct);
        if (!ob.HasValue) return NotFound();
        if (branchAccess != null) await branchAccess.EnsureEntityBranchAsync(User, ob.Value, null, ct);
        var receipt = await receiptService.BuildPosOrderReceiptAsync(id, ct);
        return receipt == null ? NotFound() : Ok(receipt);
    }

    [HttpGet("pos/orders/{id:guid}/receipt.pdf")]
    public async Task<IActionResult> GetPosOrderReceiptPdf(Guid id, CancellationToken ct)
    {
        if (db == null || receiptService == null) return NotFound();
        var ob = await db.PosOrders.AsNoTracking().Where(o => o.Id == id).Select(o => (Guid?)o.BranchId).FirstOrDefaultAsync(ct);
        if (!ob.HasValue) return NotFound();
        if (branchAccess != null) await branchAccess.EnsureEntityBranchAsync(User, ob.Value, null, ct);
        var receipt = await receiptService.BuildPosOrderReceiptAsync(id, ct);
        if (receipt == null) return NotFound();
        return File(ReceiptService.BuildPdf(receipt), "application/pdf", $"{receipt.ReceiptNumber}.pdf");
    }

    // --- Bookings ---
    [HttpGet("bookings")]
    public async Task<IActionResult> ListBookings([FromQuery] string? status, [FromQuery] DateTime? fromUtc, [FromQuery] DateTime? toUtc, CancellationToken ct)
    {
        var scope = branchAccess != null ? await branchAccess.ResolveScopeAsync(User, null, ct) : null;
        return Ok(await bookings.ListBookingsAsync(status, fromUtc, toUtc, ct, scope?.FilterBranchId));
    }

    [HttpPost("bookings")]
    public async Task<IActionResult> CreateBooking([FromBody] CreateBookingRequest req, CancellationToken ct)
    {
        if (db != null && branchAccess != null)
        {
            var dbBranch = await db.Devices.AsNoTracking().Where(d => d.Id == req.DeviceId).Select(d => (Guid?)d.BranchId).FirstOrDefaultAsync(ct);
            if (dbBranch.HasValue) await branchAccess.EnsureEntityBranchAsync(User, dbBranch.Value, null, ct);
            var cbBranch = await db.Customers.AsNoTracking().Where(c => c.Id == req.CustomerId).Select(c => (Guid?)c.BranchId).FirstOrDefaultAsync(ct);
            if (cbBranch.HasValue) await branchAccess.EnsureEntityBranchAsync(User, cbBranch.Value, null, ct);
        }
        try { return Ok(await bookings.CreateBookingAsync(req.CustomerId, req.DeviceId, req.StartTimeUtc, req.DurationMinutes, req.Notes, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("bookings/{id:guid}/confirm")]
    public async Task<IActionResult> ConfirmBooking(Guid id, CancellationToken ct)
    {
        if (db != null && branchAccess != null)
        {
            var bb = await db.StationBookings.AsNoTracking().Where(b => b.Id == id).Select(b => (Guid?)b.BranchId).FirstOrDefaultAsync(ct);
            if (bb.HasValue) await branchAccess.EnsureEntityBranchAsync(User, bb.Value, null, ct);
        }
        try { return Ok(await bookings.ConfirmBookingAsync(id, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("bookings/{id:guid}/cancel")]
    public async Task<IActionResult> CancelBooking(Guid id, [FromBody] OptionalReasonRequest? req, CancellationToken ct)
    {
        if (db != null && branchAccess != null)
        {
            var bb = await db.StationBookings.AsNoTracking().Where(b => b.Id == id).Select(b => (Guid?)b.BranchId).FirstOrDefaultAsync(ct);
            if (bb.HasValue) await branchAccess.EnsureEntityBranchAsync(User, bb.Value, null, ct);
        }
        try { return Ok(await bookings.CancelBookingAsync(id, req?.Reason, CurrentUserId(), ct)); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("bookings/{id:guid}/convert-session")]
    public async Task<IActionResult> ConvertBooking(Guid id, CancellationToken ct)
    {
        if (db != null && branchAccess != null)
        {
            var bb = await db.StationBookings.AsNoTracking().Where(b => b.Id == id).Select(b => (Guid?)b.BranchId).FirstOrDefaultAsync(ct);
            if (bb.HasValue) await branchAccess.EnsureEntityBranchAsync(User, bb.Value, null, ct);
        }
        try
        {
            var (booking, session) = await bookings.ConvertToSessionAsync(id, CurrentUserId(), ct);
            return Ok(new { booking, session });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    // --- Games Library ---
    [HttpGet("games")]
    public async Task<IActionResult> ListGames([FromQuery] string? search, [FromQuery] string? category, [FromQuery] bool? availableOnly, CancellationToken ct)
    {
        var scope = branchAccess != null ? await branchAccess.ResolveScopeAsync(User, null, ct) : null;
        return Ok(await games.ListGamesAsync(search, category, availableOnly, ct, scope?.FilterBranchId));
    }

    [HttpPost("games")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> CreateGame([FromBody] SaveGameRequest req, CancellationToken ct)
    {
        try
        {
            await EnsureGameAssignmentsAccessibleAsync(req.DeviceIds ?? [], ct);
            return Ok(await games.CreateGameAsync(req.Title, req.Category, req.Publisher, req.IsAvailable, req.DeviceIds ?? [], CurrentUserId(), req.DeviceLaunches, req.ArtworkDataUri, ct));
        }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPut("games/{id:guid}")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> UpdateGame(Guid id, [FromBody] SaveGameRequest req, CancellationToken ct)
    {
        try
        {
            await EnsureGameAssignmentsAccessibleAsync(req.DeviceIds ?? [], ct);
            await EnsureExistingGameAssignmentsAccessibleAsync(id, ct);
            return Ok(await games.UpdateGameAsync(id, req.Title, req.Category, req.Publisher, req.IsAvailable, req.DeviceIds ?? [], CurrentUserId(), req.DeviceLaunches, req.ArtworkDataUri, ct));
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    private async Task EnsureGameAssignmentsAccessibleAsync(IEnumerable<Guid> deviceIds, CancellationToken ct)
    {
        if (db == null || branchAccess == null) return;
        var ids = deviceIds.Distinct().ToArray();
        if (ids.Length == 0) return;
        var devices = await db.Devices.AsNoTracking().Where(device => ids.Contains(device.Id))
            .Select(device => new { device.Id, device.BranchId }).ToListAsync(ct);
        if (devices.Count != ids.Length) throw new ArgumentException("One or more selected gaming PCs do not exist.");
        foreach (var device in devices)
            await branchAccess.EnsureEntityBranchAsync(User, device.BranchId, null, ct);
    }

    private async Task EnsureExistingGameAssignmentsAccessibleAsync(Guid gameId, CancellationToken ct)
    {
        if (db == null || branchAccess == null) return;
        var branches = await db.GameDevices.AsNoTracking().Where(assignment => assignment.GameId == gameId)
            .Select(assignment => assignment.Device!.BranchId).Distinct().ToListAsync(ct);
        foreach (var branchId in branches)
            await branchAccess.EnsureEntityBranchAsync(User, branchId, null, ct);
    }

    [HttpPost("games/{id:guid}/launch")]
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    public async Task<IActionResult> LaunchApprovedGame(Guid id, [FromBody] LaunchGameRequest request,
        [FromServices] IDeviceCommandService commands, CancellationToken ct)
    {
        if (request.DeviceId == Guid.Empty) return BadRequest(new { message = "A target gaming PC is required." });
        if (db == null) return StatusCode(503, new { message = "Game launch service is unavailable." });

        var assignment = await db.GameDevices.AsNoTracking().Include(x => x.Game).Include(x => x.Device)
            .SingleOrDefaultAsync(x => x.GameId == id && x.DeviceId == request.DeviceId, ct);
        if (assignment?.Game is not { IsAvailable: true } || assignment.Device?.RegistrationStatus != "APPROVED" ||
            string.IsNullOrWhiteSpace(assignment.ExecutablePath))
            return Conflict(new { message = "This game is not configured as launchable on the selected approved PC." });
        if (branchAccess != null)
            await branchAccess.EnsureEntityBranchAsync(User, assignment.Device.BranchId, null, ct);

        var now = DateTime.UtcNow;
        var sessionIsPlayable = await db.GamingSessions.AsNoTracking().AnyAsync(s => s.DeviceId == request.DeviceId &&
            s.SessionStatus == "ACTIVE" && s.ActualEndTimeUtc == null && s.EndTimeUtc > now, ct);
        if (!sessionIsPlayable) return Conflict(new { message = "A currently playable session is required before launching a game." });

        var command = await commands.DispatchCommandAsync(request.DeviceId, CurrentUserId(), CommandTypes.LaunchGame,
            $"Launch approved game {assignment.Game.Title}", 60, ct, JsonSerializer.Serialize(new { gameId = id }));
        return Ok(new { commandId = command!.Id, command.CommandStatus, command.ExpiresAt });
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
    public record UpdatePosProductRequest(string Name, decimal SellingPrice, bool IsAvailable, int? RestockDelta, string? Reason);
    public record PosOrderItemInput(Guid ProductId, int Quantity);
    public record CreatePosOrderRequest(List<PosOrderItemInput> Items, string PaymentMethod, Guid? CustomerId, Guid? SessionId);
    public record CreateBookingRequest(Guid CustomerId, Guid DeviceId, DateTime StartTimeUtc, int DurationMinutes, string? Notes);
    public record SaveGameRequest(string Title, string Category, string? Publisher, bool IsAvailable, List<Guid>? DeviceIds,
        List<GameDeviceLaunch>? DeviceLaunches = null, string? ArtworkDataUri = null);
    public record LaunchGameRequest(Guid DeviceId);
    public record CreateTournamentRequest(string Name, Guid GameId, DateTime ScheduledAtUtc, int MaxParticipants);
    public record RegisterParticipantRequest(Guid? CustomerId, string ParticipantName);
    public record UpdateTournamentStatusRequest(string Status);
    public record RecordTournamentResultRequest(Guid? WinnerParticipantId, string? ResultNotes);
}
