using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Data;

public static class FoodModelBuilderExtensions
{
    public static void ConfigureFood(this ModelBuilder modelBuilder, bool isNpgsql)
    {
        // Two sales of the same product at once must not overwrite each other's stock count.
        modelBuilder.Entity<PosProduct>().Property(p => p.StockQuantity).IsConcurrencyToken();

        modelBuilder.Entity<FoodProductImage>(entity =>
        {
            entity.ToTable("food_product_images");
            entity.HasKey(e => e.ProductId);
            entity.Property(e => e.ProductId).HasColumnName("product_id").ValueGeneratedNever();
            entity.Property(e => e.Image).HasColumnName("image").IsRequired();
            entity.Property(e => e.Thumbnail).HasColumnName("thumbnail").IsRequired();
            entity.Property(e => e.Width).HasColumnName("width");
            entity.Property(e => e.Height).HasColumnName("height");
            entity.Property(e => e.Version).HasColumnName("version");
            entity.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc");
            entity.Property(e => e.UpdatedByUserId).HasColumnName("updated_by_user_id");
            if (isNpgsql) entity.Property(e => e.UpdatedAtUtc).HasColumnType("timestamptz");
            entity.HasOne(e => e.Product).WithMany().HasForeignKey(e => e.ProductId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.UpdatedByUser).WithMany().HasForeignKey(e => e.UpdatedByUserId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<FoodOrder>(entity =>
        {
            entity.ToTable("food_orders", t => t.HasCheckConstraint("ck_food_orders_status", "status IN ('NEW','PREPARING','READY','DELIVERED','CANCELLED')"));
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.PosOrderId).HasColumnName("pos_order_id");
            entity.HasIndex(e => e.PosOrderId).IsUnique().HasDatabaseName("ux_food_orders_pos_order");
            entity.Property(e => e.SessionId).HasColumnName("session_id");
            entity.HasIndex(e => e.SessionId).HasDatabaseName("ix_food_orders_session");
            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property(e => e.CustomerId).HasColumnName("customer_id");
            entity.Property(e => e.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(120).IsRequired();
            entity.HasIndex(e => e.IdempotencyKey).IsUnique().HasDatabaseName("ux_food_orders_key");
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(20).IsRequired().IsConcurrencyToken();
            entity.HasIndex(e => e.Status).HasDatabaseName("ix_food_orders_status");
            entity.Property(e => e.Note).HasColumnName("note").HasMaxLength(200);
            entity.Property(e => e.WalletTransactionId).HasColumnName("wallet_transaction_id");
            entity.Property(e => e.RefundWalletTransactionId).HasColumnName("refund_wallet_transaction_id");
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc");
            entity.Property(e => e.UpdatedByUserId).HasColumnName("updated_by_user_id");
            if (isNpgsql)
            {
                entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAtUtc).HasColumnType("timestamptz");
            }
            entity.HasOne(e => e.PosOrder).WithMany().HasForeignKey(e => e.PosOrderId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Session).WithMany().HasForeignKey(e => e.SessionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Device).WithMany().HasForeignKey(e => e.DeviceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Customer).WithMany().HasForeignKey(e => e.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.WalletTransaction).WithMany().HasForeignKey(e => e.WalletTransactionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.RefundWalletTransaction).WithMany().HasForeignKey(e => e.RefundWalletTransactionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.UpdatedByUser).WithMany().HasForeignKey(e => e.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
