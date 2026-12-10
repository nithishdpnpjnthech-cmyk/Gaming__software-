using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Data;

public static class WalletAndMembershipModelBuilderExtensions
{
    public static void ConfigureMembershipsAndWallets(this ModelBuilder modelBuilder, bool isNpgsql)
    {
        modelBuilder.Entity<MembershipPlan>(entity =>
        {
            entity.ToTable("membership_plans");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.BranchId).HasColumnName("branch_id").HasDefaultValue(BranchDefaults.DefaultBranchId);
            entity.Property(e => e.Code).HasColumnName("code").HasMaxLength(32).IsRequired();
            entity.Property(e => e.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
            entity.Property(e => e.Description).HasColumnName("description");
            entity.Property(e => e.MonthlyPrice).HasColumnName("monthly_price").HasPrecision(10, 2);
            entity.Property(e => e.DiscountPercent).HasColumnName("discount_percent").HasPrecision(5, 2);
            entity.Property(e => e.IncludedMinutes).HasColumnName("included_minutes");
            entity.Property(e => e.RolloverEnabled).HasColumnName("rollover_enabled");
            entity.Property(e => e.IsActive).HasColumnName("is_active").HasDefaultValue(true);
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc");
            if (isNpgsql)
            {
                entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAtUtc).HasColumnType("timestamptz");
            }
            entity.HasIndex(e => new { e.BranchId, e.Code }).IsUnique().HasDatabaseName("uq_membership_plans_branch_code");
            entity.HasOne(e => e.Branch).WithMany().HasForeignKey(e => e.BranchId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CustomerMembership>(entity =>
        {
            entity.ToTable("customer_memberships");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.BranchId).HasColumnName("branch_id").HasDefaultValue(BranchDefaults.DefaultBranchId);
            entity.Property(e => e.CustomerId).HasColumnName("customer_id");
            entity.Property(e => e.PlanId).HasColumnName("plan_id");
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
            entity.Property(e => e.StartsAtUtc).HasColumnName("starts_at_utc");
            entity.Property(e => e.ExpiresAtUtc).HasColumnName("expires_at_utc");
            entity.Property(e => e.RemainingIncludedMinutes).HasColumnName("remaining_included_minutes");
            entity.Property(e => e.AssignedByUserId).HasColumnName("assigned_by_user_id");
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc");
            if (isNpgsql)
            {
                entity.Property(e => e.StartsAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.ExpiresAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAtUtc).HasColumnType("timestamptz");
            }
            entity.HasOne(e => e.Branch).WithMany().HasForeignKey(e => e.BranchId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Customer).WithMany().HasForeignKey(e => e.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Plan).WithMany().HasForeignKey(e => e.PlanId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.AssignedByUser).WithMany().HasForeignKey(e => e.AssignedByUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasIndex(e => e.CustomerId).IsUnique().HasFilter("status = 'ACTIVE'").HasDatabaseName("uq_customer_memberships_active_customer");
        });

        modelBuilder.Entity<WalletAccount>(entity =>
        {
            entity.ToTable("wallet_accounts");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.BranchId).HasColumnName("branch_id").HasDefaultValue(BranchDefaults.DefaultBranchId);
            entity.Property(e => e.CustomerId).HasColumnName("customer_id");
            entity.Property(e => e.Balance).HasColumnName("balance").HasPrecision(12, 2);
            entity.Property(e => e.Currency).HasColumnName("currency").HasMaxLength(10).HasDefaultValue("INR");
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc").IsConcurrencyToken();
            if (isNpgsql)
            {
                entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAtUtc).HasColumnType("timestamptz");
            }
            entity.HasIndex(e => e.CustomerId).IsUnique().HasDatabaseName("uq_wallet_accounts_customer");
            entity.HasOne(e => e.Branch).WithMany().HasForeignKey(e => e.BranchId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Customer).WithMany().HasForeignKey(e => e.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<WalletTransaction>(entity =>
        {
            entity.ToTable("wallet_transactions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.BranchId).HasColumnName("branch_id").HasDefaultValue(BranchDefaults.DefaultBranchId);
            entity.Property(e => e.WalletId).HasColumnName("wallet_id");
            entity.Property(e => e.CustomerId).HasColumnName("customer_id");
            entity.Property(e => e.TransactionType).HasColumnName("transaction_type").HasMaxLength(20).IsRequired();
            entity.Property(e => e.Amount).HasColumnName("amount").HasPrecision(12, 2);
            entity.Property(e => e.BalanceAfter).HasColumnName("balance_after").HasPrecision(12, 2);
            entity.Property(e => e.PaymentMethod).HasColumnName("payment_method").HasMaxLength(30).HasDefaultValue("CASH");
            entity.Property(e => e.ReferenceType).HasColumnName("reference_type").HasMaxLength(50);
            entity.Property(e => e.ReferenceId).HasColumnName("reference_id");
            entity.Property(e => e.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(128).IsRequired();
            entity.HasIndex(e => e.IdempotencyKey).IsUnique().HasDatabaseName("uq_wallet_transactions_idempotency");
            entity.Property(e => e.Notes).HasColumnName("notes").HasMaxLength(300);
            entity.Property(e => e.RecordedByUserId).HasColumnName("recorded_by_user_id");
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            if (isNpgsql) entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
            entity.HasOne(e => e.Wallet).WithMany(w => w.Transactions).HasForeignKey(e => e.WalletId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Customer).WithMany().HasForeignKey(e => e.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.RecordedByUser).WithMany().HasForeignKey(e => e.RecordedByUserId).OnDelete(DeleteBehavior.SetNull);
        });
    }
}
