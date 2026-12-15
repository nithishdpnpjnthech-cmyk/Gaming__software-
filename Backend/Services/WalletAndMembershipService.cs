using System.Text.Json;
using System.Text.RegularExpressions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

public sealed record SaveMembershipPlanRequest(
    string Code,
    string Name,
    string? Description,
    decimal MonthlyPrice,
    decimal DiscountPercent,
    int IncludedMinutes,
    bool RolloverEnabled,
    bool IsActive = true);

public sealed record CustomerWalletOverviewDto(
    Guid CustomerId,
    decimal WalletBalance,
    string Currency,
    ActiveMembershipDto? ActiveMembership,
    List<WalletLedgerItemDto> Transactions);

public sealed record ActiveMembershipDto(
    Guid Id,
    Guid PlanId,
    string PlanCode,
    string PlanName,
    decimal DiscountPercent,
    int RemainingIncludedMinutes,
    bool RolloverEnabled,
    string Status,
    DateTime StartsAtUtc,
    DateTime ExpiresAtUtc);

public sealed record WalletLedgerItemDto(
    Guid Id,
    string TransactionType,
    decimal Amount,
    decimal BalanceAfter,
    string PaymentMethod,
    string? ReferenceType,
    Guid? ReferenceId,
    string IdempotencyKey,
    string? Notes,
    DateTime CreatedAtUtc);

public sealed record CustomerBenefitSummaryDto(
    Guid CustomerId,
    decimal WalletBalance,
    int RemainingMinutes,
    string TierName);

public sealed class WalletAndMembershipService(GamingCafeDbContext db)
{
    public async Task<List<MembershipPlan>> ListPlansAsync(Guid? branchId = null, bool activeOnly = false, CancellationToken ct = default)
    {
        var query = db.MembershipPlans.AsNoTracking().AsQueryable();
        if (branchId.HasValue) query = query.Where(p => p.BranchId == branchId.Value);
        if (activeOnly) query = query.Where(p => p.IsActive);
        return await query.OrderBy(p => p.MonthlyPrice).ThenBy(p => p.Name).ToListAsync(ct);
    }

    public async Task<MembershipPlan> CreatePlanAsync(SaveMembershipPlanRequest req, Guid actorUserId, Guid? branchId = null, CancellationToken ct = default)
    {
        var code = (req.Code ?? string.Empty).Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(code) || code.Length > 32 || !Regex.IsMatch(code, "^[A-Z0-9_-]+$"))
            throw new ArgumentException("Membership code must be 1-32 uppercase alphanumeric/hyphen/underscore characters.");
        if (string.IsNullOrWhiteSpace(req.Name))
            throw new ArgumentException("Membership plan name is required.");
        if (req.MonthlyPrice is < 0 or > 99999999.99m || decimal.Round(req.MonthlyPrice, 2) != req.MonthlyPrice)
            throw new ArgumentException("Monthly price must be between 0 and 99999999.99 with at most two decimals.");
        if (req.DiscountPercent is < 0 or > 100 || decimal.Round(req.DiscountPercent, 2) != req.DiscountPercent)
            throw new ArgumentException("Discount percentage must be between 0 and 100 with at most two decimals.");
        if (req.IncludedMinutes < 0)
            throw new ArgumentException("Included minutes cannot be negative.");

        var targetBranchId = branchId ?? BranchDefaults.DefaultBranchId;
        if (await db.MembershipPlans.AnyAsync(p => p.BranchId == targetBranchId && p.Code == code, ct))
            throw new InvalidOperationException($"Membership code '{code}' already exists in this branch.");

        var now = DateTime.UtcNow;
        var plan = new MembershipPlan
        {
            Id = Guid.NewGuid(),
            BranchId = targetBranchId,
            Code = code,
            Name = req.Name.Trim(),
            Description = req.Description?.Trim(),
            MonthlyPrice = decimal.Round(req.MonthlyPrice, 2),
            DiscountPercent = decimal.Round(req.DiscountPercent, 2),
            IncludedMinutes = req.IncludedMinutes,
            RolloverEnabled = req.RolloverEnabled,
            IsActive = req.IsActive,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        db.MembershipPlans.Add(plan);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = actorUserId,
            Action = "MEMBERSHIP_PLAN_CREATED",
            TargetType = "MembershipPlan",
            TargetId = plan.Id,
            Details = JsonSerializer.Serialize(new { plan.Code, plan.Name, plan.MonthlyPrice, plan.DiscountPercent, plan.IncludedMinutes, plan.RolloverEnabled }),
            OccurredAt = now
        });
        await db.SaveChangesAsync(ct);
        return plan;
    }

    public async Task<MembershipPlan> UpdatePlanAsync(Guid planId, SaveMembershipPlanRequest req, Guid actorUserId, CancellationToken ct = default)
    {
        var plan = await db.MembershipPlans.FirstOrDefaultAsync(p => p.Id == planId, ct)
            ?? throw new KeyNotFoundException("Membership plan not found.");
        if (string.IsNullOrWhiteSpace(req.Name))
            throw new ArgumentException("Membership plan name is required.");
        if (req.MonthlyPrice is < 0 or > 99999999.99m || decimal.Round(req.MonthlyPrice, 2) != req.MonthlyPrice)
            throw new ArgumentException("Monthly price must be between 0 and 99999999.99 with at most two decimals.");
        if (req.DiscountPercent is < 0 or > 100 || decimal.Round(req.DiscountPercent, 2) != req.DiscountPercent)
            throw new ArgumentException("Discount percentage must be between 0 and 100 with at most two decimals.");
        if (req.IncludedMinutes < 0)
            throw new ArgumentException("Included minutes cannot be negative.");

        var now = DateTime.UtcNow;
        plan.Name = req.Name.Trim();
        plan.Description = req.Description?.Trim();
        plan.MonthlyPrice = decimal.Round(req.MonthlyPrice, 2);
        plan.DiscountPercent = decimal.Round(req.DiscountPercent, 2);
        plan.IncludedMinutes = req.IncludedMinutes;
        plan.RolloverEnabled = req.RolloverEnabled;
        plan.IsActive = req.IsActive;
        plan.UpdatedAtUtc = now;

        db.AuditLogs.Add(new AuditLog
        {
            UserId = actorUserId,
            Action = "MEMBERSHIP_PLAN_UPDATED",
            TargetType = "MembershipPlan",
            TargetId = plan.Id,
            Details = JsonSerializer.Serialize(new { plan.Name, plan.MonthlyPrice, plan.DiscountPercent, plan.IncludedMinutes, plan.RolloverEnabled, plan.IsActive }),
            OccurredAt = now
        });
        await db.SaveChangesAsync(ct);
        return plan;
    }

    public async Task<ActiveMembershipDto> AssignMembershipAsync(Guid customerId, Guid planId, int durationDays, Guid actorUserId, CancellationToken ct = default)
    {
        if (durationDays is < 1 or > 3650)
            throw new ArgumentException("Duration must be between 1 and 3650 days.");

        // Serialize membership replacement for one customer. The partial unique
        // index is the final safeguard even when another writer bypasses this service.
        var ownsTransaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null;
        await using var transaction = ownsTransaction ? await db.Database.BeginTransactionAsync(ct) : null;
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM customers WHERE id = {customerId} FOR UPDATE", ct);

        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == customerId, ct)
            ?? throw new KeyNotFoundException("Customer not found.");
        if (!customer.IsActive)
            throw new InvalidOperationException("Cannot assign a membership to an inactive customer.");

        var plan = await db.MembershipPlans.FirstOrDefaultAsync(p => p.Id == planId, ct)
            ?? throw new KeyNotFoundException("Membership plan not found.");
        if (!plan.IsActive)
            throw new InvalidOperationException("Cannot assign an inactive membership plan.");
        if (plan.BranchId != customer.BranchId)
            throw new InvalidOperationException("Membership plan and customer must belong to the same branch.");

        var now = DateTime.UtcNow;
        var priorActive = await db.CustomerMemberships
            .Where(m => m.CustomerId == customerId && m.Status == "ACTIVE")
            .ToListAsync(ct);

        int carriedMinutes = 0;
        foreach (var prev in priorActive)
        {
            if (plan.RolloverEnabled && prev.ExpiresAtUtc > now)
                carriedMinutes += prev.RemainingIncludedMinutes;
            prev.Status = prev.ExpiresAtUtc <= now ? "EXPIRED" : "CANCELLED";
            prev.UpdatedAtUtc = now;
        }
        // Release the active-membership unique slot before inserting its
        // replacement, but keep both writes in the same transaction.
        if (priorActive.Count > 0) await db.SaveChangesAsync(ct);

        var membership = new CustomerMembership
        {
            Id = Guid.NewGuid(),
            BranchId = customer.BranchId,
            CustomerId = customer.Id,
            PlanId = plan.Id,
            Status = "ACTIVE",
            StartsAtUtc = now,
            ExpiresAtUtc = now.AddDays(durationDays),
            RemainingIncludedMinutes = plan.IncludedMinutes + carriedMinutes,
            AssignedByUserId = actorUserId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        db.CustomerMemberships.Add(membership);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = actorUserId,
            Action = "CUSTOMER_MEMBERSHIP_ASSIGNED",
            TargetType = "CustomerMembership",
            TargetId = membership.Id,
            Details = JsonSerializer.Serialize(new { customerId, planId, plan.Code, membership.ExpiresAtUtc, membership.RemainingIncludedMinutes }),
            OccurredAt = now
        });
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);

        return new ActiveMembershipDto(
            membership.Id, plan.Id, plan.Code, plan.Name, plan.DiscountPercent,
            membership.RemainingIncludedMinutes, plan.RolloverEnabled, membership.Status,
            membership.StartsAtUtc, membership.ExpiresAtUtc);
    }

    public async Task CancelMembershipAsync(Guid customerId, Guid membershipId, Guid actorUserId, CancellationToken ct = default)
    {
        var membership = await db.CustomerMemberships.FirstOrDefaultAsync(m => m.Id == membershipId && m.CustomerId == customerId, ct)
            ?? throw new KeyNotFoundException("Customer membership not found.");
        if (membership.Status != "ACTIVE")
            throw new InvalidOperationException("Only active memberships can be cancelled.");

        var now = DateTime.UtcNow;
        membership.Status = "CANCELLED";
        membership.UpdatedAtUtc = now;
        db.AuditLogs.Add(new AuditLog
        {
            UserId = actorUserId,
            Action = "CUSTOMER_MEMBERSHIP_CANCELLED",
            TargetType = "CustomerMembership",
            TargetId = membership.Id,
            Details = JsonSerializer.Serialize(new { customerId }),
            OccurredAt = now
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<CustomerWalletOverviewDto> GetWalletAndMembershipAsync(Guid customerId, CancellationToken ct = default)
    {
        var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId, ct)
            ?? throw new KeyNotFoundException("Customer not found.");

        var wallet = await db.WalletAccounts.AsNoTracking().FirstOrDefaultAsync(w => w.CustomerId == customerId, ct);
        var now = DateTime.UtcNow;

        var activeMembership = await db.CustomerMemberships.AsNoTracking()
            .Include(m => m.Plan)
            .Where(m => m.CustomerId == customerId && m.Status == "ACTIVE" && m.ExpiresAtUtc > now)
            .OrderByDescending(m => m.StartsAtUtc)
            .FirstOrDefaultAsync(ct);

        var txs = await db.WalletTransactions.AsNoTracking()
            .Where(t => t.CustomerId == customerId)
            .OrderByDescending(t => t.CreatedAtUtc)
            .Take(100)
            .Select(t => new WalletLedgerItemDto(
                t.Id, t.TransactionType, t.Amount, t.BalanceAfter, t.PaymentMethod,
                t.ReferenceType, t.ReferenceId, t.IdempotencyKey, t.Notes, t.CreatedAtUtc))
            .ToListAsync(ct);

        var activeDto = activeMembership?.Plan == null
            ? null
            : new ActiveMembershipDto(
                activeMembership.Id,
                activeMembership.Plan.Id,
                activeMembership.Plan.Code,
                activeMembership.Plan.Name,
                activeMembership.Plan.DiscountPercent,
                activeMembership.RemainingIncludedMinutes,
                activeMembership.Plan.RolloverEnabled,
                activeMembership.Status,
                activeMembership.StartsAtUtc,
                activeMembership.ExpiresAtUtc);

        return new CustomerWalletOverviewDto(customer.Id, wallet?.Balance ?? 0m, wallet?.Currency ?? "INR", activeDto, txs);
    }

    public async Task<WalletTransaction> TopUpWalletAsync(
        Guid customerId,
        decimal amount,
        string paymentMethod,
        string idempotencyKey,
        string? notes,
        Guid actorUserId,
        CancellationToken ct = default)
    {
        const decimal maximumWalletBalance = 9999999999.99m;
        if (amount <= 0 || amount > maximumWalletBalance || decimal.Round(amount, 2) != amount)
            throw new ArgumentException("Top-up amount must be positive, at most 9999999999.99, and have at most 2 decimals.");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128)
            throw new ArgumentException("Valid idempotency key is required.");

        var method = (paymentMethod ?? string.Empty).Trim().ToUpperInvariant();
        if (method is not ("CASH" or "UPI" or "CARD"))
            throw new ArgumentException("Top-up payment method must be CASH, UPI, or CARD.");
        if (method != "CASH")
            throw new InvalidOperationException("Electronic wallet top-ups require a verified payment settlement; this integration is not available.");

        var key = idempotencyKey.Trim();
        var existing = await db.WalletTransactions.AsNoTracking().FirstOrDefaultAsync(t => t.IdempotencyKey == key, ct);
        if (existing != null)
        {
            WalletMutationIdentity.EnsureSame(
                new(customerId, amount, "TOPUP", method, "WALLET_TOPUP", null),
                new(existing.CustomerId, existing.Amount, existing.TransactionType, existing.PaymentMethod, existing.ReferenceType, existing.ReferenceId));
            return existing;
        }

        var useTx = db.Database.IsRelational();
        await using var tx = useTx ? await db.Database.BeginTransactionAsync(ct) : null;

        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == customerId, ct)
            ?? throw new KeyNotFoundException("Customer not found.");
        if (!customer.IsActive)
            throw new InvalidOperationException("Cannot top up wallet for an inactive customer.");

        var now = DateTime.UtcNow;
        var wallet = await db.WalletAccounts.FirstOrDefaultAsync(w => w.CustomerId == customerId, ct);
        if (wallet is not null && amount > maximumWalletBalance - wallet.Balance)
            throw new InvalidOperationException("Top-up would exceed the maximum wallet balance.");
        if (wallet == null)
        {
            wallet = new WalletAccount
            {
                Id = Guid.NewGuid(),
                BranchId = customer.BranchId,
                CustomerId = customer.Id,
                Balance = 0m,
                Currency = "INR",
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            db.WalletAccounts.Add(wallet);
        }

        if (now <= wallet.UpdatedAtUtc) now = wallet.UpdatedAtUtc.AddTicks(10);
        wallet.Balance = decimal.Round(wallet.Balance + amount, 2);
        wallet.UpdatedAtUtc = now;

        var ledgerEntry = new WalletTransaction
        {
            Id = Guid.NewGuid(),
            BranchId = customer.BranchId,
            WalletId = wallet.Id,
            CustomerId = customer.Id,
            TransactionType = "TOPUP",
            Amount = amount,
            BalanceAfter = wallet.Balance,
            PaymentMethod = method,
            ReferenceType = "WALLET_TOPUP",
            IdempotencyKey = key,
            Notes = notes?.Trim(),
            RecordedByUserId = actorUserId,
            CreatedAtUtc = now
        };
        db.WalletTransactions.Add(ledgerEntry);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = actorUserId,
            Action = "WALLET_TOPUP",
            TargetType = "WalletAccount",
            TargetId = wallet.Id,
            Details = JsonSerializer.Serialize(new { customerId, amount, method, balanceAfter = wallet.Balance }),
            OccurredAt = now
        });

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) { throw new InvalidOperationException("Concurrent wallet modification detected; retry with the same key.", ex); }

        if (tx != null) await tx.CommitAsync(ct);
        return ledgerEntry;
    }

    public async Task<WalletTransaction> DebitWalletAsync(
        Guid customerId,
        decimal amount,
        string referenceType,
        Guid? referenceId,
        string idempotencyKey,
        string? notes,
        Guid actorUserId,
        CancellationToken ct = default,
        bool manageSaveAndTransaction = true)
    {
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            throw new ArgumentException("Debit amount must be positive with at most 2 decimals.");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128)
            throw new ArgumentException("Valid idempotency key is required.");

        var normalizedReferenceType = (referenceType ?? string.Empty).Trim();
        if (normalizedReferenceType.Length is < 1 or > 50)
            throw new ArgumentException("A reference type of up to 50 characters is required.");

        var key = idempotencyKey.Trim();
        var existing = await db.WalletTransactions.AsNoTracking().FirstOrDefaultAsync(t => t.IdempotencyKey == key, ct);
        if (existing != null)
        {
            WalletMutationIdentity.EnsureSame(
                new(customerId, -amount, "DEBIT", "WALLET", normalizedReferenceType, referenceId),
                new(existing.CustomerId, existing.Amount, existing.TransactionType, existing.PaymentMethod, existing.ReferenceType, existing.ReferenceId));
            return existing;
        }

        var useTx = manageSaveAndTransaction && db.Database.IsRelational();
        await using var tx = useTx ? await db.Database.BeginTransactionAsync(ct) : null;

        var wallet = await db.WalletAccounts.FirstOrDefaultAsync(w => w.CustomerId == customerId, ct)
            ?? throw new InvalidOperationException("Insufficient wallet balance (customer has no funded wallet account).");
        if (wallet.Balance < amount)
            throw new InvalidOperationException($"Insufficient wallet balance (available: {wallet.Balance:F2}, required: {amount:F2}).");

        var now = DateTime.UtcNow;
        if (now <= wallet.UpdatedAtUtc) now = wallet.UpdatedAtUtc.AddTicks(10);
        wallet.Balance = decimal.Round(wallet.Balance - amount, 2);
        wallet.UpdatedAtUtc = now;

        var ledgerEntry = new WalletTransaction
        {
            Id = Guid.NewGuid(),
            BranchId = wallet.BranchId,
            WalletId = wallet.Id,
            CustomerId = customerId,
            TransactionType = "DEBIT",
            Amount = -amount,
            BalanceAfter = wallet.Balance,
            PaymentMethod = "WALLET",
            ReferenceType = normalizedReferenceType,
            ReferenceId = referenceId,
            IdempotencyKey = key,
            Notes = notes?.Trim(),
            RecordedByUserId = actorUserId,
            CreatedAtUtc = now
        };
        db.WalletTransactions.Add(ledgerEntry);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = actorUserId,
            Action = "WALLET_DEBIT",
            TargetType = "WalletAccount",
            TargetId = wallet.Id,
            Details = JsonSerializer.Serialize(new { customerId, amount, referenceType, referenceId, balanceAfter = wallet.Balance }),
            OccurredAt = now
        });

        if (manageSaveAndTransaction)
        {
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException ex) { throw new InvalidOperationException("Concurrent wallet modification detected; retry with the same key.", ex); }
            if (tx != null) await tx.CommitAsync(ct);
        }

        return ledgerEntry;
    }

    public async Task<Dictionary<Guid, CustomerBenefitSummaryDto>> GetCustomerBenefitSummariesAsync(
        Guid? branchId = null, CancellationToken ct = default)
    {
        var wallets = await db.WalletAccounts.AsNoTracking()
            .Where(w => !branchId.HasValue || w.BranchId == branchId.Value)
            .Select(w => new { w.CustomerId, w.Balance })
            .ToDictionaryAsync(w => w.CustomerId, w => w.Balance, ct);

        var now = DateTime.UtcNow;
        var memberships = await db.CustomerMemberships.AsNoTracking()
            .Include(m => m.Plan)
            .Where(m => (!branchId.HasValue || m.BranchId == branchId.Value) && m.Status == "ACTIVE" && m.ExpiresAtUtc > now)
            .OrderByDescending(m => m.StartsAtUtc)
            .ToListAsync(ct);

        var membershipMap = memberships
            .GroupBy(m => m.CustomerId)
            .ToDictionary(g => g.Key, g => g.First());

        var ids = wallets.Keys.Union(membershipMap.Keys).Distinct();
        var result = new Dictionary<Guid, CustomerBenefitSummaryDto>();
        foreach (var id in ids)
        {
            membershipMap.TryGetValue(id, out var mem);
            result[id] = new CustomerBenefitSummaryDto(
                id,
                wallets.GetValueOrDefault(id),
                mem?.RemainingIncludedMinutes ?? 0,
                mem?.Plan?.Name ?? "Standard");
        }
        return result;
    }
}
