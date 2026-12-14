using System.Data;
using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GamingCafe.Api.Services;

public sealed record NotificationInboxDto(
    Guid Id,
    Guid RecipientUserId,
    Guid? SourceOutboxId,
    string Title,
    string Message,
    string NotificationType,
    string? EntityType,
    Guid? EntityId,
    string Status,
    bool IsRead,
    DateTime CreatedAtUtc,
    DateTime? ReadAtUtc);

public sealed record NotificationInboxPageDto(
    int UnreadCount,
    int TotalCount,
    int Offset,
    int Limit,
    IReadOnlyList<NotificationInboxDto> Items);

public sealed class NotificationService(GamingCafeDbContext db)
{
    private static readonly HashSet<string> AdminOnlyOutboxEvents = new(StringComparer.OrdinalIgnoreCase)
    {
        "REFUND_CONFIRMED",
        "INVOICE_VOIDED",
        "WALLET_TOP_UP",
        "WALLET_REFUND_CONFIRMED",
        "SESSION_ACTIVATION_REVIEW",
        "TAX_SETTINGS_UPDATED",
        "PRICING_UPDATED",
        "ROLE_CHANGED"
    };

    public async Task<NotificationInboxPageDto> ListMyNotificationsAsync(
        Guid userId,
        int offset = 0,
        int limit = 50,
        string? status = null,
        string? type = null,
        CancellationToken ct = default)
    {
        if (userId == Guid.Empty) throw new ArgumentException("Valid user identity is required.");
        if (offset < 0 || limit < 1 || limit > 100) throw new ArgumentException("Invalid pagination.");

        await SyncPendingOutboxToInboxAsync(ct);

        var normalizedStatus = string.IsNullOrWhiteSpace(status) ? "ALL" : status.Trim().ToUpperInvariant();
        if (normalizedStatus is not ("ALL" or "UNREAD" or "READ"))
            throw new ArgumentException("Status filter must be ALL, UNREAD, or READ.");

        var baseQuery = db.UserNotifications.AsNoTracking()
            .Where(n => n.RecipientUserId == userId);

        var unreadCount = await baseQuery.CountAsync(n => !n.IsRead, ct);

        if (normalizedStatus == "UNREAD")
            baseQuery = baseQuery.Where(n => !n.IsRead);
        else if (normalizedStatus == "READ")
            baseQuery = baseQuery.Where(n => n.IsRead);

        if (!string.IsNullOrWhiteSpace(type))
        {
            var normalizedType = type.Trim().ToUpperInvariant();
            baseQuery = baseQuery.Where(n => n.NotificationType.ToUpper() == normalizedType);
        }

        var totalCount = await baseQuery.CountAsync(ct);
        var items = await baseQuery
            .OrderByDescending(n => n.CreatedAtUtc)
            .ThenByDescending(n => n.Id)
            .Skip(offset)
            .Take(limit)
            .Select(n => ToDto(n))
            .ToListAsync(ct);

        return new NotificationInboxPageDto(unreadCount, totalCount, offset, limit, items);
    }

    public async Task<int> GetUnreadCountAsync(Guid userId, CancellationToken ct = default)
    {
        if (userId == Guid.Empty) throw new ArgumentException("Valid user identity is required.");
        await SyncPendingOutboxToInboxAsync(ct);
        return await db.UserNotifications.AsNoTracking()
            .CountAsync(n => n.RecipientUserId == userId && !n.IsRead, ct);
    }

    public async Task<NotificationInboxDto?> MarkAsReadAsync(Guid userId, Guid notificationId, CancellationToken ct = default)
    {
        if (userId == Guid.Empty) throw new ArgumentException("Valid user identity is required.");
        var item = await db.UserNotifications
            .FirstOrDefaultAsync(n => n.Id == notificationId && n.RecipientUserId == userId, ct);
        if (item == null) return null;

        if (!item.IsRead)
        {
            var now = DateTime.UtcNow;
            item.IsRead = true;
            item.Status = "READ";
            item.ReadAtUtc = now;
            await db.SaveChangesAsync(ct);
        }

        return ToDto(item);
    }

    public async Task<int> MarkAllAsReadAsync(Guid userId, CancellationToken ct = default)
    {
        if (userId == Guid.Empty) throw new ArgumentException("Valid user identity is required.");
        var unread = await db.UserNotifications
            .Where(n => n.RecipientUserId == userId && !n.IsRead)
            .ToListAsync(ct);
        if (unread.Count == 0) return 0;

        var now = DateTime.UtcNow;
        foreach (var item in unread)
        {
            item.IsRead = true;
            item.Status = "READ";
            item.ReadAtUtc = now;
        }
        await db.SaveChangesAsync(ct);
        return unread.Count;
    }

    public async Task<int> FanoutOutboxItemsAsync(IReadOnlyList<NotificationOutbox> items, CancellationToken ct = default)
    {
        if (items.Count == 0) return 0;

        // Alerts are raised for one branch (target "AdminBranch:<id>") yet still need an inbox entry, so they
        // are picked up here as well as the rows that target the whole dashboard.
        var adminItems = items
            .Where(o => string.Equals(o.TargetGroup, "AdminDashboard", StringComparison.OrdinalIgnoreCase) ||
                        OperationalAlertTypes.IsAlert(o.EventType))
            .ToList();
        if (adminItems.Count == 0) return 0;

        var activeRecipients = await db.Users.AsNoTracking()
            .Where(u => u.IsActive)
            .Select(u => new
            {
                u.Id,
                u.BranchId,
                Roles = u.UserRoles.Select(ur => ur.Role!.Code).ToList()
            })
            .Where(u => u.Roles.Any(r => r == "SUPER_ADMIN" || r == "ADMIN" || r == "STAFF"))
            .ToListAsync(ct);

        if (activeRecipients.Count == 0) return 0;

        var outboxIds = adminItems.Select(o => o.Id).ToList();
        var existingPairs = await db.UserNotifications.AsNoTracking()
            .Where(n => n.SourceOutboxId != null && outboxIds.Contains(n.SourceOutboxId.Value))
            .Select(n => new { SourceOutboxId = n.SourceOutboxId!.Value, n.RecipientUserId })
            .ToListAsync(ct);
        var existingSet = existingPairs
            .Select(p => (p.SourceOutboxId, p.RecipientUserId))
            .ToHashSet();

        var created = new List<UserNotification>();
        foreach (var item in adminItems)
        {
            var adminOnly = AdminOnlyOutboxEvents.Contains(item.EventType);
            var isAlert = OperationalAlertTypes.IsAlert(item.EventType);
            var alertBranch = isAlert ? AlertBranchId(item) : Guid.Empty;
            var (title, message, entityType, entityId) = DescribeOutboxEvent(item);
            foreach (var recipient in activeRecipients)
            {
                // An alert goes to the owner and to the managers of the PC's own branch. It never goes to
                // cashiers (who cannot act on it) or to managers of another branch; an alert without a
                // branch reaches nobody but the owner.
                var eligible = isAlert
                    ? recipient.Roles.Contains("SUPER_ADMIN") ||
                      (alertBranch != Guid.Empty && recipient.BranchId == alertBranch && recipient.Roles.Contains("ADMIN"))
                    : adminOnly
                        ? recipient.Roles.Any(r => r == "SUPER_ADMIN" || r == "ADMIN")
                        : recipient.Roles.Any(r => r == "SUPER_ADMIN" || r == "ADMIN" || r == "STAFF");
                if (!eligible) continue;
                if (existingSet.Contains((item.Id, recipient.Id))) continue;

                existingSet.Add((item.Id, recipient.Id));
                created.Add(new UserNotification
                {
                    Id = Guid.NewGuid(),
                    RecipientUserId = recipient.Id,
                    SourceOutboxId = item.Id,
                    Title = title,
                    Message = message,
                    NotificationType = item.EventType,
                    EntityType = entityType,
                    EntityId = entityId,
                    MetadataJson = item.PayloadJson,
                    Status = "UNREAD",
                    IsRead = false,
                    CreatedAtUtc = item.CreatedAtUtc
                });
            }
        }

        if (created.Count == 0) return 0;
        db.UserNotifications.AddRange(created);
        return created.Count;
    }

    // Every inbox request runs this sync, so two of them (or two admins refreshing at once) can fan out the same
    // outbox rows at the same moment. uq_user_notifications_outbox_recipient lets exactly one writer win, and the
    // loser's whole SaveChanges is rejected: including rows the winner never saw because it read the outbox earlier.
    // Dropping that batch left the loser's own request without notifications it had just seen in the outbox, so
    // after a rejection the sync reads again and fans out only what is still missing.
    private const int MaxSyncAttempts = 5;

    public async Task SyncPendingOutboxToInboxAsync(CancellationToken ct = default)
    {
        for (var attempt = 1; attempt <= MaxSyncAttempts; attempt++)
        {
            var alertTypes = OperationalAlertTypes.All;
            var unlinkedOutbox = await db.NotificationOutbox.AsNoTracking()
                .Where(o => (o.TargetGroup == "AdminDashboard" || alertTypes.Contains(o.EventType)) &&
                            !db.UserNotifications.Any(un => un.SourceOutboxId == o.Id))
                .OrderByDescending(o => o.CreatedAtUtc)
                .Take(50)
                .ToListAsync(ct);

            if (unlinkedOutbox.Count == 0) return;

            var added = await FanoutOutboxItemsAsync(unlinkedOutbox, ct);
            if (added == 0) return;

            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
            {
                foreach (var entry in db.ChangeTracker.Entries<UserNotification>().Where(e => e.State == EntityState.Added).ToList())
                    entry.State = EntityState.Detached;
                // Another writer linked some of these rows first. Loop: the next read sees what it wrote.
            }
        }
        // Still contending after several reads: the next inbox request syncs again, nothing is lost.
    }

    private static Guid AlertBranchId(NotificationOutbox item)
    {
        try
        {
            using var doc = JsonDocument.Parse(item.PayloadJson);
            return doc.RootElement.TryGetProperty("branchId", out var value) && value.ValueKind == JsonValueKind.String &&
                   Guid.TryParse(value.GetString(), out var id) ? id : Guid.Empty;
        }
        catch (JsonException)
        {
            return Guid.Empty;
        }
    }

    private static (string Title, string Message, string? EntityType, Guid? EntityId) DescribeOutboxEvent(NotificationOutbox item)
    {
        Guid? entityId = null;
        string? entityType = null;
        decimal? amount = null;
        string? customerName = null;
        string? reason = null;

        try
        {
            using var doc = JsonDocument.Parse(item.PayloadJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("invoiceId", out var invEl) && invEl.ValueKind == JsonValueKind.String && Guid.TryParse(invEl.GetString(), out var invId))
            {
                entityId = invId;
                entityType = "SessionInvoice";
            }
            else if (root.TryGetProperty("walletId", out var walEl) && walEl.ValueKind == JsonValueKind.String && Guid.TryParse(walEl.GetString(), out var walId))
            {
                entityId = walId;
                entityType = "CustomerWallet";
            }
            else if (root.TryGetProperty("sessionId", out var sesEl) && sesEl.ValueKind == JsonValueKind.String && Guid.TryParse(sesEl.GetString(), out var sesId))
            {
                entityId = sesId;
                entityType = "GamingSession";
            }
            else if (root.TryGetProperty("deviceId", out var devEl) && devEl.ValueKind == JsonValueKind.String && Guid.TryParse(devEl.GetString(), out var devId))
            {
                entityId = devId;
                entityType = "Device";
            }

            if (root.TryGetProperty("amount", out var amtEl) && amtEl.TryGetDecimal(out var dec))
                amount = dec;
            if (root.TryGetProperty("customerName", out var custEl) && custEl.ValueKind == JsonValueKind.String)
                customerName = custEl.GetString();
            if (root.TryGetProperty("reason", out var reasonEl) && reasonEl.ValueKind == JsonValueKind.String)
                reason = reasonEl.GetString();

            // Operational alerts carry their own wording, written for the person who has to act on them.
            if (OperationalAlertTypes.IsAlert(item.EventType) &&
                root.TryGetProperty("title", out var titleEl) && titleEl.ValueKind == JsonValueKind.String &&
                root.TryGetProperty("message", out var messageEl) && messageEl.ValueKind == JsonValueKind.String)
            {
                if (root.TryGetProperty("commandId", out var cmdEl) && cmdEl.ValueKind == JsonValueKind.String && Guid.TryParse(cmdEl.GetString(), out var cmdId))
                {
                    entityId = cmdId;
                    entityType = "DeviceCommand";
                }
                return (titleEl.GetString() ?? item.EventType, messageEl.GetString() ?? string.Empty, entityType, entityId);
            }
        }
        catch (JsonException)
        {
        }

        return item.EventType switch
        {
            "PAYMENT_CONFIRMED" => ("Payment confirmed", amount.HasValue ? $"Payment of INR {amount.Value:F2} was confirmed." : "A session payment was confirmed.", entityType, entityId),
            "PAYMENT_FAILED" => ("Payment failure recorded", amount.HasValue ? $"Payment attempt of INR {amount.Value:F2} failed{(string.IsNullOrWhiteSpace(reason) ? "." : $": {reason}.")}" : "A payment failure was recorded.", entityType, entityId),
            "REFUND_CONFIRMED" => ("Cash refund processed", amount.HasValue ? $"Cash refund of INR {amount.Value:F2} was processed." : "A cash refund was processed.", entityType, entityId),
            "INVOICE_VOIDED" => ("Invoice voided", string.IsNullOrWhiteSpace(reason) ? "An unpaid invoice was voided." : $"An invoice was voided: {reason}.", entityType, entityId),
            "WALLET_TOP_UP" => ("Wallet top-up recorded", amount.HasValue ? $"Added INR {amount.Value:F2} to {(string.IsNullOrWhiteSpace(customerName) ? "customer" : customerName)}'s wallet." : "Customer wallet credited.", entityType, entityId),
            "WALLET_DEBIT_CONFIRMED" => ("Wallet debit settled", amount.HasValue ? $"Settled INR {amount.Value:F2} from {(string.IsNullOrWhiteSpace(customerName) ? "customer" : customerName)}'s wallet." : "Invoice settled using prepaid wallet.", entityType, entityId),
            "WALLET_REFUND_CONFIRMED" => ("Wallet refund credited", amount.HasValue ? $"Refunded INR {amount.Value:F2} back to {(string.IsNullOrWhiteSpace(customerName) ? "customer" : customerName)}'s wallet." : "Wallet refund credited.", entityType, entityId),
            "FOOD_ORDER_PLACED" => ("New food order", $"A player ordered food to their seat ({reason}{(amount.HasValue ? $", INR {amount.Value:F2}" : string.Empty)}). Open the Kitchen screen.", entityType, entityId),
            "SELF_SERVICE_EXTENSION_UNPAID" => ("Self-service extension unpaid", amount.HasValue ? $"A customer added time to their session but the wallet payment of INR {amount.Value:F2} failed. Please collect it at the counter." : "A self-service extension is unpaid; collect it at the counter.", entityType, entityId),
            "SESSION_ACTIVATION_FAILED" => ("Self-service PC did not unlock", amount.HasValue ? $"A customer paid INR {amount.Value:F2} but the PC could not be unlocked ({reason}). The wallet was refunded and the session cancelled; please check the PC." : "A self-service PC did not unlock; the payment was refunded.", entityType, entityId),
            "SESSION_ACTIVATION_UNPAID_CANCELLED" => ("Unpaid self-service session cancelled", "A session was started from a gaming PC but the wallet payment never completed. The session was cancelled and nothing was charged; please check the PC.", entityType, entityId),
            "SESSION_ACTIVATION_REVIEW" => ("Self-service payment needs review", amount.HasValue ? $"A customer paid INR {amount.Value:F2}, the PC did not unlock and the automatic refund could not complete ({reason}). Please settle it manually." : "A failed self-service activation needs manual review.", entityType, entityId),
            _ => (item.EventType.Replace('_', ' '), $"Event {item.EventType} recorded ({item.MethodName}).", entityType, entityId)
        };
    }

    private static NotificationInboxDto ToDto(UserNotification n) => new(
        n.Id,
        n.RecipientUserId,
        n.SourceOutboxId,
        n.Title,
        n.Message,
        n.NotificationType,
        n.EntityType,
        n.EntityId,
        n.Status,
        n.IsRead,
        n.CreatedAtUtc,
        n.ReadAtUtc);
}

public sealed record CustomerWalletStatusDto(
    bool Provisioned,
    Guid? WalletId,
    Guid CustomerId,
    string CustomerCode,
    string CustomerName,
    bool CustomerIsActive,
    string Currency,
    decimal Balance,
    string Status,
    DateTime? CreatedAtUtc,
    DateTime? UpdatedAtUtc);

public sealed record WalletTransactionDto(
    Guid Id,
    Guid WalletId,
    Guid CustomerId,
    string TransactionType,
    decimal Amount,
    decimal BalanceBefore,
    decimal BalanceAfter,
    string Currency,
    string PaymentMethod,
    string? ReferenceCode,
    string? Reason,
    string IdempotencyKey,
    Guid? InvoiceId,
    Guid? SessionId,
    Guid? SessionPaymentId,
    Guid? RelatedWalletTransactionId,
    Guid? RecordedByUserId,
    string? RecordedByUsername,
    DateTime CreatedAtUtc);

public sealed record WalletTransactionPageDto(
    int TotalCount,
    int Offset,
    int Limit,
    IReadOnlyList<WalletTransactionDto> Items);

public sealed record WalletMutationResultDto(
    CustomerWalletStatusDto Wallet,
    WalletTransactionDto Transaction,
    bool IdempotentReplay);

public sealed record WalletInvoiceSettlementResultDto(
    CustomerWalletStatusDto Wallet,
    WalletTransactionDto Transaction,
    Guid SessionPaymentId,
    decimal InvoiceTotalAmount,
    decimal InvoicePaidAmount,
    decimal InvoiceRemainingBalance,
    string InvoiceStatus,
    bool IdempotentReplay);

public sealed class CustomerWalletService(GamingCafeDbContext db)
{
    // customer_wallets / wallet_transactions money columns are numeric(10,2), like every other money column.
    private const decimal MaxWalletAmount = 99_999_999.99m;

    public async Task<CustomerWalletStatusDto> GetWalletStatusAsync(Guid customerId, CancellationToken ct = default)
    {
        var customer = await db.Customers.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == customerId, ct)
            ?? throw new KeyNotFoundException("Customer not found.");

        var wallet = await db.CustomerWallets.AsNoTracking()
            .FirstOrDefaultAsync(w => w.CustomerId == customerId, ct);

        return ToStatusDto(customer, wallet);
    }

    public async Task<CustomerWalletStatusDto> ProvisionWalletAsync(Guid customerId, string? currency, Guid actorUserId, CancellationToken ct = default)
    {
        if (actorUserId == Guid.Empty) throw new ArgumentException("Valid actor user identity is required.");
        var normalizedCurrency = string.IsNullOrWhiteSpace(currency) ? "INR" : currency.Trim().ToUpperInvariant();
        if (normalizedCurrency.Length != 3 || !normalizedCurrency.All(char.IsLetter))
            throw new ArgumentException("Currency must be a 3-letter ISO code.");

        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == customerId, ct)
            ?? throw new KeyNotFoundException("Customer not found.");
        if (!customer.IsActive)
            throw new InvalidOperationException("Cannot provision a wallet for an inactive customer.");

        var existing = await db.CustomerWallets.FirstOrDefaultAsync(w => w.CustomerId == customerId, ct);
        if (existing != null)
            return ToStatusDto(customer, existing);

        var now = DateTime.UtcNow;
        var wallet = new CustomerWallet
        {
            Id = Guid.NewGuid(),
            CustomerId = customerId,
            Currency = normalizedCurrency,
            Balance = 0.00m,
            Status = "ACTIVE",
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            RowVersion = 1
        };

        db.CustomerWallets.Add(wallet);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = actorUserId,
            Action = "WALLET_PROVISIONED",
            TargetType = "CustomerWallet",
            TargetId = wallet.Id,
            Details = JsonSerializer.Serialize(new { customerId, currency = wallet.Currency }),
            OccurredAt = now
        });

        try
        {
            await db.SaveChangesAsync(ct);
            return ToStatusDto(customer, wallet);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            db.Entry(wallet).State = EntityState.Detached;
            var createdWallet = await db.CustomerWallets.AsNoTracking().FirstAsync(w => w.CustomerId == customerId, ct);
            return ToStatusDto(customer, createdWallet);
        }
    }

    public async Task<WalletTransactionPageDto> ListTransactionsAsync(
        Guid customerId,
        int offset = 0,
        int limit = 50,
        string? transactionType = null,
        CancellationToken ct = default)
    {
        if (offset < 0 || limit < 1 || limit > 100) throw new ArgumentException("Invalid pagination.");
        var exists = await db.Customers.AsNoTracking().AnyAsync(c => c.Id == customerId, ct);
        if (!exists) throw new KeyNotFoundException("Customer not found.");

        var query = db.WalletTransactions.AsNoTracking()
            .Include(t => t.RecordedByUser)
            .Where(t => t.CustomerId == customerId);

        if (!string.IsNullOrWhiteSpace(transactionType))
        {
            var normalized = transactionType.Trim().ToUpperInvariant();
            if (normalized is not ("TOP_UP" or "DEBIT" or "REFUND" or "REVERSAL"))
                throw new ArgumentException("Transaction type must be TOP_UP, DEBIT, REFUND, or REVERSAL.");
            query = query.Where(t => t.TransactionType == normalized);
        }

        var totalCount = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(t => t.CreatedAtUtc)
            .ThenByDescending(t => t.Id)
            .Skip(offset)
            .Take(limit)
            .Select(t => ToTxDto(t, t.RecordedByUser != null ? t.RecordedByUser.Username : null))
            .ToListAsync(ct);

        return new WalletTransactionPageDto(totalCount, offset, limit, items);
    }

    public Task<WalletMutationResultDto> TopUpCashAsync(
        Guid customerId,
        decimal amount,
        string idempotencyKey,
        Guid actorUserId,
        string? reference = null,
        string? reason = null,
        CancellationToken ct = default)
    {
        if (actorUserId == Guid.Empty || amount <= 0 || amount > MaxWalletAmount || decimal.Round(amount, 2) != amount ||
            string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 120)
            throw new ArgumentException($"Valid actor, positive two-decimal amount of at most {MaxWalletAmount:F2}, and idempotency key are required.");

        var normalizedKey = idempotencyKey.Trim();
        return ExecuteSerializableAsync(async token =>
        {
            var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == customerId, token)
                ?? throw new KeyNotFoundException("Customer not found.");
            if (!customer.IsActive)
                throw new InvalidOperationException("Cannot top up a wallet for an inactive customer.");

            var wallet = await db.CustomerWallets.FirstOrDefaultAsync(w => w.CustomerId == customerId, token);
            var now = DateTime.UtcNow;
            if (wallet == null)
            {
                wallet = new CustomerWallet
                {
                    Id = Guid.NewGuid(),
                    CustomerId = customerId,
                    Currency = "INR",
                    Balance = 0.00m,
                    Status = "ACTIVE",
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                    RowVersion = 1
                };
                db.CustomerWallets.Add(wallet);
            }
            else if (wallet.Status != "ACTIVE")
            {
                throw new InvalidOperationException("Customer wallet is frozen.");
            }

            var existingTx = await db.WalletTransactions.Include(t => t.RecordedByUser)
                .FirstOrDefaultAsync(t => t.WalletId == wallet.Id && t.IdempotencyKey == normalizedKey, token);
            if (existingTx != null)
            {
                if (existingTx.TransactionType == "TOP_UP" && existingTx.Amount == amount)
                    return new WalletMutationResultDto(ToStatusDto(customer, wallet), ToTxDto(existingTx, existingTx.RecordedByUser?.Username), true);
                throw new InvalidOperationException("Idempotency key conflicts with an existing wallet transaction.");
            }

            if (now <= wallet.UpdatedAtUtc) now = wallet.UpdatedAtUtc.AddTicks(10);
            var before = wallet.Balance;
            var after = decimal.Round(before + amount, 2);
            if (after > MaxWalletAmount)
                throw new InvalidOperationException($"Wallet balance cannot exceed {MaxWalletAmount:F2}.");
            wallet.Balance = after;
            wallet.UpdatedAtUtc = now;
            wallet.RowVersion++;

            var cleanRef = TrimToNull(reference, 100);
            var cleanReason = TrimToNull(reason, 300) ?? "Cash wallet top-up";
            var tx = new WalletTransaction
            {
                Id = Guid.NewGuid(),
                WalletId = wallet.Id,
                CustomerId = customerId,
                TransactionType = "TOP_UP",
                Amount = amount,
                BalanceBefore = before,
                BalanceAfter = after,
                Currency = wallet.Currency,
                PaymentMethod = "CASH",
                ReferenceCode = cleanRef,
                Reason = cleanReason,
                IdempotencyKey = normalizedKey,
                RecordedByUserId = actorUserId,
                CreatedAtUtc = now
            };
            db.WalletTransactions.Add(tx);
            db.AuditLogs.Add(new AuditLog
            {
                UserId = actorUserId,
                Action = "WALLET_TOP_UP",
                TargetType = "CustomerWallet",
                TargetId = wallet.Id,
                Details = JsonSerializer.Serialize(new { customerId, transactionId = tx.Id, amount, balanceBefore = before, balanceAfter = after, reference = cleanRef, idempotencyKey = normalizedKey }),
                OccurredAt = now
            });
            db.NotificationOutbox.Add(new NotificationOutbox
            {
                EventType = "WALLET_TOP_UP",
                TargetGroup = "AdminDashboard",
                MethodName = "WalletTopUp",
                PayloadJson = JsonSerializer.Serialize(new { walletId = wallet.Id, customerId, customerName = customer.Name, amount, balanceAfter = after, timestamp = now }),
                CreatedAtUtc = now,
                NextAttemptAtUtc = now
            });

            await db.SaveChangesAsync(token);
            var actorUsername = await db.Users.AsNoTracking().Where(u => u.Id == actorUserId).Select(u => u.Username).FirstOrDefaultAsync(token);
            return new WalletMutationResultDto(ToStatusDto(customer, wallet), ToTxDto(tx, actorUsername), false);
        }, ct);
    }

    /// <summary>
    /// Debits the wallet for a purchase that has no session invoice (a food order). Only stages the changes: the caller owns the
    /// transaction and saves them together with the order, so money and order commit or roll back as one.
    /// </summary>
    public async Task<WalletTransaction> StagePurchaseDebitAsync(Guid customerId, decimal amount, string idempotencyKey, Guid actorUserId,
        Guid? sessionId, string reference, string reason, CancellationToken ct)
    {
        if (amount <= 0 || decimal.Round(amount, 2) != amount) throw new ArgumentException("A positive two-decimal amount is required.");
        var wallet = await db.CustomerWallets.FirstOrDefaultAsync(w => w.CustomerId == customerId, ct)
            ?? throw new InvalidOperationException("Your wallet balance is too low. Recharge at the counter.");
        if (wallet.Status != "ACTIVE") throw new InvalidOperationException("Customer wallet is frozen.");
        if (wallet.Balance < amount) throw new InvalidOperationException("Your wallet balance is too low. Recharge at the counter.");
        return StageWalletEntry(wallet, "DEBIT", -amount, idempotencyKey, actorUserId, sessionId, null, reference, reason);
    }

    /// <summary>Returns a purchase debit to the wallet (the whole amount). Staged like <see cref="StagePurchaseDebitAsync"/>.</summary>
    public async Task<WalletTransaction> StagePurchaseRefundAsync(Guid debitTransactionId, string idempotencyKey, Guid actorUserId, string reason, CancellationToken ct)
    {
        var debit = await db.WalletTransactions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == debitTransactionId && t.TransactionType == "DEBIT", ct)
            ?? throw new KeyNotFoundException("The wallet payment was not found.");
        if (await db.WalletTransactions.AnyAsync(t => t.RelatedWalletTransactionId == debit.Id && t.TransactionType == "REFUND", ct))
            throw new InvalidOperationException("This payment has already been refunded.");
        var wallet = await db.CustomerWallets.FirstAsync(w => w.Id == debit.WalletId, ct);
        // A frozen wallet may still receive its own money back.
        return StageWalletEntry(wallet, "REFUND", debit.Amount, idempotencyKey, actorUserId, debit.SessionId, debit.Id, debit.ReferenceCode, reason);
    }

    private WalletTransaction StageWalletEntry(CustomerWallet wallet, string type, decimal signedAmount, string key, Guid actorUserId,
        Guid? sessionId, Guid? relatedId, string? reference, string reason)
    {
        var now = DateTime.UtcNow;
        if (now <= wallet.UpdatedAtUtc) now = wallet.UpdatedAtUtc.AddTicks(10);
        var before = wallet.Balance;
        wallet.Balance = decimal.Round(before + signedAmount, 2);
        wallet.UpdatedAtUtc = now;
        wallet.RowVersion++;
        var entry = new WalletTransaction
        {
            Id = Guid.NewGuid(), WalletId = wallet.Id, CustomerId = wallet.CustomerId, TransactionType = type, Amount = Math.Abs(signedAmount),
            BalanceBefore = before, BalanceAfter = wallet.Balance, Currency = wallet.Currency, PaymentMethod = "WALLET",
            ReferenceCode = TrimToNull(reference, 100), Reason = TrimToNull(reason, 300), IdempotencyKey = key, SessionId = sessionId,
            RelatedWalletTransactionId = relatedId, RecordedByUserId = actorUserId, CreatedAtUtc = now,
        };
        db.WalletTransactions.Add(entry);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = actorUserId, Action = type == "DEBIT" ? "WALLET_PURCHASE_DEBIT" : "WALLET_PURCHASE_REFUND", TargetType = "CustomerWallet", TargetId = wallet.Id,
            Details = JsonSerializer.Serialize(new { wallet.CustomerId, transactionId = entry.Id, amount = entry.Amount, balanceAfter = entry.BalanceAfter, reference }), OccurredAt = now,
        });
        return entry;
    }

    public Task<WalletInvoiceSettlementResultDto> DebitForInvoiceAsync(
        Guid invoiceId,
        decimal amount,
        string idempotencyKey,
        Guid actorUserId,
        bool allowPartial = false,
        string? reference = null,
        CancellationToken ct = default)
    {
        if (actorUserId == Guid.Empty || amount <= 0 || decimal.Round(amount, 2) != amount ||
            string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 120)
            throw new ArgumentException("Valid actor, positive two-decimal amount, and idempotency key are required.");

        var normalizedKey = idempotencyKey.Trim();
        return ExecuteSerializableAsync(async token =>
        {
            var existingPayment = await db.SessionPayments.AsNoTracking()
                .FirstOrDefaultAsync(p => p.IdempotencyKey == normalizedKey, token);
            if (existingPayment != null)
            {
                if (existingPayment.InvoiceId == invoiceId &&
                    existingPayment.PaymentMethod == "WALLET" &&
                    existingPayment.PaymentStatus == "PAID" &&
                    existingPayment.Amount == amount)
                {
                    return await BuildDebitReplayAsync(invoiceId, existingPayment.Id, token);
                }
                throw new InvalidOperationException("Idempotency key conflicts with an existing payment.");
            }

            var invoice = await db.SessionInvoices
                .Include(i => i.Payments)
                .Include(i => i.Session)
                .FirstOrDefaultAsync(i => i.Id == invoiceId, token)
                ?? throw new KeyNotFoundException("Invoice not found.");

            if (invoice.InvoiceStatus is not ("ISSUED" or "PARTIALLY_PAID") || invoice.Session == null || invoice.Session.SessionStatus == "CANCELLED")
                throw new InvalidOperationException("Invoice cannot be paid in its current state.");

            if (!invoice.Session.CustomerId.HasValue || invoice.Session.CustomerId.Value == Guid.Empty)
                throw new InvalidOperationException("Prepaid wallet settlement requires a registered customer.");

            var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == invoice.Session.CustomerId.Value, token)
                ?? throw new KeyNotFoundException("Customer not found.");
            if (!customer.IsActive)
                throw new InvalidOperationException("Cannot debit wallet of an inactive customer.");

            var wallet = await db.CustomerWallets.FirstOrDefaultAsync(w => w.CustomerId == customer.Id, token)
                ?? throw new InvalidOperationException("Customer wallet has not been provisioned or funded.");
            if (wallet.Status != "ACTIVE")
                throw new InvalidOperationException("Customer wallet is frozen.");
            if (!string.Equals(wallet.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Wallet currency does not match invoice currency.");

            var legacyDiscounts = BillingService.LegacyDiscountTotal(invoice);
            var confirmed = BillingService.CollectedTotal(invoice);
            var remaining = decimal.Round(invoice.TotalAmount - legacyDiscounts - confirmed, 2);
            if (amount > remaining)
                throw new InvalidOperationException("Wallet debit cannot exceed the remaining invoice balance.");
            if (!allowPartial && amount != remaining)
                throw new InvalidOperationException("Wallet debit must match the remaining invoice balance.");
            if (wallet.Balance < amount)
                throw new InvalidOperationException($"Insufficient wallet balance ({wallet.Balance:F2} {wallet.Currency} available, {amount:F2} required).");

            var now = DateTime.UtcNow;
            if (now <= invoice.UpdatedAtUtc) now = invoice.UpdatedAtUtc.AddTicks(10);
            if (now <= wallet.UpdatedAtUtc) now = wallet.UpdatedAtUtc.AddTicks(10);

            var balanceBefore = wallet.Balance;
            var balanceAfter = decimal.Round(balanceBefore - amount, 2);
            wallet.Balance = balanceAfter;
            wallet.UpdatedAtUtc = now;
            wallet.RowVersion++;

            bool isFullPayment = (confirmed + amount) >= invoice.TotalAmount - legacyDiscounts;
            var cleanRef = TrimToNull(reference, 100) ?? $"WLT-{now:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

            var payment = new SessionPayment
            {
                Id = Guid.NewGuid(),
                InvoiceId = invoice.Id,
                SessionId = invoice.SessionId,
                PaymentType = confirmed == 0 ? "INITIAL_PAYMENT" : "ADJUSTMENT",
                Amount = amount,
                Currency = invoice.Currency,
                PaymentMethod = "WALLET",
                PaymentReference = cleanRef,
                PaymentStatus = "PAID",
                IdempotencyKey = normalizedKey,
                RecordedByUserId = actorUserId,
                PaidAt = now,
                CreatedAt = now
            };

            var walletTx = new WalletTransaction
            {
                Id = Guid.NewGuid(),
                WalletId = wallet.Id,
                CustomerId = customer.Id,
                TransactionType = "DEBIT",
                Amount = amount,
                BalanceBefore = balanceBefore,
                BalanceAfter = balanceAfter,
                Currency = wallet.Currency,
                PaymentMethod = "WALLET",
                ReferenceCode = cleanRef,
                Reason = $"Invoice {invoice.InvoiceNumber} payment",
                IdempotencyKey = normalizedKey,
                InvoiceId = invoice.Id,
                SessionId = invoice.SessionId,
                SessionPaymentId = payment.Id,
                RecordedByUserId = actorUserId,
                CreatedAtUtc = now
            };

            invoice.InvoiceStatus = isFullPayment ? "PAID" : "PARTIALLY_PAID";
            invoice.UpdatedAtUtc = now;

            var hasOtherUnpaid = await db.SessionInvoices.AnyAsync(
                x => x.SessionId == invoice.SessionId && x.Id != invoice.Id && (x.InvoiceStatus == "ISSUED" || x.InvoiceStatus == "PARTIALLY_PAID"),
                token);
            invoice.Session.PaymentStatus = (isFullPayment && !hasOtherUnpaid) ? "PAID" : "PARTIALLY_PAID";
            invoice.Session.UpdatedAt = now;

            db.SessionPayments.Add(payment);
            db.WalletTransactions.Add(walletTx);
            db.AuditLogs.Add(new AuditLog
            {
                UserId = actorUserId,
                Action = isFullPayment ? "WALLET_PAYMENT_CONFIRMED" : "PARTIAL_WALLET_PAYMENT_CONFIRMED",
                TargetType = "SessionInvoice",
                TargetId = invoice.Id,
                Details = JsonSerializer.Serialize(new { walletId = wallet.Id, walletTransactionId = walletTx.Id, paymentId = payment.Id, amount, balanceBefore, balanceAfter, invoiceStatus = invoice.InvoiceStatus, idempotencyKey = normalizedKey }),
                OccurredAt = now
            });
            db.NotificationOutbox.Add(new NotificationOutbox
            {
                EventType = "WALLET_DEBIT_CONFIRMED",
                TargetGroup = "AdminDashboard",
                MethodName = "PaymentConfirmed",
                PayloadJson = JsonSerializer.Serialize(new { invoiceId = invoice.Id, sessionId = invoice.SessionId, walletId = wallet.Id, customerId = customer.Id, customerName = customer.Name, paymentId = payment.Id, amount, invoiceStatus = invoice.InvoiceStatus, timestamp = now }),
                CreatedAtUtc = now,
                NextAttemptAtUtc = now
            });

            await db.SaveChangesAsync(token);
            var actorUsername = await db.Users.AsNoTracking().Where(u => u.Id == actorUserId).Select(u => u.Username).FirstOrDefaultAsync(token);
            var paidAmount = decimal.Round(confirmed + amount - legacyDiscounts, 2);
            var remainingAfter = Math.Max(0m, decimal.Round(invoice.TotalAmount - paidAmount, 2));
            return new WalletInvoiceSettlementResultDto(
                ToStatusDto(customer, wallet),
                ToTxDto(walletTx, actorUsername),
                payment.Id,
                invoice.TotalAmount,
                paidAmount,
                remainingAfter,
                invoice.InvoiceStatus,
                false);
        }, ct);
    }

    public Task<WalletInvoiceSettlementResultDto> RefundToWalletAsync(
        Guid invoiceId,
        decimal amount,
        string idempotencyKey,
        Guid actorUserId,
        string reason,
        string? reference = null,
        CancellationToken ct = default)
    {
        if (actorUserId == Guid.Empty || amount <= 0 || decimal.Round(amount, 2) != amount ||
            string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 120)
            throw new ArgumentException("Valid administrator, positive two-decimal amount, and idempotency key are required.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A refund reason is required.");

        var normalizedKey = idempotencyKey.Trim();
        var cleanReason = reason.Trim();
        return ExecuteSerializableAsync(async token =>
        {
            var existingPayment = await db.SessionPayments.AsNoTracking()
                .FirstOrDefaultAsync(p => p.IdempotencyKey == normalizedKey, token);
            if (existingPayment != null)
            {
                if (existingPayment.InvoiceId == invoiceId &&
                    existingPayment.PaymentType == "REFUND" &&
                    existingPayment.PaymentMethod == "WALLET" &&
                    existingPayment.PaymentStatus == "REFUNDED" &&
                    existingPayment.Amount == -amount)
                {
                    return await BuildDebitReplayAsync(invoiceId, existingPayment.Id, token);
                }
                throw new InvalidOperationException("Idempotency key conflicts with an existing refund.");
            }

            var invoice = await db.SessionInvoices
                .Include(i => i.Payments)
                .Include(i => i.Session)
                .FirstOrDefaultAsync(i => i.Id == invoiceId, token)
                ?? throw new KeyNotFoundException("Invoice not found.");

            if (invoice.InvoiceStatus is not ("PAID" or "PARTIALLY_PAID") || invoice.Session == null)
                throw new InvalidOperationException("Only a paid or partially paid invoice can be refunded.");
            if (!invoice.Session.CustomerId.HasValue || invoice.Session.CustomerId.Value == Guid.Empty)
                throw new InvalidOperationException("Wallet refund requires a registered customer.");

            var legacyDiscounts = BillingService.LegacyDiscountTotal(invoice);
            var confirmedRows = invoice.Payments
                .Where(p => p.PaymentStatus is "PAID" or "REFUNDED" && !(p.PaymentType == "ADJUSTMENT" && p.Amount < 0 && p.PaymentStatus == "PAID"))
                .ToList();
            var refundableWallet = decimal.Round(confirmedRows.Where(p => p.PaymentMethod == "WALLET").Sum(p => p.Amount), 2);
            if (refundableWallet <= 0)
                throw new InvalidOperationException("Invoice has no refundable prepaid wallet balance.");
            if (amount > refundableWallet)
                throw new InvalidOperationException($"Refund cannot exceed the refundable wallet balance ({refundableWallet:F2}).");

            var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == invoice.Session.CustomerId.Value, token)
                ?? throw new KeyNotFoundException("Customer not found.");
            var wallet = await db.CustomerWallets.FirstOrDefaultAsync(w => w.CustomerId == customer.Id, token)
                ?? throw new InvalidOperationException("Customer wallet does not exist.");
            if (wallet.Status != "ACTIVE")
                throw new InvalidOperationException("Customer wallet is frozen.");

            var now = DateTime.UtcNow;
            if (now <= invoice.UpdatedAtUtc) now = invoice.UpdatedAtUtc.AddTicks(10);
            if (now <= wallet.UpdatedAtUtc) now = wallet.UpdatedAtUtc.AddTicks(10);

            var balanceBefore = wallet.Balance;
            var balanceAfter = decimal.Round(balanceBefore + amount, 2);
            wallet.Balance = balanceAfter;
            wallet.UpdatedAtUtc = now;
            wallet.RowVersion++;

            var cleanRef = TrimToNull(reference, 100) ?? $"WREF-{now:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
            var originalDebitId = await db.WalletTransactions.AsNoTracking()
                .Where(t => t.WalletId == wallet.Id && t.InvoiceId == invoice.Id && t.TransactionType == "DEBIT")
                .OrderByDescending(t => t.CreatedAtUtc)
                .Select(t => (Guid?)t.Id)
                .FirstOrDefaultAsync(token);

            var refundPayment = new SessionPayment
            {
                Id = Guid.NewGuid(),
                InvoiceId = invoice.Id,
                SessionId = invoice.SessionId,
                PaymentType = "REFUND",
                Amount = -amount,
                Currency = invoice.Currency,
                PaymentMethod = "WALLET",
                PaymentReference = cleanRef,
                PaymentStatus = "REFUNDED",
                IdempotencyKey = normalizedKey,
                RecordedByUserId = actorUserId,
                PaidAt = now,
                CreatedAt = now
            };

            var walletTx = new WalletTransaction
            {
                Id = Guid.NewGuid(),
                WalletId = wallet.Id,
                CustomerId = customer.Id,
                TransactionType = "REFUND",
                Amount = amount,
                BalanceBefore = balanceBefore,
                BalanceAfter = balanceAfter,
                Currency = wallet.Currency,
                PaymentMethod = "WALLET",
                ReferenceCode = cleanRef,
                Reason = cleanReason.Length > 300 ? cleanReason[..300] : cleanReason,
                IdempotencyKey = normalizedKey,
                InvoiceId = invoice.Id,
                SessionId = invoice.SessionId,
                SessionPaymentId = refundPayment.Id,
                RelatedWalletTransactionId = originalDebitId,
                RecordedByUserId = actorUserId,
                CreatedAtUtc = now
            };

            var netCollectedAfter = decimal.Round(confirmedRows.Sum(p => p.Amount) - amount, 2);
            if (netCollectedAfter <= 0)
            {
                invoice.InvoiceStatus = "REFUNDED";
            }
            else if (netCollectedAfter < invoice.TotalAmount - legacyDiscounts)
            {
                invoice.InvoiceStatus = "PARTIALLY_PAID";
            }
            invoice.UpdatedAtUtc = now;

            var hasOtherPaid = await db.SessionInvoices.AnyAsync(
                x => x.SessionId == invoice.SessionId && x.Id != invoice.Id && (x.InvoiceStatus == "PAID" || x.InvoiceStatus == "PARTIALLY_PAID"),
                token);
            invoice.Session.PaymentStatus = netCollectedAfter <= 0 && !hasOtherPaid ? "REFUNDED" : "PARTIALLY_PAID";
            invoice.Session.UpdatedAt = now;

            db.SessionPayments.Add(refundPayment);
            db.WalletTransactions.Add(walletTx);
            db.AuditLogs.Add(new AuditLog
            {
                UserId = actorUserId,
                Action = "WALLET_REFUND_CONFIRMED",
                TargetType = "SessionInvoice",
                TargetId = invoice.Id,
                Details = JsonSerializer.Serialize(new { walletId = wallet.Id, walletTransactionId = walletTx.Id, refundPaymentId = refundPayment.Id, amount, reason = cleanReason, reference = cleanRef, balanceBefore, balanceAfter, invoiceStatus = invoice.InvoiceStatus, idempotencyKey = normalizedKey }),
                OccurredAt = now
            });
            db.NotificationOutbox.Add(new NotificationOutbox
            {
                EventType = "WALLET_REFUND_CONFIRMED",
                TargetGroup = "AdminDashboard",
                MethodName = "RefundConfirmed",
                PayloadJson = JsonSerializer.Serialize(new { invoiceId = invoice.Id, sessionId = invoice.SessionId, walletId = wallet.Id, customerId = customer.Id, customerName = customer.Name, refundId = refundPayment.Id, amount, reason = cleanReason, timestamp = now }),
                CreatedAtUtc = now,
                NextAttemptAtUtc = now
            });

            await db.SaveChangesAsync(token);
            var actorUsername = await db.Users.AsNoTracking().Where(u => u.Id == actorUserId).Select(u => u.Username).FirstOrDefaultAsync(token);
            var paidAmount = decimal.Round(netCollectedAfter - legacyDiscounts, 2);
            var remainingAfter = Math.Max(0m, decimal.Round(invoice.TotalAmount - paidAmount, 2));
            return new WalletInvoiceSettlementResultDto(
                ToStatusDto(customer, wallet),
                ToTxDto(walletTx, actorUsername),
                refundPayment.Id,
                invoice.TotalAmount,
                paidAmount,
                remainingAfter,
                invoice.InvoiceStatus,
                false);
        }, ct);
    }

    private async Task<WalletInvoiceSettlementResultDto> BuildDebitReplayAsync(Guid invoiceId, Guid sessionPaymentId, CancellationToken ct)
    {
        var invoice = await db.SessionInvoices.AsNoTracking()
            .Include(i => i.Payments)
            .Include(i => i.Session)
            .FirstAsync(i => i.Id == invoiceId, ct);
        var customerId = invoice.Session!.CustomerId!.Value;
        var customer = await db.Customers.AsNoTracking().FirstAsync(c => c.Id == customerId, ct);
        var wallet = await db.CustomerWallets.AsNoTracking().FirstAsync(w => w.CustomerId == customerId, ct);
        var walletTx = await db.WalletTransactions.AsNoTracking()
            .Include(t => t.RecordedByUser)
            .FirstAsync(t => t.SessionPaymentId == sessionPaymentId, ct);
        var paidAmount = decimal.Round(invoice.Payments.Where(p => p.PaymentStatus is "PAID" or "REFUNDED").Sum(p => p.Amount), 2);
        var remaining = Math.Max(0m, decimal.Round(invoice.TotalAmount - paidAmount, 2));
        return new WalletInvoiceSettlementResultDto(
            ToStatusDto(customer, wallet),
            ToTxDto(walletTx, walletTx.RecordedByUser?.Username),
            sessionPaymentId,
            invoice.TotalAmount,
            paidAmount,
            remaining,
            invoice.InvoiceStatus,
            true);
    }

    private async Task<T> ExecuteSerializableAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            db.ChangeTracker.Clear();
            await using var tx = db.Database.IsNpgsql() && db.Database.CurrentTransaction == null
                ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct)
                : null;
            try
            {
                var result = await operation(ct);
                if (tx != null) await tx.CommitAsync(ct);
                return result;
            }
            catch (DbUpdateException ex) when (attempt < 2 && (IsSerializationFailure(ex) || IsUniqueViolation(ex)))
            {
                await RollbackQuietlyAsync(tx);
            }
            catch (DbUpdateConcurrencyException) when (attempt < 2)
            {
                await RollbackQuietlyAsync(tx);
            }
            // PostgreSQL can also refuse a serializable transaction at COMMIT (or on a read), with no DbUpdateException.
            catch (Exception ex) when (IsSerializationFailure(ex))
            {
                await RollbackQuietlyAsync(tx);
                if (attempt >= 2)
                    throw new InvalidOperationException("Concurrent wallet transaction could not be completed after retries. Please retry.", ex);
            }
            catch
            {
                await RollbackQuietlyAsync(tx);
                throw;
            }
        }

        throw new InvalidOperationException("Concurrent wallet transaction could not be completed after retries. Please retry.");
    }

    /// <summary>After a failed COMMIT the transaction is already closed; rolling it back must not hide the real error.</summary>
    private static async Task RollbackQuietlyAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? tx)
    {
        if (tx == null) return;
        try { await tx.RollbackAsync(CancellationToken.None); }
        catch (InvalidOperationException) { }
    }

    private static bool IsSerializationFailure(Exception ex)
    {
        for (Exception? e = ex; e != null; e = e.InnerException)
            if (e is PostgresException { SqlState: "40001" or "40P01" }) return true;
        return false;
    }

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException pg && pg.SqlState == "23505";

    private static string? TrimToNull(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }

    private static CustomerWalletStatusDto ToStatusDto(Customer customer, CustomerWallet? wallet) =>
        wallet == null
            ? new CustomerWalletStatusDto(false, null, customer.Id, customer.CustomerCode, customer.Name, customer.IsActive, "INR", 0.00m, "NOT_PROVISIONED", null, null)
            : new CustomerWalletStatusDto(true, wallet.Id, customer.Id, customer.CustomerCode, customer.Name, customer.IsActive, wallet.Currency, wallet.Balance, wallet.Status, wallet.CreatedAtUtc, wallet.UpdatedAtUtc);

    private static WalletTransactionDto ToTxDto(WalletTransaction tx, string? recordedByUsername) =>
        new(
            tx.Id,
            tx.WalletId,
            tx.CustomerId,
            tx.TransactionType,
            tx.Amount,
            tx.BalanceBefore,
            tx.BalanceAfter,
            tx.Currency,
            tx.PaymentMethod,
            tx.ReferenceCode,
            tx.Reason,
            tx.IdempotencyKey,
            tx.InvoiceId,
            tx.SessionId,
            tx.SessionPaymentId,
            tx.RelatedWalletTransactionId,
            tx.RecordedByUserId,
            recordedByUsername,
            tx.CreatedAtUtc);
}

