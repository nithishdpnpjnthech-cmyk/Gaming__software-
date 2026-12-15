using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Data;

public static class CustomerPortalModelBuilderExtensions
{
    public static void ConfigureCustomerPortal(this ModelBuilder modelBuilder, bool isNpgsql)
    {
        modelBuilder.Entity<CustomerAccount>(entity =>
        {
            entity.ToTable("customer_accounts");
            entity.HasKey(e => e.CustomerId);
            entity.Property(e => e.CustomerId).HasColumnName("customer_id");
            entity.Property(e => e.Username).HasColumnName("username").HasMaxLength(32).IsRequired();
            entity.Property(e => e.UsernameNormalized).HasColumnName("username_normalized").HasMaxLength(32).IsRequired();
            entity.HasIndex(e => e.UsernameNormalized).IsUnique().HasDatabaseName("ux_customer_accounts_username");
            entity.Property(e => e.MobileE164).HasColumnName("mobile_e164").HasMaxLength(16).IsRequired();
            entity.HasIndex(e => e.MobileE164).IsUnique().HasDatabaseName("ux_customer_accounts_mobile");
            entity.Property(e => e.PasswordHash).HasColumnName("password_hash").HasMaxLength(100).IsRequired();
            entity.Property(e => e.MobileVerifiedAtUtc).HasColumnName("mobile_verified_at_utc");
            entity.Property(e => e.TermsVersion).HasColumnName("terms_version").HasMaxLength(20).IsRequired();
            entity.Property(e => e.TermsAcceptedAtUtc).HasColumnName("terms_accepted_at_utc");
            entity.Property(e => e.FailedLoginCount).HasColumnName("failed_login_count");
            entity.Property(e => e.LockedUntilUtc).HasColumnName("locked_until_utc");
            entity.Property(e => e.PasswordChangedAtUtc).HasColumnName("password_changed_at_utc");
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc");
            if (isNpgsql)
            {
                foreach (var p in new[] { nameof(CustomerAccount.MobileVerifiedAtUtc), nameof(CustomerAccount.TermsAcceptedAtUtc), nameof(CustomerAccount.LockedUntilUtc),
                             nameof(CustomerAccount.PasswordChangedAtUtc), nameof(CustomerAccount.CreatedAtUtc), nameof(CustomerAccount.UpdatedAtUtc) })
                    entity.Property(p).HasColumnType("timestamptz");
            }
            entity.HasOne(e => e.Customer).WithOne().HasForeignKey<CustomerAccount>(e => e.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CustomerOtpChallenge>(entity =>
        {
            entity.ToTable("customer_otp_challenges", t => t.HasCheckConstraint("ck_customer_otp_purpose", "purpose IN ('REGISTER','LOGIN','RECOVERY')"));
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Purpose).HasColumnName("purpose").HasMaxLength(16).IsRequired();
            entity.Property(e => e.CustomerId).HasColumnName("customer_id");
            entity.Property(e => e.MobileE164).HasColumnName("mobile_e164").HasMaxLength(16).IsRequired();
            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property(e => e.CodeHash).HasColumnName("code_hash").HasMaxLength(64).IsRequired();
            entity.Property(e => e.RegistrationPayload).HasColumnName("registration_payload");
            if (isNpgsql) entity.Property(e => e.RegistrationPayload).HasColumnType("jsonb");
            entity.Property(e => e.Attempts).HasColumnName("attempts");
            entity.Property(e => e.MaxAttempts).HasColumnName("max_attempts");
            entity.Property(e => e.SendCount).HasColumnName("send_count");
            entity.Property(e => e.IsDecoy).HasColumnName("is_decoy");
            entity.Property(e => e.LastSentAtUtc).HasColumnName("last_sent_at_utc");
            entity.Property(e => e.ExpiresAtUtc).HasColumnName("expires_at_utc");
            entity.Property(e => e.ConsumedAtUtc).HasColumnName("consumed_at_utc");
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            if (isNpgsql)
            {
                foreach (var p in new[] { nameof(CustomerOtpChallenge.LastSentAtUtc), nameof(CustomerOtpChallenge.ExpiresAtUtc),
                             nameof(CustomerOtpChallenge.ConsumedAtUtc), nameof(CustomerOtpChallenge.CreatedAtUtc) })
                    entity.Property(p).HasColumnType("timestamptz");
            }
            entity.HasIndex(e => new { e.MobileE164, e.CreatedAtUtc }).HasDatabaseName("ix_customer_otp_mobile_created");
            entity.HasIndex(e => new { e.DeviceId, e.CreatedAtUtc }).HasDatabaseName("ix_customer_otp_device_created");
            entity.HasOne(e => e.Customer).WithMany().HasForeignKey(e => e.CustomerId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Device).WithMany().HasForeignKey(e => e.DeviceId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<CustomerPortalSession>(entity =>
        {
            entity.ToTable("customer_portal_sessions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.CustomerId).HasColumnName("customer_id");
            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property(e => e.TokenHash).HasColumnName("token_hash").HasMaxLength(64).IsRequired();
            entity.HasIndex(e => e.TokenHash).IsUnique().HasDatabaseName("ux_customer_portal_sessions_token");
            entity.HasIndex(e => e.DeviceId).HasDatabaseName("ix_customer_portal_sessions_device");
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.ExpiresAtUtc).HasColumnName("expires_at_utc");
            entity.Property(e => e.RevokedAtUtc).HasColumnName("revoked_at_utc");
            entity.Property(e => e.LastUsedAtUtc).HasColumnName("last_used_at_utc");
            if (isNpgsql)
            {
                foreach (var p in new[] { nameof(CustomerPortalSession.CreatedAtUtc), nameof(CustomerPortalSession.ExpiresAtUtc),
                             nameof(CustomerPortalSession.RevokedAtUtc), nameof(CustomerPortalSession.LastUsedAtUtc) })
                    entity.Property(p).HasColumnType("timestamptz");
            }
            entity.HasOne(e => e.Customer).WithMany().HasForeignKey(e => e.CustomerId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Device).WithMany().HasForeignKey(e => e.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SessionActivation>(entity =>
        {
            entity.ToTable("session_activations", t => t.HasCheckConstraint("ck_session_activations_status", "status IN ('PENDING_UNLOCK','ACTIVE','REFUNDED','REVIEW','SUPERSEDED')"));
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.SessionId).HasColumnName("session_id");
            entity.HasIndex(e => e.SessionId).IsUnique().HasDatabaseName("ux_session_activations_session");
            entity.Property(e => e.CustomerId).HasColumnName("customer_id");
            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property(e => e.InvoiceId).HasColumnName("invoice_id");
            entity.Property(e => e.Amount).HasColumnName("amount").HasPrecision(10, 2);
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
            entity.HasIndex(e => e.Status).HasDatabaseName("ix_session_activations_status");
            entity.Property(e => e.UnlockCommandId).HasColumnName("unlock_command_id");
            entity.Property(e => e.Attempts).HasColumnName("attempts");
            entity.Property(e => e.Detail).HasColumnName("detail").HasMaxLength(400);
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.DeadlineUtc).HasColumnName("deadline_utc");
            entity.Property(e => e.ResolvedAtUtc).HasColumnName("resolved_at_utc");
            if (isNpgsql)
            {
                foreach (var p in new[] { nameof(SessionActivation.CreatedAtUtc), nameof(SessionActivation.DeadlineUtc), nameof(SessionActivation.ResolvedAtUtc) })
                    entity.Property(p).HasColumnType("timestamptz");
            }
            entity.HasOne(e => e.Session).WithMany().HasForeignKey(e => e.SessionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Customer>().WithMany().HasForeignKey(e => e.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Device>().WithMany().HasForeignKey(e => e.DeviceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<SessionInvoice>().WithMany().HasForeignKey(e => e.InvoiceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<DeviceCommand>().WithMany().HasForeignKey(e => e.UnlockCommandId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<CustomerExtensionOrder>(entity =>
        {
            entity.ToTable("customer_extension_orders");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(120).IsRequired();
            entity.HasIndex(e => e.IdempotencyKey).IsUnique().HasDatabaseName("ux_customer_extension_orders_key");
            entity.Property(e => e.CustomerId).HasColumnName("customer_id");
            entity.Property(e => e.SessionId).HasColumnName("session_id");
            entity.Property(e => e.ExtensionRequestId).HasColumnName("extension_request_id");
            entity.HasIndex(e => e.ExtensionRequestId).IsUnique().HasDatabaseName("ux_customer_extension_orders_request");
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            if (isNpgsql) entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
            entity.HasOne(e => e.Customer).WithMany().HasForeignKey(e => e.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Session).WithMany().HasForeignKey(e => e.SessionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.ExtensionRequest).WithMany().HasForeignKey(e => e.ExtensionRequestId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DeviceEnrollmentCode>(entity =>
        {
            entity.ToTable("device_enrollment_codes", t => t.HasCheckConstraint("ck_device_enrollment_uses", "max_uses BETWEEN 1 AND 50 AND use_count BETWEEN 0 AND max_uses"));
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.CodeHash).HasColumnName("code_hash").HasMaxLength(64).IsRequired();
            entity.HasIndex(e => e.CodeHash).IsUnique().HasDatabaseName("ux_device_enrollment_codes_hash");
            entity.Property(e => e.StationName).HasColumnName("station_name").HasMaxLength(100);
            entity.Property(e => e.CreatedByUserId).HasColumnName("created_by_user_id");
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.ExpiresAtUtc).HasColumnName("expires_at_utc");
            entity.Property(e => e.MaxUses).HasColumnName("max_uses");
            entity.Property(e => e.UseCount).HasColumnName("use_count").IsConcurrencyToken();
            entity.Property(e => e.RevokedAtUtc).HasColumnName("revoked_at_utc");
            entity.Property(e => e.RevokedByUserId).HasColumnName("revoked_by_user_id");
            entity.Property(e => e.LastUsedAtUtc).HasColumnName("last_used_at_utc");
            entity.Property(e => e.LastUsedDeviceId).HasColumnName("last_used_device_id");
            if (isNpgsql)
            {
                foreach (var p in new[] { nameof(DeviceEnrollmentCode.CreatedAtUtc), nameof(DeviceEnrollmentCode.ExpiresAtUtc),
                             nameof(DeviceEnrollmentCode.RevokedAtUtc), nameof(DeviceEnrollmentCode.LastUsedAtUtc) })
                    entity.Property(p).HasColumnType("timestamptz");
            }
            entity.HasOne(e => e.CreatedByUser).WithMany().HasForeignKey(e => e.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.LastUsedDevice).WithMany().HasForeignKey(e => e.LastUsedDeviceId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<User>().WithMany().HasForeignKey(e => e.RevokedByUserId).OnDelete(DeleteBehavior.SetNull);
        });
    }
}
