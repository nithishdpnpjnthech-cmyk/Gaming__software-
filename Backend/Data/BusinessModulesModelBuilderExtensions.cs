using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Data;

public static class BusinessModulesModelBuilderExtensions
{
    public static void ConfigureBusinessModules(this ModelBuilder modelBuilder, bool isNpgsql)
    {
        modelBuilder.Entity<CashDrawerShift>(entity =>
        {
            entity.ToTable("cash_drawer_shifts");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.BranchId).HasColumnName("branch_id").HasDefaultValue(BranchDefaults.DefaultBranchId);
            entity.Property(e => e.OpenedByUserId).HasColumnName("opened_by_user_id");
            entity.Property(e => e.ClosedByUserId).HasColumnName("closed_by_user_id");
            entity.Property(e => e.OpeningBalance).HasColumnName("opening_balance").HasPrecision(10, 2);
            entity.Property(e => e.ExpectedClosingCash).HasColumnName("expected_closing_cash").HasPrecision(10, 2);
            entity.Property(e => e.ActualClosingCash).HasColumnName("actual_closing_cash").HasPrecision(10, 2);
            entity.Property(e => e.Discrepancy).HasColumnName("discrepancy").HasPrecision(10, 2);
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
            entity.Property(e => e.Notes).HasColumnName("notes").HasMaxLength(500);
            entity.Property(e => e.OpenedAtUtc).HasColumnName("opened_at_utc");
            entity.Property(e => e.ClosedAtUtc).HasColumnName("closed_at_utc");
            if (isNpgsql)
            {
                entity.Property(e => e.OpenedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.ClosedAtUtc).HasColumnType("timestamptz");
                entity.HasIndex(e => new { e.BranchId, e.Status }).HasFilter("status = 'OPEN'").IsUnique().HasDatabaseName("ux_cash_drawer_shifts_single_open");
            }
            entity.HasOne(e => e.OpenedByUser).WithMany().HasForeignKey(e => e.OpenedByUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.ClosedByUser).WithMany().HasForeignKey(e => e.ClosedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CashDrawerMovement>(entity =>
        {
            entity.ToTable("cash_drawer_movements");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.ShiftId).HasColumnName("shift_id");
            entity.Property(e => e.MovementType).HasColumnName("movement_type").HasMaxLength(20).IsRequired();
            entity.Property(e => e.Amount).HasColumnName("amount").HasPrecision(10, 2);
            entity.Property(e => e.Reason).HasColumnName("reason").HasMaxLength(300).IsRequired();
            entity.Property(e => e.RecordedByUserId).HasColumnName("recorded_by_user_id");
            entity.Property(e => e.OccurredAtUtc).HasColumnName("occurred_at_utc");
            if (isNpgsql) entity.Property(e => e.OccurredAtUtc).HasColumnType("timestamptz");
            entity.HasOne(e => e.Shift).WithMany(s => s.Movements).HasForeignKey(e => e.ShiftId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.RecordedByUser).WithMany().HasForeignKey(e => e.RecordedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ExpenseCategory>(entity =>
        {
            entity.ToTable("expense_categories");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
            entity.HasIndex(e => e.Name).IsUnique();
            entity.Property(e => e.IsActive).HasColumnName("is_active").HasDefaultValue(true);
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            if (isNpgsql) entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
        });

        modelBuilder.Entity<Expense>(entity =>
        {
            entity.ToTable("expenses");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.BranchId).HasColumnName("branch_id").HasDefaultValue(BranchDefaults.DefaultBranchId);
            entity.Property(e => e.CategoryId).HasColumnName("category_id");
            entity.Property(e => e.Amount).HasColumnName("amount").HasPrecision(10, 2);
            entity.Property(e => e.Description).HasColumnName("description").HasMaxLength(400).IsRequired();
            entity.Property(e => e.ExpenseDateUtc).HasColumnName("expense_date_utc");
            entity.Property(e => e.StaffUserId).HasColumnName("staff_user_id");
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
            entity.Property(e => e.ReversedByUserId).HasColumnName("reversed_by_user_id");
            entity.Property(e => e.ReversalReason).HasColumnName("reversal_reason").HasMaxLength(300);
            entity.Property(e => e.ReversedAtUtc).HasColumnName("reversed_at_utc");
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            if (isNpgsql)
            {
                entity.Property(e => e.ExpenseDateUtc).HasColumnType("timestamptz");
                entity.Property(e => e.ReversedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
            }
            entity.HasOne(e => e.Category).WithMany().HasForeignKey(e => e.CategoryId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.StaffUser).WithMany().HasForeignKey(e => e.StaffUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.ReversedByUser).WithMany().HasForeignKey(e => e.ReversedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Offer>(entity =>
        {
            entity.ToTable("offers");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
            entity.Property(e => e.Code).HasColumnName("code").HasMaxLength(50).IsRequired();
            entity.HasIndex(e => e.Code).IsUnique();
            entity.Property(e => e.DiscountType).HasColumnName("discount_type").HasMaxLength(20).IsRequired();
            entity.Property(e => e.DiscountValue).HasColumnName("discount_value").HasPrecision(10, 2);
            entity.Property(e => e.ValidFromUtc).HasColumnName("valid_from_utc");
            entity.Property(e => e.ValidToUtc).HasColumnName("valid_to_utc");
            entity.Property(e => e.IsActive).HasColumnName("is_active").HasDefaultValue(true);
            entity.Property(e => e.CreatedByUserId).HasColumnName("created_by_user_id");
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc");
            if (isNpgsql)
            {
                entity.Property(e => e.ValidFromUtc).HasColumnType("timestamptz");
                entity.Property(e => e.ValidToUtc).HasColumnType("timestamptz");
                entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAtUtc).HasColumnType("timestamptz");
            }
            entity.HasOne(e => e.CreatedByUser).WithMany().HasForeignKey(e => e.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OfferApplication>(entity =>
        {
            entity.ToTable("offer_applications");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.OfferId).HasColumnName("offer_id");
            entity.Property(e => e.InvoiceId).HasColumnName("invoice_id");
            entity.Property(e => e.DiscountAmount).HasColumnName("discount_amount").HasPrecision(10, 2);
            entity.Property(e => e.AppliedByUserId).HasColumnName("applied_by_user_id");
            entity.Property(e => e.AppliedAtUtc).HasColumnName("applied_at_utc");
            if (isNpgsql) entity.Property(e => e.AppliedAtUtc).HasColumnType("timestamptz");
            entity.HasIndex(e => e.InvoiceId).IsUnique();
            entity.HasOne(e => e.Offer).WithMany().HasForeignKey(e => e.OfferId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Invoice).WithMany().HasForeignKey(e => e.InvoiceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.AppliedByUser).WithMany().HasForeignKey(e => e.AppliedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PosCategory>(entity =>
        {
            entity.ToTable("pos_categories");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
            entity.HasIndex(e => e.Name).IsUnique();
            entity.Property(e => e.IsActive).HasColumnName("is_active").HasDefaultValue(true);
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            if (isNpgsql) entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
        });

        modelBuilder.Entity<PosProduct>(entity =>
        {
            entity.ToTable("pos_products");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.BranchId).HasColumnName("branch_id").HasDefaultValue(BranchDefaults.DefaultBranchId);
            entity.Property(e => e.CategoryId).HasColumnName("category_id");
            entity.Property(e => e.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
            entity.Property(e => e.SellingPrice).HasColumnName("selling_price").HasPrecision(10, 2);
            entity.Property(e => e.StockQuantity).HasColumnName("stock_quantity");
            entity.Property(e => e.IsAvailable).HasColumnName("is_available").HasDefaultValue(true);
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc");
            if (isNpgsql)
            {
                entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAtUtc).HasColumnType("timestamptz");
            }
            entity.HasOne(e => e.Category).WithMany().HasForeignKey(e => e.CategoryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PosOrder>(entity =>
        {
            entity.ToTable("pos_orders");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.BranchId).HasColumnName("branch_id").HasDefaultValue(BranchDefaults.DefaultBranchId);
            entity.Property(e => e.OrderNumber).HasColumnName("order_number").HasMaxLength(40).IsRequired();
            entity.HasIndex(e => e.OrderNumber).IsUnique();
            entity.Property(e => e.CustomerId).HasColumnName("customer_id");
            entity.Property(e => e.SessionId).HasColumnName("session_id");
            entity.Property(e => e.TotalAmount).HasColumnName("total_amount").HasPrecision(10, 2);
            entity.Property(e => e.PaymentMethod).HasColumnName("payment_method").HasMaxLength(30).IsRequired();
            entity.Property(e => e.PaymentStatus).HasColumnName("payment_status").HasMaxLength(20).IsRequired();
            entity.Property(e => e.CreatedByUserId).HasColumnName("created_by_user_id");
            entity.Property(e => e.CancelledByUserId).HasColumnName("cancelled_by_user_id");
            entity.Property(e => e.CancellationReason).HasColumnName("cancellation_reason").HasMaxLength(300);
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.CancelledAtUtc).HasColumnName("cancelled_at_utc");
            if (isNpgsql)
            {
                entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.CancelledAtUtc).HasColumnType("timestamptz");
            }
            entity.HasOne(e => e.Customer).WithMany().HasForeignKey(e => e.CustomerId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.Session).WithMany().HasForeignKey(e => e.SessionId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.CreatedByUser).WithMany().HasForeignKey(e => e.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.CancelledByUser).WithMany().HasForeignKey(e => e.CancelledByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PosOrderItem>(entity =>
        {
            entity.ToTable("pos_order_items");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.OrderId).HasColumnName("order_id");
            entity.Property(e => e.ProductId).HasColumnName("product_id");
            entity.Property(e => e.ProductNameSnapshot).HasColumnName("product_name_snapshot").HasMaxLength(150).IsRequired();
            entity.Property(e => e.UnitPriceSnapshot).HasColumnName("unit_price_snapshot").HasPrecision(10, 2);
            entity.Property(e => e.Quantity).HasColumnName("quantity");
            entity.Property(e => e.LineTotal).HasColumnName("line_total").HasPrecision(10, 2);
            entity.HasOne(e => e.Order).WithMany(o => o.Items).HasForeignKey(e => e.OrderId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Product).WithMany().HasForeignKey(e => e.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PosStockMovement>(entity =>
        {
            entity.ToTable("pos_stock_movements");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.ProductId).HasColumnName("product_id");
            entity.Property(e => e.MovementType).HasColumnName("movement_type").HasMaxLength(20).IsRequired();
            entity.Property(e => e.QuantityDelta).HasColumnName("quantity_delta");
            entity.Property(e => e.ReferenceId).HasColumnName("reference_id");
            entity.Property(e => e.Reason).HasColumnName("reason").HasMaxLength(300).IsRequired();
            entity.Property(e => e.RecordedByUserId).HasColumnName("recorded_by_user_id");
            entity.Property(e => e.OccurredAtUtc).HasColumnName("occurred_at_utc");
            if (isNpgsql) entity.Property(e => e.OccurredAtUtc).HasColumnType("timestamptz");
            entity.HasOne(e => e.Product).WithMany().HasForeignKey(e => e.ProductId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.RecordedByUser).WithMany().HasForeignKey(e => e.RecordedByUserId).OnDelete(DeleteBehavior.Restrict);
            // Only SALE movements set reference_id, and it is always the POS order that sold the stock.
            entity.HasOne<PosOrder>().WithMany().HasForeignKey(e => e.ReferenceId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StationBooking>(entity =>
        {
            entity.ToTable("station_bookings");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.BranchId).HasColumnName("branch_id").HasDefaultValue(BranchDefaults.DefaultBranchId);
            entity.Property(e => e.CustomerId).HasColumnName("customer_id");
            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property(e => e.StartTimeUtc).HasColumnName("start_time_utc");
            entity.Property(e => e.DurationMinutes).HasColumnName("duration_minutes");
            entity.Property(e => e.EndTimeUtc).HasColumnName("end_time_utc");
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
            entity.Property(e => e.ConvertedSessionId).HasColumnName("converted_session_id");
            entity.Property(e => e.HoldExpiresAtUtc).HasColumnName("hold_expires_at_utc");
            entity.Property(e => e.Notes).HasColumnName("notes").HasMaxLength(400);
            entity.Property(e => e.CreatedByUserId).HasColumnName("created_by_user_id");
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc");
            if (isNpgsql)
            {
                entity.Property(e => e.StartTimeUtc).HasColumnType("timestamptz");
                entity.Property(e => e.EndTimeUtc).HasColumnType("timestamptz");
                entity.Property(e => e.HoldExpiresAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAtUtc).HasColumnType("timestamptz");
            }
            entity.HasOne(e => e.Customer).WithMany().HasForeignKey(e => e.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Device).WithMany().HasForeignKey(e => e.DeviceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.ConvertedSession).WithMany().HasForeignKey(e => e.ConvertedSessionId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.CreatedByUser).WithMany().HasForeignKey(e => e.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Game>(entity =>
        {
            entity.ToTable("games");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Title).HasColumnName("title").HasMaxLength(150).IsRequired();
            entity.Property(e => e.Category).HasColumnName("category").HasMaxLength(80).IsRequired();
            entity.Property(e => e.Publisher).HasColumnName("publisher").HasMaxLength(120);
            entity.Property(e => e.ArtworkDataUri).HasColumnName("artwork_data_uri").HasMaxLength(1_400_000);
            entity.Property(e => e.IsAvailable).HasColumnName("is_available").HasDefaultValue(true);
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc");
            if (isNpgsql)
            {
                entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAtUtc).HasColumnType("timestamptz");
            }
        });

        modelBuilder.Entity<GameDevice>(entity =>
        {
            entity.ToTable("game_devices");
            entity.HasKey(e => new { e.GameId, e.DeviceId });
            entity.Property(e => e.GameId).HasColumnName("game_id");
            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property(e => e.ExecutablePath).HasColumnName("executable_path").HasMaxLength(1024);
            entity.Property(e => e.WorkingDirectory).HasColumnName("working_directory").HasMaxLength(1024);
            entity.Property(e => e.LaunchArgumentsJson).HasColumnName("launch_arguments_json").HasMaxLength(4000);
            entity.HasOne(e => e.Game).WithMany(g => g.SupportedDevices).HasForeignKey(e => e.GameId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Device).WithMany().HasForeignKey(e => e.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Tournament>(entity =>
        {
            entity.ToTable("tournaments");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
            entity.Property(e => e.GameId).HasColumnName("game_id");
            entity.Property(e => e.ScheduledAtUtc).HasColumnName("scheduled_at_utc");
            entity.Property(e => e.MaxParticipants).HasColumnName("max_participants");
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
            entity.Property(e => e.WinnerParticipantId).HasColumnName("winner_participant_id");
            entity.Property(e => e.ResultNotes).HasColumnName("result_notes").HasMaxLength(500);
            entity.Property(e => e.CreatedByUserId).HasColumnName("created_by_user_id");
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc");
            if (isNpgsql)
            {
                entity.Property(e => e.ScheduledAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAtUtc).HasColumnType("timestamptz");
            }
            entity.HasOne(e => e.Game).WithMany().HasForeignKey(e => e.GameId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.CreatedByUser).WithMany().HasForeignKey(e => e.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TournamentParticipant>(entity =>
        {
            entity.ToTable("tournament_participants");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.TournamentId).HasColumnName("tournament_id");
            entity.Property(e => e.CustomerId).HasColumnName("customer_id");
            entity.Property(e => e.ParticipantName).HasColumnName("participant_name").HasMaxLength(120).IsRequired();
            entity.Property(e => e.Placement).HasColumnName("placement");
            entity.Property(e => e.ScoreNotes).HasColumnName("score_notes").HasMaxLength(250);
            entity.Property(e => e.RegisteredAtUtc).HasColumnName("registered_at_utc");
            if (isNpgsql) entity.Property(e => e.RegisteredAtUtc).HasColumnType("timestamptz");
            entity.HasOne(e => e.Tournament).WithMany(t => t.Participants).HasForeignKey(e => e.TournamentId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Customer).WithMany().HasForeignKey(e => e.CustomerId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<SessionTransfer>(entity =>
        {
            entity.ToTable("session_transfers");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.SessionId).HasColumnName("session_id");
            entity.Property(e => e.FromDeviceId).HasColumnName("from_device_id");
            entity.Property(e => e.ToDeviceId).HasColumnName("to_device_id");
            entity.Property(e => e.TransferredByUserId).HasColumnName("transferred_by_user_id");
            entity.Property(e => e.Reason).HasColumnName("reason").HasMaxLength(300);
            entity.Property(e => e.TransferredAtUtc).HasColumnName("transferred_at_utc");
            if (isNpgsql) entity.Property(e => e.TransferredAtUtc).HasColumnType("timestamptz");
            entity.HasOne(e => e.Session).WithMany().HasForeignKey(e => e.SessionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.FromDevice).WithMany().HasForeignKey(e => e.FromDeviceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.ToDevice).WithMany().HasForeignKey(e => e.ToDeviceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.TransferredByUser).WithMany().HasForeignKey(e => e.TransferredByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PlayerMessage>(entity =>
        {
            entity.ToTable("player_messages");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property(e => e.SessionId).HasColumnName("session_id");
            entity.Property(e => e.MessageText).HasColumnName("message_text").HasMaxLength(500).IsRequired();
            entity.Property(e => e.DeliveryStatus).HasColumnName("delivery_status").HasMaxLength(20).IsRequired();
            entity.Property(e => e.FailureReason).HasColumnName("failure_reason").HasMaxLength(300);
            entity.Property(e => e.SentByUserId).HasColumnName("sent_by_user_id");
            entity.Property(e => e.SentAtUtc).HasColumnName("sent_at_utc");
            if (isNpgsql) entity.Property(e => e.SentAtUtc).HasColumnType("timestamptz");
            entity.HasOne(e => e.Device).WithMany().HasForeignKey(e => e.DeviceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Session).WithMany().HasForeignKey(e => e.SessionId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.SentByUser).WithMany().HasForeignKey(e => e.SentByUserId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
