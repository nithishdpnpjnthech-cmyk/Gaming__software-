using GamingCafe.Api.Data;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

public sealed record CustomerPackageOffer(Guid PackageId, string Name, string? Description, int DurationMinutes, decimal Price, string Currency,
    bool Available, string? UnavailableReason);
public sealed record CustomerOffers(decimal WalletBalance, bool WalletProvisioned, string Currency, int? MaxMinutesBeforeReservation,
    string? Restriction, IReadOnlyList<CustomerPackageOffer> Packages);
public sealed record CustomerSessionStarted(Guid SessionId, string PackageName, int DurationMinutes, DateTime EndsAtUtc, decimal Charged, decimal WalletBalance, bool AlreadyStarted,
    string ActivationStatus = "ACTIVATING");
public sealed record CustomerActivationStatus(Guid SessionId, string Status, string Message, decimal RefundedAmount);
public sealed record CustomerExtensionOption(int Minutes, decimal Price, bool Available, string? UnavailableReason, bool IsLongestPossible);
/// <summary>
/// What the customer may add to the running session. LatestEndUtc / MaxAdditionalMinutes are set when a reservation follows
/// (already including the preparation buffer); AlternativeStations lists free stations by name only (no customer data).
/// </summary>
public sealed record CustomerExtensionOptions(Guid SessionId, DateTime CurrentEndUtc, DateTime? LatestEndUtc, int? MaxAdditionalMinutes,
    int PreparationBufferMinutes, string? Restriction, decimal WalletBalance, string Currency, IReadOnlyList<CustomerExtensionOption> Options,
    IReadOnlyList<string> AlternativeStations);
public sealed record CustomerBillLine(string Kind, string Description, decimal Amount, string Status, DateTime AtUtc);
/// <summary>The running session's bill as the customer sees it on the gaming PC (gaming time and extra time; food is added with orders).</summary>
public sealed record CustomerBill(Guid SessionId, string PackageName, string SessionStatus, DateTime? StartedAtUtc, DateTime? EndsAtUtc,
    IReadOnlyList<CustomerBillLine> Lines, decimal Total, decimal Paid, decimal Due, decimal WalletBalance, string Currency);
public sealed record CustomerExtensionResult(Guid SessionId, int AddedMinutes, DateTime NewEndUtc, decimal Charged, decimal WalletBalance, bool AlreadyApplied);

/// <summary>
/// A signed-in customer starts a paid gaming session on their own station, paid from the prepaid wallet. Reuses the
/// existing pricing (packages), session start (reservation protection, quotes, invoice, unlock command) and wallet ledger
/// (serializable, idempotent invoice debit). If the wallet debit fails the new session is cancelled at once, so nobody is
/// charged for access they did not get and nobody gets access they did not pay for. Actions are attributed to the
/// disabled "customer-self-service" user (it can never sign in), so audit rows and command foreign keys stay valid.
/// </summary>
public sealed class CustomerSessionService(GamingCafeDbContext db, IGamingSessionService sessions, IPricingEngine pricing, CustomerWalletService wallets,
    ILogger<CustomerSessionService>? logger = null, GamingCafe.Api.Hubs.DeviceConnectionTracker? connections = null)
{
    /// <summary>How long the Agent has to confirm the unlock before the payment is refunded and the session cancelled.</summary>
    public static readonly TimeSpan ActivationDeadline = TimeSpan.FromSeconds(90);
    public static readonly Guid SelfServiceActorId = Guid.Parse("5e1f5e00-0000-4000-8000-000000000001");
    public const string SelfServiceUsername = "customer-self-service";
    /// <summary>Activation detail of a session cancelled because its wallet payment never happened.</summary>
    public const string NeverPaidDetail = "The payment did not complete; the session was cancelled. Nothing was charged.";
    /// <summary>Audit action: extra time was given but could not be charged; staff collect it, and it is not retried.</summary>
    public const string UnpaidExtensionAction = "SELF_SERVICE_EXTENSION_UNPAID";

    public async Task<CustomerOffers> GetOffersAsync(Guid deviceId, Guid customerId, CancellationToken ct = default)
    {
        var wallet = await wallets.GetWalletStatusAsync(customerId, ct);
        var now = DateTime.UtcNow;
        var max = await StationOccupancyGuard.GetMaxNewSessionMinutesAsync(db, deviceId, customerId, now, ct);
        var busy = await db.GamingSessions.AnyAsync(s => s.DeviceId == deviceId &&
            (s.SessionStatus == SessionStatuses.Active || s.SessionStatus == SessionStatuses.Paused), ct);
        var device = await db.Devices.AsNoTracking().FirstAsync(d => d.Id == deviceId, ct);
        var packages = await db.SessionPackages.AsNoTracking().Where(p => p.IsActive && p.BranchId == device.BranchId)
            .OrderBy(p => p.SortOrder).ThenBy(p => p.DurationMinutes).ToListAsync(ct);
        var offers = new List<CustomerPackageOffer>();
        foreach (var p in packages)
        {
            // Price from the same pricing engine as the counter (tax rules included); a package it cannot price is not offered.
            decimal price;
            try { price = (await pricing.CalculateSessionPriceAsync("PACKAGE", p.DurationMinutes, p.Id, 0, now, ct)).TotalAmount; }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or PricingConfigurationException) { continue; }
            string? reason = busy ? "A session is already running on this station."
                : max is int m && p.DurationMinutes > m ? (m == 0 ? "This station is reserved right now." : $"This station is reserved soon: up to {m} minutes are available.")
                : !wallet.Provisioned || wallet.Balance < price ? "Your wallet balance is too low. Recharge at the counter."
                : null;
            offers.Add(new CustomerPackageOffer(p.Id, p.Name, p.Description, p.DurationMinutes, price, wallet.Currency, reason is null, reason));
        }
        string? restriction = max is int limit ? (limit == 0 ? "This station is reserved right now; please ask staff for another station." : $"This station is reserved soon; sessions up to {limit} minutes are available.") : null;
        return new CustomerOffers(wallet.Balance, wallet.Provisioned, wallet.Currency, max, restriction, offers);
    }

    public async Task<CustomerSessionStarted> StartAsync(Guid deviceId, Guid customerId, Guid packageId, string idempotencyKey, CancellationToken ct = default)
    {
        var key = (idempotencyKey ?? string.Empty).Trim();
        if (key.Length is < 8 or > 64) throw new CustomerAuthException("invalid_request", "A request key is required.", 400);
        var paymentKey = $"cust-start:{customerId:N}:{key}";

        // Same request again (double click, network retry): return the session it already started and paid.
        var replay = await db.SessionPayments.AsNoTracking().Where(p => p.IdempotencyKey == paymentKey)
            .Join(db.GamingSessions.AsNoTracking(), p => p.SessionId, s => s.Id, (p, s) => new { p.Amount, Session = s }).FirstOrDefaultAsync(ct);
        if (replay != null)
        {
            var balanceNow = (await wallets.GetWalletStatusAsync(customerId, ct)).Balance;
            var activation = await db.SessionActivations.AsNoTracking().Where(a => a.SessionId == replay.Session.Id).Select(a => a.Status).FirstOrDefaultAsync(ct);
            return new CustomerSessionStarted(replay.Session.Id, replay.Session.PackageNameSnapshot ?? "Package", replay.Session.AllocatedDurationMinutes,
                replay.Session.EndTimeUtc ?? DateTime.UtcNow, replay.Amount, balanceNow, AlreadyStarted: true, activation switch { null => "ACTIVE", "PENDING_UNLOCK" => "ACTIVATING", _ => activation });
        }

        // Charge only a PC whose Agent is connected right now: an offline PC could not be unlocked.
        if (connections != null && connections.CountForDevice(deviceId) == 0)
            throw new CustomerAuthException("station_offline", "This PC is not connected to the server right now, so a session cannot be started. Please ask at the counter.", 409);

        var offers = await GetOffersAsync(deviceId, customerId, ct);
        var offer = offers.Packages.FirstOrDefault(p => p.PackageId == packageId)
            ?? throw new CustomerAuthException("package_unavailable", "This package is not available on this station.", 404);
        if (!offer.Available) throw new CustomerAuthException("package_unavailable", offer.UnavailableReason ?? "This package is not available.", 409);

        await EnsureSelfServiceActorAsync(ct);
        var customer = await db.Customers.AsNoTracking().FirstAsync(c => c.Id == customerId, ct);

        // From here on the sale is being written. The customer's PC giving up on the request (timeout, lost network) must not
        // stop it between "session running" and "paid", so the request's cancellation token is no longer used.
        var sale = CancellationToken.None;
        GamingSessionDto session;
        try
        {
            session = await sessions.StartSessionAsync(new StartSessionRequestDto
            {
                DeviceId = deviceId, CustomerId = customerId, CustomerName = customer.Name, CustomerPhone = customer.Phone,
                PricingType = "PACKAGE", PackageId = packageId, DurationMinutes = offer.DurationMinutes, PaymentMethod = "WALLET",
                Notes = "Started by the customer on the gaming PC (prepaid wallet).",
            }, SelfServiceActorId, sale);
        }
        catch (SessionConflictException ex) { throw new CustomerAuthException("station_unavailable", ex.Message, 409); }
        catch (PricingConfigurationException) { throw new CustomerAuthException("pricing_unavailable", "Prices are not configured yet. Please ask at the counter.", 503); }
        catch (InvalidOperationException ex) { throw new CustomerAuthException("station_unavailable", ex.Message, 409); }

        var invoice = await db.SessionInvoices.AsNoTracking().Where(i => i.SessionId == session.Id).OrderBy(i => i.CreatedAtUtc).FirstAsync(sale);
        // The recovery record is written BEFORE any money moves: whatever happens next (including this server stopping), the
        // reconciler finds it and either confirms the unlock, refunds the payment, or cancels a session that was never paid.
        var startedAt = DateTime.UtcNow;
        var activationId = Guid.NewGuid();
        db.SessionActivations.Add(new SessionActivation
        {
            Id = activationId, SessionId = session.Id, CustomerId = customerId, DeviceId = deviceId, InvoiceId = invoice.Id, Amount = invoice.TotalAmount,
            Status = "PENDING_UNLOCK", CreatedAtUtc = startedAt, DeadlineUtc = startedAt + ActivationDeadline,
        });
        await db.SaveChangesAsync(sale);
        try
        {
            await wallets.DebitForInvoiceAsync(invoice.Id, invoice.TotalAmount, paymentKey, SelfServiceActorId,
                reference: $"Self-service start {session.Id.ToString()[..8].ToUpperInvariant()}", ct: sale);
        }
        catch (Exception ex)
        {
            db.ChangeTracker.Clear();
            // A commit whose acknowledgement was lost still charged the customer: ask the ledger, not the exception.
            if (!await db.SessionPayments.AsNoTracking().AnyAsync(p => p.IdempotencyKey == paymentKey && p.PaymentStatus == "PAID", sale))
            {
                logger?.LogWarning("Wallet settlement failed for self-service session {SessionId}; cancelling it: {Reason}", session.Id, ex.Message);
                await sessions.CancelSessionAsync(session.Id, SelfServiceActorId, "WALLET_PAYMENT_FAILED", sale);
                await db.SessionActivations.Where(a => a.Id == activationId && a.Status == "PENDING_UNLOCK")
                    .ExecuteUpdateAsync(u => u.SetProperty(a => a.Status, "SUPERSEDED").SetProperty(a => a.Detail, NeverPaidDetail)
                        .SetProperty(a => a.ResolvedAtUtc, DateTime.UtcNow), sale);
                throw new CustomerAuthException("payment_failed", "The wallet payment did not go through, so the session was not started. Nothing was charged.", 402);
            }
        }
        // Paid: now the PC must prove it unlocked (SessionActivationReconciler), or the payment is refunded and the session cancelled.
        var balance = (await wallets.GetWalletStatusAsync(customerId, sale)).Balance;
        return new CustomerSessionStarted(session.Id, offer.Name, offer.DurationMinutes, session.EndTimeUtc ?? DateTime.UtcNow.AddMinutes(offer.DurationMinutes),
            invoice.TotalAmount, balance, AlreadyStarted: false);
    }

    /// <summary>Current bill of the customer's running (or paused) session on this station.</summary>
    public async Task<CustomerBill> GetBillAsync(Guid deviceId, Guid customerId, CancellationToken ct = default)
    {
        var session = await db.GamingSessions.AsNoTracking()
            .Where(s => s.DeviceId == deviceId && s.CustomerId == customerId &&
                        (s.SessionStatus == SessionStatuses.Active || s.SessionStatus == SessionStatuses.Paused))
            .OrderByDescending(s => s.StartTimeUtc).FirstOrDefaultAsync(ct)
            ?? throw new CustomerAuthException("no_active_session", "You have no running session on this PC.", 409);
        var invoices = await db.SessionInvoices.AsNoTracking().Where(i => i.SessionId == session.Id && i.InvoiceStatus != "CANCELLED")
            .OrderBy(i => i.CreatedAtUtc).ToListAsync(ct);
        var extensions = await db.SessionExtensionRequests.AsNoTracking()
            .Where(r => r.SessionId == session.Id && r.RequestStatus == ExtensionRequestStatuses.Approved && r.ReviewedAt != null)
            .Select(r => new { r.ReviewedAt, r.RequestedDurationMinutes }).ToListAsync(ct);
        var lines = new List<CustomerBillLine>();
        for (var index = 0; index < invoices.Count; index++)
        {
            var invoice = invoices[index];
            var extension = extensions.FirstOrDefault(e => e.ReviewedAt == invoice.CreatedAtUtc);
            var (kind, description) = index == 0 && extension is null
                ? ("GAMING", $"{session.PackageNameSnapshot ?? "Gaming time"} ({session.AllocatedDurationMinutes - extensions.Sum(e => e.RequestedDurationMinutes)} min)")
                : ("EXTENSION", extension is null ? "Extra time" : $"Extra time ({extension.RequestedDurationMinutes} min)");
            var status = invoice.InvoiceStatus switch { "PAID" => "PAID", "REFUNDED" => "REFUNDED", "PARTIALLY_PAID" => "PART PAID", _ => "DUE" };
            lines.Add(new CustomerBillLine(kind, description, invoice.TotalAmount, status, invoice.CreatedAtUtc));
        }
        var paid = await db.SessionPayments.AsNoTracking()
            .Where(p => p.SessionId == session.Id && (p.PaymentStatus == "PAID" || p.PaymentStatus == "REFUNDED")).SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
        var total = invoices.Where(i => i.InvoiceStatus != "REFUNDED").Sum(i => i.TotalAmount);
        // Food ordered to the seat (paid from the wallet; a cancelled order was refunded and is not listed).
        var food = await db.FoodOrders.AsNoTracking().Where(f => f.SessionId == session.Id && f.Status != FoodOrderStatuses.Cancelled)
            .OrderBy(f => f.CreatedAtUtc).Select(f => new { f.PosOrder!.OrderNumber, f.PosOrder.TotalAmount, f.CreatedAtUtc }).ToListAsync(ct);
        foreach (var order in food)
            lines.Add(new CustomerBillLine("FOOD", $"Food order {order.OrderNumber[^6..]}", order.TotalAmount, "PAID", order.CreatedAtUtc));
        total += food.Sum(f => f.TotalAmount);
        paid += food.Sum(f => f.TotalAmount);
        var wallet = await wallets.GetWalletStatusAsync(customerId, ct);
        return new CustomerBill(session.Id, session.PackageNameSnapshot ?? "Gaming session", session.SessionStatus, session.StartTimeUtc, session.EndTimeUtc,
            lines, total, paid, Math.Max(0, total - paid), wallet.Balance, wallet.Currency);
    }

    /// <summary>Extension lengths offered to customers (the longest still possible before a reservation is added when it differs).</summary>
    public static readonly IReadOnlyList<int> ExtensionMinutes = [15, 30, 60, 120];

    private Task<GamingSession?> ActiveCustomerSessionAsync(Guid deviceId, Guid customerId, CancellationToken ct) =>
        db.GamingSessions.AsNoTracking().Where(s => s.DeviceId == deviceId && s.CustomerId == customerId && s.SessionStatus == SessionStatuses.Active)
            .OrderByDescending(s => s.StartTimeUtc).FirstOrDefaultAsync(ct);

    /// <summary>Extension choices for the customer's running session on this station, limited by any following reservation.</summary>
    public async Task<CustomerExtensionOptions> GetExtensionOptionsAsync(Guid deviceId, Guid customerId, CancellationToken ct = default)
    {
        var session = await ActiveCustomerSessionAsync(deviceId, customerId, ct)
            ?? throw new CustomerAuthException("no_active_session", "You have no running session on this PC.", 409);
        var now = DateTime.UtcNow;
        var limit = await StationOccupancyGuard.GetExtensionLimitAsync(db, session, now, ct);
        int? max = limit.LatestPermittedEndUtc is null ? null : limit.MaxAdditionalMinutes;
        var wallet = await wallets.GetWalletStatusAsync(customerId, ct);
        var lengths = ExtensionMinutes.ToList();
        if (max is int m && m >= 5 && m < lengths[^1] && !lengths.Contains(m)) lengths.Add(m);
        lengths.Sort();
        var options = new List<CustomerExtensionOption>();
        foreach (var minutes in lengths)
        {
            decimal price;
            try { price = (await pricing.CalculateExtensionPriceAsync(session, minutes, now, ct)).TotalAmount; }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or PricingConfigurationException) { continue; }
            string? reason = max is int limitMinutes && minutes > limitMinutes
                ? (limitMinutes == 0 ? "This station is reserved right after your session." : $"A reservation follows: at most {limitMinutes} minutes can be added.")
                : !wallet.Provisioned || wallet.Status != "ACTIVE" || wallet.Balance < price ? "Your wallet balance is too low. Recharge at the counter."
                : null;
            options.Add(new CustomerExtensionOption(minutes, price, reason is null, reason, max == minutes));
        }
        var alternatives = max is null || options.Any(o => o.Available && o.Minutes >= 60) ? [] : await FreeStationNamesAsync(deviceId, now, ct);
        return new CustomerExtensionOptions(session.Id, limit.CurrentEndUtc, limit.LatestPermittedEndUtc, max, limit.PreparationBufferMinutes,
            limit.Restriction, wallet.Balance, wallet.Currency, options, alternatives);
    }

    /// <summary>Other stations of the same branch that are free now for at least an hour (names only), as a suggestion.</summary>
    private async Task<IReadOnlyList<string>> FreeStationNamesAsync(Guid deviceId, DateTime now, CancellationToken ct)
    {
        var branch = await db.Devices.AsNoTracking().Where(d => d.Id == deviceId).Select(d => d.BranchId).FirstAsync(ct);
        var candidates = await db.Devices.AsNoTracking()
            .Where(d => d.Id != deviceId && d.BranchId == branch && d.RegistrationStatus == "APPROVED" &&
                        !db.GamingSessions.Any(s => s.DeviceId == d.Id && (s.SessionStatus == SessionStatuses.Active || s.SessionStatus == SessionStatuses.Paused)))
            .OrderBy(d => d.DisplayName).Select(d => new { d.Id, d.DisplayName }).Take(20).ToListAsync(ct);
        var names = new List<string>();
        foreach (var d in candidates)
        {
            if (connections != null && connections.CountForDevice(d.Id) == 0) continue;
            var free = await StationOccupancyGuard.GetMaxNewSessionMinutesAsync(db, d.Id, null, now, ct);
            if (free is null or >= 60) names.Add(d.DisplayName);
            if (names.Count == 5) break;
        }
        return names;
    }

    /// <summary>
    /// Adds time to the customer's running session, paid from the wallet. The request is recorded first (unique key), then
    /// approved through the normal extension path (reservation re-checked under the station lock, invoice, timer update) by the
    /// self-service actor, then the invoice is debited. A retry with the same key never extends again: it only completes the
    /// payment if that is what was missing. Requests of one customer are serialized.
    /// </summary>
    public async Task<CustomerExtensionResult> ExtendAsync(Guid deviceId, Guid customerId, int minutes, string idempotencyKey, CancellationToken ct = default)
    {
        var key = (idempotencyKey ?? string.Empty).Trim();
        if (key.Length is < 8 or > 64) throw new CustomerAuthException("invalid_request", "A request key is required.", 400);
        var marker = $"cust-extend:{customerId:N}:{key}";
        return await WithCustomerLockAsync(customerId, async () =>
        {
            var request = await db.CustomerExtensionOrders.AsNoTracking().Where(o => o.IdempotencyKey == marker)
                .Join(db.SessionExtensionRequests.AsNoTracking(), o => o.ExtensionRequestId, r => r.Id, (o, r) => r).FirstOrDefaultAsync(ct);
            if (request is null)
            {
                var options = await GetExtensionOptionsAsync(deviceId, customerId, ct);
                var option = options.Options.FirstOrDefault(o => o.Minutes == minutes)
                    ?? throw new CustomerAuthException("extension_unavailable", "That extension is not offered.", 400);
                if (!option.Available) throw new CustomerAuthException("extension_unavailable", option.UnavailableReason ?? "That extension is not available.", 409);
                request = new SessionExtensionRequest
                {
                    Id = Guid.NewGuid(), SessionId = options.SessionId, DeviceId = deviceId, RequestedDurationMinutes = minutes, CalculatedAmount = option.Price,
                    RequestStatus = ExtensionRequestStatuses.Pending, RequestedAt = DateTime.UtcNow,
                    AdminNotes = "Customer self-service extension (prepaid wallet).",
                };
                db.SessionExtensionRequests.Add(request);
                db.CustomerExtensionOrders.Add(new CustomerExtensionOrder
                {
                    IdempotencyKey = marker, CustomerId = customerId, SessionId = options.SessionId, ExtensionRequestId = request.Id, CreatedAtUtc = DateTime.UtcNow,
                });
                await db.SaveChangesAsync(ct); // request and its key commit together
                db.ChangeTracker.Clear();
            }
            else if (request.RequestStatus is ExtensionRequestStatuses.Rejected or ExtensionRequestStatuses.Cancelled or ExtensionRequestStatuses.Expired)
                throw new CustomerAuthException("extension_unavailable", "This extension was not applied. Please choose again.", 409);

            // As for a new session: once time may be added, the request going away must not stop the payment.
            var sale = CancellationToken.None;
            if (request.RequestStatus == ExtensionRequestStatuses.Pending)
            {
                await EnsureSelfServiceActorAsync(sale);
                try
                {
                    await sessions.ReviewExtensionRequestAsync(request.Id, new ReviewExtensionRequestDto
                    {
                        Approved = true, PaymentMethod = "WALLET", AdminNotes = "Customer self-service extension (prepaid wallet).",
                    }, SelfServiceActorId, sale);
                }
                catch (Exception ex) when (ex is SessionConflictException or InvalidOperationException or ArgumentException or PricingConfigurationException)
                {
                    // Not applied (a reservation came in, the session ended, the price changed): close the request, charge nothing.
                    db.ChangeTracker.Clear();
                    await db.SessionExtensionRequests.Where(r => r.Id == request.Id && r.RequestStatus == ExtensionRequestStatuses.Pending)
                        .ExecuteUpdateAsync(u => u.SetProperty(r => r.RequestStatus, ExtensionRequestStatuses.Cancelled).SetProperty(r => r.ReviewedAt, DateTime.UtcNow), sale);
                    throw new CustomerAuthException("extension_unavailable", ex is PricingConfigurationException
                        ? "Prices are not configured yet. Please ask at the counter." : $"{ex.Message.Replace(" Nothing was charged.", string.Empty)} Nothing was charged.", 409);
                }
                db.ChangeTracker.Clear();
                request = await db.SessionExtensionRequests.AsNoTracking().FirstAsync(r => r.Id == request.Id, sale);
            }

            // ExtendSessionCoreAsync stamps the extension invoice and the approval with the same instant.
            var invoice = await db.SessionInvoices.AsNoTracking()
                .FirstAsync(i => i.SessionId == request.SessionId && i.CreatedAtUtc == request.ReviewedAt, sale);
            var paid = await db.SessionPayments.AsNoTracking().AnyAsync(p => p.IdempotencyKey == marker && p.PaymentStatus == "PAID", sale);
            // Paid at the counter in the meantime: there is nothing left to take from the wallet.
            var alreadyApplied = paid || invoice.InvoiceStatus == "PAID";
            if (!alreadyApplied && invoice.TotalAmount > 0)
            {
                try
                {
                    await wallets.DebitForInvoiceAsync(invoice.Id, invoice.TotalAmount, marker, SelfServiceActorId,
                        reference: $"Self-service extension {request.SessionId.ToString()[..8].ToUpperInvariant()}", ct: sale);
                }
                catch (Exception ex)
                {
                    db.ChangeTracker.Clear();
                    if (!await db.SessionPayments.AsNoTracking().AnyAsync(p => p.IdempotencyKey == marker && p.PaymentStatus == "PAID", sale))
                    {
                        logger?.LogWarning("Wallet payment for self-service extension {RequestId} failed: {Reason}", request.Id, ex.Message);
                        await ReportUnpaidExtensionAsync(db, request.Id, request.SessionId, invoice.Id, invoice.TotalAmount, ex.Message, sale);
                        throw new CustomerAuthException("payment_failed",
                            "The extra time was added, but the wallet payment did not go through. Please pay at the counter.", 402);
                    }
                }
            }
            var session = await db.GamingSessions.AsNoTracking().FirstAsync(s => s.Id == request.SessionId, sale);
            var balance = (await wallets.GetWalletStatusAsync(customerId, sale)).Balance;
            return new CustomerExtensionResult(session.Id, request.RequestedDurationMinutes, session.EndTimeUtc ?? DateTime.UtcNow, invoice.TotalAmount, balance, alreadyApplied);
        }, ct);
    }

    /// <summary>Tells staff (once per request) that extra time was given without being paid.</summary>
    internal static async Task ReportUnpaidExtensionAsync(GamingCafeDbContext db, Guid requestId, Guid sessionId, Guid invoiceId,
        decimal amount, string reason, CancellationToken ct)
    {
        if (await db.AuditLogs.AnyAsync(a => a.TargetId == requestId && a.Action == UnpaidExtensionAction, ct)) return;
        var now = DateTime.UtcNow;
        var payload = System.Text.Json.JsonSerializer.Serialize(new { invoiceId, sessionId, amount, reason, timestamp = now });
        db.AuditLogs.Add(new AuditLog { UserId = SelfServiceActorId, Action = UnpaidExtensionAction, TargetType = "SessionExtensionRequest",
            TargetId = requestId, Details = payload, OccurredAt = now });
        db.NotificationOutbox.Add(new NotificationOutbox
        {
            EventType = UnpaidExtensionAction, TargetGroup = "AdminDashboard", MethodName = "SessionExtension", PayloadJson = payload,
            CreatedAtUtc = now, NextAttemptAtUtc = now,
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Serializes one customer's wallet-paid actions (session-level advisory lock on PostgreSQL).</summary>
    private async Task<T> WithCustomerLockAsync<T>(Guid customerId, Func<Task<T>> action, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return await action();
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_lock(74711, hashtext({customerId.ToString()}))", ct);
            try { return await action(); }
            finally { await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_unlock(74711, hashtext({customerId.ToString()}))", CancellationToken.None); }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    /// <summary>
    /// Activation state of a session started on this station in the last hour, for the "Unlocking your PC..." screen. Needs only
    /// the device: a failed activation cancels the session, which signs the customer out, and they must still learn of the refund.
    /// Returns no personal data.
    /// </summary>
    public async Task<CustomerActivationStatus?> GetActivationAsync(Guid deviceId, Guid sessionId, CancellationToken ct = default)
    {
        var since = DateTime.UtcNow.AddHours(-1);
        var a = await db.SessionActivations.AsNoTracking().FirstOrDefaultAsync(x => x.SessionId == sessionId && x.DeviceId == deviceId && x.CreatedAtUtc >= since, ct);
        if (a is null) return null;
        return a.Status switch
        {
            "ACTIVE" => new(sessionId, "ACTIVE", "Your PC is unlocked. Have a great game!", 0),
            "REFUNDED" => new(sessionId, "REFUNDED", $"Your PC could not be unlocked, so the session was cancelled and {a.Amount:0.00} was refunded to your wallet. Please ask at the counter.", a.Amount),
            "REVIEW" => new(sessionId, "REVIEW", "Your PC could not be unlocked. Staff have been alerted and will sort out your payment.", 0),
            "SUPERSEDED" => new(sessionId, "SUPERSEDED", a.Detail == NeverPaidDetail ? NeverPaidDetail : "This session was handled by staff.", 0),
            _ => new(sessionId, "ACTIVATING", "Unlocking your PC...", 0),
        };
    }

    /// <summary>The disabled actor for customer-initiated actions (inactive: it can never sign in).</summary>
    internal async Task EnsureSelfServiceActorAsync(CancellationToken ct)
    {
        if (await db.Users.AsNoTracking().AnyAsync(u => u.Id == SelfServiceActorId, ct)) return;
        db.Users.Add(new User
        {
            Id = SelfServiceActorId, Username = SelfServiceUsername, IsActive = false,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))),
        });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); /* created concurrently */ }
    }
}
