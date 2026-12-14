using System.Data;
using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Models;
using GamingCafe.Shared.Constants;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GamingCafe.Api.Services;

public sealed record FoodMenuCategory(Guid Id, string Name);
public sealed record FoodMenuItem(Guid ProductId, Guid CategoryId, string Name, decimal Price, bool SoldOut, Guid? ImageVersion);
public sealed record FoodMenu(IReadOnlyList<FoodMenuCategory> Categories, IReadOnlyList<FoodMenuItem> Items, decimal WalletBalance, string Currency,
    bool CanOrder, string? Notice);
public sealed record FoodMenuPicture(Guid ProductId, Guid Version, string DataUri);
public sealed record FoodCartLine(Guid ProductId, int Quantity);
public sealed record FoodOrderLine(string Name, int Quantity, decimal LineTotal);
public sealed record FoodOrderView(Guid Id, string OrderNumber, string Status, decimal Total, DateTime PlacedAtUtc, IReadOnlyList<FoodOrderLine> Lines,
    string? Note, string? StationName, string? CustomerName, string? CancellationReason);
public sealed record FoodOrderPlaced(FoodOrderView Order, decimal WalletBalance, bool AlreadyPlaced);

/// <summary>
/// Food ordered from a gaming PC during the player's session, paid from the wallet. The order, the stock movement and the wallet
/// debit are written in one serializable transaction, so they can never disagree. A retry with the same key returns the same
/// order. Cancelling returns the stock and the money exactly once.
/// </summary>
public sealed class FoodOrderService(GamingCafeDbContext db, CustomerWalletService wallets, CustomerSessionService customerSessions,
    IHubContext<AgentHub>? hub = null, ILogger<FoodOrderService>? logger = null)
{
    public const int MaxLines = 20;
    public const int MaxQuantity = 10;

    public async Task<FoodMenu> GetMenuAsync(Guid deviceId, Guid customerId, CancellationToken ct = default)
    {
        var branch = await db.Devices.AsNoTracking().Where(d => d.Id == deviceId).Select(d => d.BranchId).FirstAsync(ct);
        var products = await db.PosProducts.AsNoTracking().Where(p => p.BranchId == branch && p.IsAvailable && p.Category!.IsActive)
            .OrderBy(p => p.Name).Select(p => new { p.Id, p.CategoryId, p.Name, p.SellingPrice, p.StockQuantity, Category = p.Category!.Name }).ToListAsync(ct);
        var ids = products.Select(p => p.Id).ToList();
        var versions = await db.FoodProductImages.AsNoTracking().Where(i => ids.Contains(i.ProductId))
            .ToDictionaryAsync(i => i.ProductId, i => i.Version, ct);
        var categories = products.GroupBy(p => p.CategoryId).Select(g => new FoodMenuCategory(g.Key, g.First().Category)).OrderBy(c => c.Name).ToList();
        var items = products.Select(p => new FoodMenuItem(p.Id, p.CategoryId, p.Name, p.SellingPrice, p.StockQuantity <= 0,
            versions.TryGetValue(p.Id, out var v) ? v : null)).ToList();
        var wallet = await wallets.GetWalletStatusAsync(customerId, ct);
        var session = await ActiveSessionAsync(deviceId, customerId, ct);
        return new FoodMenu(categories, items, wallet.Balance, wallet.Currency, session is not null,
            session is null ? "Food can be ordered to your seat once your gaming session is running." : null);
    }

    public async Task<FoodMenuPicture?> GetPictureAsync(Guid deviceId, Guid productId, CancellationToken ct = default)
    {
        var branch = await db.Devices.AsNoTracking().Where(d => d.Id == deviceId).Select(d => d.BranchId).FirstAsync(ct);
        var picture = await db.FoodProductImages.AsNoTracking().Where(i => i.ProductId == productId && i.Product!.BranchId == branch && i.Product.IsAvailable)
            .Select(i => new { i.Version, i.Thumbnail }).FirstOrDefaultAsync(ct);
        return picture is null ? null : new FoodMenuPicture(productId, picture.Version, "data:image/jpeg;base64," + Convert.ToBase64String(picture.Thumbnail));
    }

    private Task<GamingSession?> ActiveSessionAsync(Guid deviceId, Guid customerId, CancellationToken ct) =>
        db.GamingSessions.AsNoTracking().Where(s => s.DeviceId == deviceId && s.CustomerId == customerId &&
                (s.SessionStatus == SessionStatuses.Active || s.SessionStatus == SessionStatuses.Paused))
            .OrderByDescending(s => s.StartTimeUtc).FirstOrDefaultAsync(ct);

    public async Task<FoodOrderPlaced> PlaceAsync(Guid deviceId, Guid customerId, IReadOnlyList<FoodCartLine>? lines, decimal expectedTotal,
        string idempotencyKey, string? note, CancellationToken ct = default)
    {
        var key = (idempotencyKey ?? string.Empty).Trim();
        if (key.Length is < 8 or > 64) throw new CustomerAuthException("invalid_request", "A request key is required.", 400);
        if (lines is null || lines.Count == 0 || lines.Count > MaxLines || lines.Any(l => l.Quantity is < 1 or > MaxQuantity))
            throw new CustomerAuthException("invalid_request", $"Choose 1 to {MaxLines} items, at most {MaxQuantity} of each.", 400);
        var cart = lines.GroupBy(l => l.ProductId).Select(g => new FoodCartLine(g.Key, g.Sum(l => l.Quantity))).ToList();
        if (cart.Any(l => l.Quantity > MaxQuantity)) throw new CustomerAuthException("invalid_request", $"At most {MaxQuantity} of each item.", 400);
        var marker = $"food:{customerId:N}:{key}";
        var cleanNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim()[..Math.Min(note.Trim().Length, 200)];

        if (await ReplayAsync(customerId, marker, ct) is { } replay) return replay;
        await customerSessions.EnsureSelfServiceActorAsync(ct);

        var foodOrderId = await InTransactionAsync(async token =>
        {
            // A duplicate that started after the first request committed: answer with that order before judging stock or money.
            if (await db.FoodOrders.AnyAsync(o => o.IdempotencyKey == marker, token)) return Guid.Empty;
            var session = await ActiveSessionAsync(deviceId, customerId, token)
                ?? throw new CustomerAuthException("no_active_session", "Food can be ordered to your seat while your session is running.", 409);
            var ids = cart.Select(l => l.ProductId).ToList();
            var products = await db.PosProducts.Include(p => p.Category).Where(p => ids.Contains(p.Id) && p.BranchId == session.BranchId).ToListAsync(token);
            var now = DateTime.UtcNow;
            var order = new PosOrder
            {
                Id = Guid.NewGuid(), BranchId = session.BranchId, OrderNumber = $"FOOD-{now:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
                CustomerId = customerId, SessionId = session.Id, PaymentMethod = "WALLET", PaymentStatus = "PAID",
                CreatedByUserId = CustomerSessionService.SelfServiceActorId, CreatedAtUtc = now,
            };
            foreach (var line in cart)
            {
                var product = products.FirstOrDefault(p => p.Id == line.ProductId);
                if (product is null || !product.IsAvailable || product.Category is { IsActive: false })
                    throw new CustomerAuthException("menu_changed", "An item in your cart is no longer on the menu. Please review your cart.", 409);
                if (product.StockQuantity < line.Quantity)
                    throw new CustomerAuthException("sold_out", product.StockQuantity <= 0 ? $"{product.Name} is sold out." : $"Only {product.StockQuantity} {product.Name} left.", 409);
                var lineTotal = decimal.Round(product.SellingPrice * line.Quantity, 2);
                order.TotalAmount += lineTotal;
                product.StockQuantity -= line.Quantity;
                product.UpdatedAtUtc = now;
                order.Items.Add(new PosOrderItem
                {
                    Id = Guid.NewGuid(), OrderId = order.Id, ProductId = product.Id, ProductNameSnapshot = product.Name,
                    UnitPriceSnapshot = product.SellingPrice, Quantity = line.Quantity, LineTotal = lineTotal,
                });
                db.PosStockMovements.Add(new PosStockMovement
                {
                    Id = Guid.NewGuid(), ProductId = product.Id, MovementType = "SALE", QuantityDelta = -line.Quantity, ReferenceId = order.Id,
                    Reason = $"Order {order.OrderNumber}", RecordedByUserId = CustomerSessionService.SelfServiceActorId, OccurredAtUtc = now,
                });
            }
            if (order.TotalAmount != expectedTotal)
                throw new CustomerAuthException("price_changed", "Prices have changed. Please review your cart before ordering.", 409);
            if (order.TotalAmount <= 0) throw new CustomerAuthException("menu_changed", "This order has nothing to pay. Please ask at the counter.", 409);

            WalletTransaction debit;
            try
            {
                debit = await wallets.StagePurchaseDebitAsync(customerId, order.TotalAmount, marker, CustomerSessionService.SelfServiceActorId,
                    session.Id, order.OrderNumber, "Food order from the gaming PC", token);
            }
            catch (InvalidOperationException ex) { throw new CustomerAuthException("payment_failed", ex.Message, 402); }
            var food = new FoodOrder
            {
                Id = Guid.NewGuid(), PosOrderId = order.Id, SessionId = session.Id, DeviceId = deviceId, CustomerId = customerId, IdempotencyKey = marker,
                Status = FoodOrderStatuses.New, Note = cleanNote, WalletTransactionId = debit.Id, CreatedAtUtc = now, UpdatedAtUtc = now,
            };
            db.PosOrders.Add(order);
            db.FoodOrders.Add(food);
            db.AuditLogs.Add(new AuditLog
            {
                UserId = CustomerSessionService.SelfServiceActorId, Action = "FOOD_ORDER_PLACED", TargetType = "PosOrder", TargetId = order.Id,
                Details = JsonSerializer.Serialize(new { order.OrderNumber, order.TotalAmount, sessionId = session.Id, deviceId }), OccurredAt = now,
            });
            db.NotificationOutbox.Add(new NotificationOutbox
            {
                EventType = "FOOD_ORDER_PLACED", TargetGroup = "AdminDashboard", MethodName = "FoodOrderPlaced", CreatedAtUtc = now, NextAttemptAtUtc = now,
                PayloadJson = JsonSerializer.Serialize(new { sessionId = session.Id, amount = order.TotalAmount, reason = order.OrderNumber, timestamp = now }),
            });
            return food.Id;
        }, ct);

        // A concurrent duplicate may have won: answer with whichever order carries this key.
        var placed = foodOrderId == Guid.Empty ? await ReplayAsync(customerId, marker, ct) : null;
        if (placed is not null) return placed;
        await NotifyStaffAsync(ct);
        var view = await ViewAsync(foodOrderId, ct);
        return new FoodOrderPlaced(view, (await wallets.GetWalletStatusAsync(customerId, ct)).Balance, false);
    }

    private async Task<FoodOrderPlaced?> ReplayAsync(Guid customerId, string marker, CancellationToken ct)
    {
        var existing = await db.FoodOrders.AsNoTracking().Where(o => o.IdempotencyKey == marker).Select(o => (Guid?)o.Id).FirstOrDefaultAsync(ct);
        return existing is null ? null
            : new FoodOrderPlaced(await ViewAsync(existing.Value, ct), (await wallets.GetWalletStatusAsync(customerId, ct)).Balance, true);
    }

    /// <summary>
    /// Runs the work in a serializable transaction and saves it, retrying when another change won the race. Returns Guid.Empty when
    /// a duplicate request key was committed by someone else.
    /// </summary>
    private async Task<Guid> InTransactionAsync(Func<CancellationToken, Task<Guid>> work, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            db.ChangeTracker.Clear();
            await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
            try
            {
                var result = await work(ct);
                await db.SaveChangesAsync(ct);
                if (tx != null) await tx.CommitAsync(ct);
                return result;
            }
            catch (Exception ex) when (IsDuplicateKey(ex))
            {
                db.ChangeTracker.Clear();
                return Guid.Empty;
            }
            catch (Exception ex) when (IsLostRace(ex))
            {
                db.ChangeTracker.Clear();
                if (attempt >= 4) throw new CustomerAuthException("busy", "The counter is busy. Please try again in a moment.", 409);
                await Task.Delay(20 * (attempt + 1), ct);
            }
        }
    }

    private static bool IsDuplicateKey(Exception ex) =>
        ex is DbUpdateException { InnerException: PostgresException { SqlState: "23505", ConstraintName: "ux_food_orders_key" or "uq_wallet_transactions_wallet_idempotency" } };

    private static bool IsLostRace(Exception ex) => ex is DbUpdateConcurrencyException
        || ex is DbUpdateException { InnerException: PostgresException { SqlState: "40001" or "40P01" or "23505" } }
        || ex is PostgresException { SqlState: "40001" or "40P01" }
        || ex is InvalidOperationException { InnerException: DbUpdateException { InnerException: PostgresException { SqlState: "40001" or "40P01" } } }
        || ex is InvalidOperationException { InnerException: PostgresException { SqlState: "40001" or "40P01" } };

    public async Task<IReadOnlyList<FoodOrderView>> ListForSessionAsync(Guid deviceId, Guid customerId, CancellationToken ct = default)
    {
        var session = await ActiveSessionAsync(deviceId, customerId, ct);
        if (session is null) return [];
        var ids = await db.FoodOrders.AsNoTracking().Where(o => o.SessionId == session.Id && o.CustomerId == customerId)
            .OrderByDescending(o => o.CreatedAtUtc).Select(o => o.Id).Take(20).ToListAsync(ct);
        var views = new List<FoodOrderView>();
        foreach (var id in ids) views.Add((await ViewAsync(id, ct)) with { CustomerName = null, StationName = null });
        return views;
    }

    /// <summary>Kitchen list: open orders oldest first, or the latest closed ones.</summary>
    public async Task<IReadOnlyList<FoodOrderView>> ListAsync(bool open, Guid? branchId, CancellationToken ct = default)
    {
        var query = db.FoodOrders.AsNoTracking().Where(o => branchId == null || o.PosOrder!.BranchId == branchId);
        query = open
            ? query.Where(o => o.Status == FoodOrderStatuses.New || o.Status == FoodOrderStatuses.Preparing || o.Status == FoodOrderStatuses.Ready).OrderBy(o => o.CreatedAtUtc)
            : query.Where(o => o.Status == FoodOrderStatuses.Delivered || o.Status == FoodOrderStatuses.Cancelled).OrderByDescending(o => o.UpdatedAtUtc);
        var ids = await query.Select(o => o.Id).Take(100).ToListAsync(ct);
        var views = new List<FoodOrderView>();
        foreach (var id in ids) views.Add(await ViewAsync(id, ct));
        return views;
    }

    public async Task<FoodOrderView> ViewAsync(Guid id, CancellationToken ct = default)
    {
        var o = await db.FoodOrders.AsNoTracking().Where(f => f.Id == id).Select(f => new
        {
            f.Id, f.Status, f.Note, f.CreatedAtUtc, f.PosOrderId, f.PosOrder!.OrderNumber, f.PosOrder.TotalAmount, f.PosOrder.CancellationReason,
            Station = f.Device!.DisplayName, Customer = f.Customer!.Name,
        }).FirstOrDefaultAsync(ct) ?? throw new KeyNotFoundException("Food order not found.");
        var lines = await db.PosOrderItems.AsNoTracking().Where(i => i.OrderId == o.PosOrderId).OrderBy(i => i.ProductNameSnapshot)
            .Select(i => new FoodOrderLine(i.ProductNameSnapshot, i.Quantity, i.LineTotal)).ToListAsync(ct);
        return new FoodOrderView(o.Id, o.OrderNumber, o.Status, o.TotalAmount, o.CreatedAtUtc, lines, o.Note, o.Station, o.Customer, o.CancellationReason);
    }

    /// <summary>The kitchen moves an order forward (preparing, ready, delivered).</summary>
    public async Task<FoodOrderView> SetStatusAsync(Guid id, string status, Guid staffUserId, CancellationToken ct = default)
    {
        db.ChangeTracker.Clear();
        var order = await db.FoodOrders.FirstOrDefaultAsync(o => o.Id == id, ct) ?? throw new KeyNotFoundException("Food order not found.");
        var next = (status ?? string.Empty).Trim().ToUpperInvariant();
        if (order.Status == next) return await ViewAsync(id, ct);
        if (!FoodOrderStatuses.CanMove(order.Status, next))
            throw new InvalidOperationException($"An order that is {order.Status.ToLowerInvariant()} cannot become {next.ToLowerInvariant()}.");
        var previous = order.Status;
        order.Status = next;
        order.UpdatedAtUtc = DateTime.UtcNow;
        order.UpdatedByUserId = staffUserId;
        db.AuditLogs.Add(new AuditLog
        {
            UserId = staffUserId, Action = "FOOD_ORDER_STATUS", TargetType = "PosOrder", TargetId = order.PosOrderId,
            Details = JsonSerializer.Serialize(new { from = previous, to = next }), OccurredAt = order.UpdatedAtUtc,
        });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new InvalidOperationException("Someone else just updated this order. Refresh and try again."); }
        await NotifyStaffAsync(ct);
        return await ViewAsync(id, ct);
    }

    /// <summary>Cancels an undelivered order: stock returns, the wallet is refunded and the POS order is cancelled, once.</summary>
    public async Task<FoodOrderView> CancelAsync(Guid id, string reason, Guid staffUserId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("A cancellation reason is required.");
        var cleanReason = reason.Trim()[..Math.Min(reason.Trim().Length, 250)];
        try
        {
            await InTransactionAsync(async token =>
            {
                var food = await db.FoodOrders.FirstOrDefaultAsync(o => o.Id == id, token) ?? throw new KeyNotFoundException("Food order not found.");
                if (food.Status == FoodOrderStatuses.Cancelled) return food.Id;
                if (food.Status == FoodOrderStatuses.Delivered) throw new InvalidOperationException("A delivered order cannot be cancelled.");
                var order = await db.PosOrders.Include(o => o.Items).FirstAsync(o => o.Id == food.PosOrderId, token);
                var now = DateTime.UtcNow;
                foreach (var item in order.Items)
                {
                    var product = await db.PosProducts.FirstOrDefaultAsync(p => p.Id == item.ProductId, token);
                    if (product != null) { product.StockQuantity += item.Quantity; product.UpdatedAtUtc = now; }
                    db.PosStockMovements.Add(new PosStockMovement
                    {
                        Id = Guid.NewGuid(), ProductId = item.ProductId, MovementType = "REVERSAL", QuantityDelta = item.Quantity, ReferenceId = order.Id,
                        Reason = $"Cancelled {order.OrderNumber}: {cleanReason}", RecordedByUserId = staffUserId, OccurredAtUtc = now,
                    });
                }
                var refund = await wallets.StagePurchaseRefundAsync(food.WalletTransactionId, $"food-refund:{food.Id:N}", staffUserId,
                    $"Food order {order.OrderNumber} cancelled: {cleanReason}", token);
                order.PaymentStatus = "CANCELLED";
                order.CancelledByUserId = staffUserId;
                order.CancellationReason = cleanReason;
                order.CancelledAtUtc = now;
                food.Status = FoodOrderStatuses.Cancelled;
                food.RefundWalletTransactionId = refund.Id;
                food.UpdatedAtUtc = now;
                food.UpdatedByUserId = staffUserId;
                db.AuditLogs.Add(new AuditLog
                {
                    UserId = staffUserId, Action = "FOOD_ORDER_CANCELLED", TargetType = "PosOrder", TargetId = order.Id,
                    Details = JsonSerializer.Serialize(new { order.OrderNumber, order.TotalAmount, reason = cleanReason }), OccurredAt = now,
                });
                return food.Id;
            }, ct);
        }
        catch (CustomerAuthException ex) { throw new InvalidOperationException(ex.Message); }
        await NotifyStaffAsync(ct);
        return await ViewAsync(id, ct);
    }

    private async Task NotifyStaffAsync(CancellationToken ct)
    {
        try { if (hub != null) await hub.Clients.Group(AdminRealtime.GlobalGroup).SendAsync("FoodOrderChanged", new { at = DateTime.UtcNow }, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger?.LogWarning(ex, "Kitchen screens were not notified; they refresh on their own."); }
    }
}
