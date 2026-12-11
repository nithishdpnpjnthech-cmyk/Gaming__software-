using System;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;

namespace GamingCafe.Api.Data;

public partial class GamingCafeDbContext : DbContext
{
    private readonly OperationalPolicy? _operationalPolicy;

    public GamingCafeDbContext(DbContextOptions<GamingCafeDbContext> options, OperationalPolicy? operationalPolicy = null) : base(options)
    {
        _operationalPolicy = operationalPolicy;
    }

    internal Guid[]? AuthorizedBranchIds { get; set; }
    internal bool CanReadAdminNotifications { get; set; } = true;
    private Guid[] BranchFilterIds => AuthorizedBranchIds ?? [];
    private bool IsBranchRestricted => AuthorizedBranchIds != null;
    private static bool CanReadBranchSet(Guid[]? branches, Guid[] allowed) =>
        branches is { Length: > 0 } && branches.All(allowed.Contains);
    public DbSet<UserBranchAssignment> UserBranchAssignments => Set<UserBranchAssignment>();

    public DbSet<SessionFinalInvoice> SessionFinalInvoices => Set<SessionFinalInvoice>();
    public DbSet<SessionFinalInvoiceLine> SessionFinalInvoiceLines => Set<SessionFinalInvoiceLine>();
    public DbSet<PaymentReceipt> PaymentReceipts => Set<PaymentReceipt>();
    public DbSet<PaymentReconciliation> PaymentReconciliations => Set<PaymentReconciliation>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        RejectFinalInvoiceChanges();
        EnforceBranchWrites();
        VerifyBranchReferencesAsync(useAsync: false, CancellationToken.None).GetAwaiter().GetResult();
        CaptureAuditBranchesAsync(useAsync: false, CancellationToken.None).GetAwaiter().GetResult();
        CaptureOutboxBranchesAsync(useAsync: false, CancellationToken.None).GetAwaiter().GetResult();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        RejectFinalInvoiceChanges();
        EnforceBranchWrites();
        await VerifyBranchReferencesAsync(useAsync: true, cancellationToken);
        await CaptureAuditBranchesAsync(useAsync: true, cancellationToken);
        await CaptureOutboxBranchesAsync(useAsync: true, cancellationToken);
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// Finalized invoices and their lines are insert-only (M02). The database triggers enforce this for
    /// every client; this check makes the application fail loudly before it even tries, including on the
    /// in-memory development provider, so a finalized invoice can never be changed silently.
    /// </summary>
    private void RejectFinalInvoiceChanges()
    {
        var changed = ChangeTracker.Entries()
            .FirstOrDefault(e => e.Entity is SessionFinalInvoice or SessionFinalInvoiceLine &&
                                 e.State is EntityState.Modified or EntityState.Deleted);
        if (changed is not null)
            throw new InvalidOperationException(
                $"A finalized invoice is immutable; {changed.Entity.GetType().Name} cannot be {changed.State.ToString().ToLowerInvariant()}.");
    }

    private void EnforceBranchWrites()
    {
        var allowed = AuthorizedBranchIds;

        foreach (var entry in ChangeTracker.Entries().Where(entry => entry.State is
                     EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            if (allowed != null && entry.Entity is PosOrder { CustomerId: null, SessionId: null } &&
                !allowed.Contains(Branch.DefaultBranchId))
                throw new GamingCafe.Api.Authentication.BranchAccessDeniedException();

            if (entry.Metadata.FindProperty("BranchId")?.ClrType != typeof(Guid))
                continue;

            var branch = entry.Property("BranchId");
            var current = (Guid)branch.CurrentValue!;
            if (entry.State == EntityState.Added && current == Guid.Empty &&
                entry.Entity is Device or Customer or GamingSession or SessionRate or SessionPackage)
                branch.CurrentValue = current = Branch.DefaultBranchId;

            if (allowed != null && (!allowed.Contains(current) ||
                (entry.State != EntityState.Added && !allowed.Contains((Guid)branch.OriginalValue!))))
                throw new GamingCafe.Api.Authentication.BranchAccessDeniedException();
        }
    }

    private async Task VerifyBranchReferencesAsync(bool useAsync, CancellationToken ct)
    {
        if (!IsBranchRestricted)
            return;

        var changes = ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified).ToArray();
        await VerifyAsync(["DeviceId", "FromDeviceId", "ToDeviceId"], Devices.Select(d => d.Id));
        await VerifyAsync(["CustomerId"], Customers.Select(c => c.Id));
        await VerifyAsync(["SessionId", "CompletionSessionId", "ConvertedSessionId", "ConsumedBySessionId"],
            GamingSessions.Select(s => s.Id), changes.Where(e => e.State == EntityState.Added)
                .Select(e => e.Entity).OfType<GamingSession>().Select(s => s.Id).ToHashSet());
        await VerifyAsync(["RateId"], SessionRates.Select(r => r.Id));
        await VerifyAsync(["PackageId"], SessionPackages.Select(p => p.Id));
        await VerifyAsync(["StationId"], Stations.Select(s => s.Id));

        async Task VerifyAsync(string[] propertyNames, IQueryable<Guid> readable, HashSet<Guid>? newIds = null)
        {
            var ids = changes.SelectMany(e => e.Properties.Where(p => propertyNames.Contains(p.Metadata.Name) &&
                    (e.State == EntityState.Added || p.IsModified)))
                .Select(p => p.CurrentValue).OfType<Guid>().Where(id => newIds?.Contains(id) != true)
                .Distinct().ToArray();
            if (ids.Length == 0) return;

            var matches = readable.Where(id => ids.Contains(id)).Distinct();
            var count = useAsync ? await matches.CountAsync(ct) : matches.Count();
            if (count != ids.Length)
                throw new GamingCafe.Api.Authentication.BranchAccessDeniedException();
        }
    }

    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<DeviceCredential> DeviceCredentials => Set<DeviceCredential>();
    public DbSet<DeviceStatus> DeviceStatuses => Set<DeviceStatus>();
    public DbSet<DeviceNetworkInterface> DeviceNetworkInterfaces => Set<DeviceNetworkInterface>();
    public DbSet<DeviceHeartbeat> DeviceHeartbeats => Set<DeviceHeartbeat>();
    public DbSet<DeviceConnectionLog> DeviceConnectionLogs => Set<DeviceConnectionLog>();
    public DbSet<AgentLog> AgentLogs => Set<AgentLog>();
    public DbSet<DeviceCommand> DeviceCommands => Set<DeviceCommand>();
    public DbSet<DeviceCommandLog> DeviceCommandLogs => Set<DeviceCommandLog>();
    public DbSet<SecurityEvent> SecurityEvents => Set<SecurityEvent>();

    // Business Entities
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<SessionRate> SessionRates => Set<SessionRate>();
    public DbSet<SessionPackage> SessionPackages => Set<SessionPackage>();
    public DbSet<Station> Stations => Set<Station>();
    public DbSet<GamingSession> GamingSessions => Set<GamingSession>();
    public DbSet<SessionExtensionRequest> SessionExtensionRequests => Set<SessionExtensionRequest>();
    public DbSet<SessionInvoice> SessionInvoices => Set<SessionInvoice>();
    public DbSet<SessionPayment> SessionPayments => Set<SessionPayment>();
    public DbSet<SessionTransaction> SessionTransactions => Set<SessionTransaction>();
    public DbSet<SessionEvent> SessionEvents => Set<SessionEvent>();
    public DbSet<NotificationOutbox> NotificationOutbox => Set<NotificationOutbox>();
    public DbSet<UserNotification> UserNotifications => Set<UserNotification>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<CustomerWallet> CustomerWallets => Set<CustomerWallet>();
    public DbSet<WalletTransaction> WalletTransactions => Set<WalletTransaction>();
    public DbSet<PricingQuote> PricingQuotes => Set<PricingQuote>();
    public DbSet<CashDrawerShift> CashDrawerShifts => Set<CashDrawerShift>();
    public DbSet<CashDrawerMovement> CashDrawerMovements => Set<CashDrawerMovement>();
    public DbSet<ExpenseCategory> ExpenseCategories => Set<ExpenseCategory>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<Offer> Offers => Set<Offer>();
    public DbSet<OfferApplication> OfferApplications => Set<OfferApplication>();
    public DbSet<PosCategory> PosCategories => Set<PosCategory>();
    public DbSet<PosProduct> PosProducts => Set<PosProduct>();
    public DbSet<PosOrder> PosOrders => Set<PosOrder>();
    public DbSet<PosOrderItem> PosOrderItems => Set<PosOrderItem>();
    public DbSet<PosStockMovement> PosStockMovements => Set<PosStockMovement>();
    public DbSet<StationBooking> StationBookings => Set<StationBooking>();
    public DbSet<Game> Games => Set<Game>();
    public DbSet<GameDevice> GameDevices => Set<GameDevice>();
    public DbSet<Tournament> Tournaments => Set<Tournament>();
    public DbSet<TournamentParticipant> TournamentParticipants => Set<TournamentParticipant>();
    public DbSet<SessionTransfer> SessionTransfers => Set<SessionTransfer>();
    public DbSet<PlayerMessage> PlayerMessages => Set<PlayerMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ConfigureK01();
        modelBuilder.Entity<DeviceTelemetry>().HasQueryFilter(e => !IsBranchRestricted || Devices.Any(d => d.Id == e.DeviceId));
        modelBuilder.Entity<PcLayout>().HasQueryFilter(e => !IsBranchRestricted ||
            !Set<PcStation>().Any(s => s.LayoutId == e.Id && s.DeviceId.HasValue && !Devices.Any(d => d.Id == s.DeviceId)));
        modelBuilder.Entity<SessionInvoiceFinalization>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (GamingSessions.Any(s => s.Id == e.SessionId)));
            entity.ToTable("session_invoice_finalizations");
            entity.HasKey(row => row.Id);
            entity.HasIndex(row => row.SessionId).IsUnique().HasDatabaseName("uq_session_invoice_finalizations_session");
            entity.HasOne<GamingSession>().WithMany().HasForeignKey(row => row.SessionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<SessionEvent>().WithMany().HasForeignKey(row => row.SessionEventId).OnDelete(DeleteBehavior.Restrict);
            entity.Property(row => row.Id).HasColumnName("id");
            entity.Property(row => row.SessionId).HasColumnName("session_id");
            entity.Property(row => row.SessionEventId).HasColumnName("session_event_id");
            entity.Property(row => row.TerminalStatus).HasColumnName("terminal_status").HasMaxLength(30);
            entity.Property(row => row.Reason).HasColumnName("reason");
            entity.Property(row => row.CompletedAtUtc).HasColumnName("completed_at_utc");
            entity.Property(row => row.FinalizedAtUtc).HasColumnName("finalized_at_utc");
            entity.Property(row => row.BillingPolicy).HasColumnName("billing_policy").HasMaxLength(64);
            entity.Property(row => row.InvoiceIds).HasColumnName("invoice_ids");
            entity.Property(row => row.ActorUserId).HasColumnName("actor_user_id");
            entity.Property(row => row.CorrelationId).HasColumnName("correlation_id");
        });
        modelBuilder.Entity<SessionFinalInvoice>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (GamingSessions.Any(s => s.Id == e.SessionId)));
            entity.ToTable("session_final_invoices");
            entity.HasKey(row => row.Id);
            entity.HasIndex(row => row.SessionId).IsUnique().HasDatabaseName("uq_session_final_invoices_session");
            entity.HasIndex(row => row.FinalizationId).IsUnique().HasDatabaseName("uq_session_final_invoices_finalization");
            entity.HasIndex(row => row.FinalInvoiceNumber).IsUnique().HasDatabaseName("uq_session_final_invoices_number");
            entity.HasOne<GamingSession>().WithMany().HasForeignKey(row => row.SessionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<SessionInvoiceFinalization>().WithMany().HasForeignKey(row => row.FinalizationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(row => row.Lines).WithOne().HasForeignKey(line => line.FinalInvoiceId).OnDelete(DeleteBehavior.Restrict);
            entity.Property(row => row.Id).HasColumnName("id");
            entity.Property(row => row.SessionId).HasColumnName("session_id");
            entity.Property(row => row.FinalizationId).HasColumnName("finalization_id");
            entity.Property(row => row.FinalInvoiceNumber).HasColumnName("final_invoice_number").HasMaxLength(40);
            entity.Property(row => row.Currency).HasColumnName("currency").HasMaxLength(3);
            entity.Property(row => row.BillingPolicy).HasColumnName("billing_policy").HasMaxLength(64);
            entity.Property(row => row.TaxMethod).HasColumnName("tax_method").HasMaxLength(20);
            entity.Property(row => row.Subtotal).HasColumnName("subtotal").HasPrecision(12, 2);
            entity.Property(row => row.DiscountAmount).HasColumnName("discount_amount").HasPrecision(12, 2);
            entity.Property(row => row.TaxAmount).HasColumnName("tax_amount").HasPrecision(12, 2);
            entity.Property(row => row.TotalAmount).HasColumnName("total_amount").HasPrecision(12, 2);
            entity.Property(row => row.LineCount).HasColumnName("line_count");
            entity.Property(row => row.SessionCompletedAtUtc).HasColumnName("session_completed_at_utc");
            entity.Property(row => row.FinalizedAtUtc).HasColumnName("finalized_at_utc");
            entity.Property(row => row.FinalizedByUserId).HasColumnName("finalized_by_user_id");
            entity.Property(row => row.FinalizationSource).HasColumnName("finalization_source").HasMaxLength(32);
        });
        modelBuilder.Entity<SessionFinalInvoiceLine>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || SessionFinalInvoices.Any(i => i.Id == e.FinalInvoiceId));
            entity.ToTable("session_final_invoice_lines");
            entity.HasKey(row => row.Id);
            entity.HasIndex(row => new { row.FinalInvoiceId, row.LineNumber }).IsUnique().HasDatabaseName("uq_session_final_invoice_lines_number");
            entity.HasIndex(row => row.SourceInvoiceId).IsUnique().HasDatabaseName("uq_session_final_invoice_lines_source");
            entity.HasOne<SessionInvoice>().WithMany().HasForeignKey(row => row.SourceInvoiceId).OnDelete(DeleteBehavior.Restrict);
            entity.Property(row => row.Id).HasColumnName("id");
            entity.Property(row => row.FinalInvoiceId).HasColumnName("final_invoice_id");
            entity.Property(row => row.LineNumber).HasColumnName("line_number");
            entity.Property(row => row.SourceInvoiceId).HasColumnName("source_invoice_id");
            entity.Property(row => row.SourceInvoiceNumber).HasColumnName("source_invoice_number").HasMaxLength(100);
            entity.Property(row => row.LineType).HasColumnName("line_type").HasMaxLength(20);
            entity.Property(row => row.Description).HasColumnName("description").HasMaxLength(200);
            entity.Property(row => row.Quantity).HasColumnName("quantity").HasPrecision(10, 2);
            entity.Property(row => row.UnitPrice).HasColumnName("unit_price").HasPrecision(12, 2);
            entity.Property(row => row.LineSubtotal).HasColumnName("line_subtotal").HasPrecision(12, 2);
            entity.Property(row => row.DiscountAmount).HasColumnName("discount_amount").HasPrecision(12, 2);
            entity.Property(row => row.LineTotal).HasColumnName("line_total").HasPrecision(12, 2);
            entity.Property(row => row.TaxMethod).HasColumnName("tax_method").HasMaxLength(20);
            entity.Property(row => row.TaxPercentage).HasColumnName("tax_percentage").HasPrecision(5, 2);
            entity.Property(row => row.TaxAmount).HasColumnName("tax_amount").HasPrecision(12, 2);
        });
        modelBuilder.Entity<SessionOperation>(entity =>
        {
            entity.ToTable("session_operations");
            entity.HasKey(row => new { row.CallerId, row.Operation, row.Key }).HasName("pk_session_operations");
            entity.Property(row => row.CallerId).HasColumnName("caller_id");
            entity.Property(row => row.Operation).HasColumnName("operation").HasMaxLength(16);
            entity.Property(row => row.Key).HasColumnName("idempotency_key").HasMaxLength(128);
            entity.Property(row => row.Fingerprint).HasColumnName("request_fingerprint").HasMaxLength(64);
            entity.Property(row => row.StatusCode).HasColumnName("status_code");
            entity.Property(row => row.ResponseBody).HasColumnName("response_body");
            entity.Property(row => row.CreatedAtUtc).HasColumnName("created_at_utc");
        });

        bool isNpgsql = Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;
        modelBuilder.ConfigureBusinessModules(isNpgsql);
        modelBuilder.Entity<StationBooking>().HasQueryFilter(e => !IsBranchRestricted ||
            (Devices.Any(d => d.Id == e.DeviceId) && Customers.Any(c => c.Id == e.CustomerId)));
        modelBuilder.Entity<GameDevice>().HasQueryFilter(e => !IsBranchRestricted || Devices.Any(d => d.Id == e.DeviceId));
        modelBuilder.Entity<PlayerMessage>().HasQueryFilter(e => !IsBranchRestricted ||
            (Devices.Any(d => d.Id == e.DeviceId) && (!e.SessionId.HasValue || GamingSessions.Any(s => s.Id == e.SessionId))));
        modelBuilder.Entity<SessionTransfer>().HasQueryFilter(e => !IsBranchRestricted ||
            (Devices.Any(d => d.Id == e.FromDeviceId) && Devices.Any(d => d.Id == e.ToDeviceId) &&
             GamingSessions.Any(s => s.Id == e.SessionId)));
        modelBuilder.Entity<PosOrder>().HasQueryFilter(e => !IsBranchRestricted ||
            ((e.CustomerId.HasValue || e.SessionId.HasValue || BranchFilterIds.Contains(Branch.DefaultBranchId)) &&
             (!e.CustomerId.HasValue || Customers.Any(c => c.Id == e.CustomerId)) &&
             (!e.SessionId.HasValue || GamingSessions.Any(s => s.Id == e.SessionId))));
        modelBuilder.Entity<PosOrderItem>().HasQueryFilter(e => !IsBranchRestricted || PosOrders.Any(o => o.Id == e.OrderId));
        modelBuilder.Entity<OfferApplication>().HasQueryFilter(e => !IsBranchRestricted || SessionInvoices.Any(i => i.Id == e.InvoiceId));
        modelBuilder.Entity<TournamentParticipant>().HasQueryFilter(e => !IsBranchRestricted ||
            !e.CustomerId.HasValue || Customers.Any(c => c.Id == e.CustomerId));

        var inetConverter = new ValueConverter<string?, IPAddress?>(
            v => string.IsNullOrWhiteSpace(v) ? null : IPAddress.Parse(v),
            v => v == null ? null : v.ToString());

        var macConverter = new ValueConverter<string, PhysicalAddress>(
            v => PhysicalAddress.Parse((v ?? "00:00:00:00:00:00").Replace(":", "-")),
            v => string.Join(":", v.GetAddressBytes().Select(b => b.ToString("X2"))));

        var cidrConverter = new ValueConverter<string?, IPNetwork?>(
            v => string.IsNullOrWhiteSpace(v) ? null : DeviceObservationValidation.ParseRequiredSubnet(v),
            v => v == null ? null : v.ToString());

        // 1. Roles
        modelBuilder.Entity<Role>(entity =>
        {
            entity.ToTable("roles");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Code).HasColumnName("code").HasMaxLength(50).IsRequired();
            entity.HasIndex(e => e.Code).IsUnique();
            entity.Property(e => e.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
            entity.Property(e => e.IsSystemRole).HasColumnName("is_system_role").HasDefaultValue(false);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            if (isNpgsql) entity.Property(e => e.CreatedAt).HasColumnType("timestamptz");
        });

        // 2. Permissions
        modelBuilder.Entity<Permission>(entity =>
        {
            entity.ToTable("permissions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Code).HasColumnName("code").HasMaxLength(100).IsRequired();
            entity.HasIndex(e => e.Code).IsUnique();
            entity.Property(e => e.Module).HasColumnName("module").HasMaxLength(50).IsRequired();
            entity.Property(e => e.Action).HasColumnName("action").HasMaxLength(50).IsRequired();
            entity.Property(e => e.Description).HasColumnName("description");
            entity.HasIndex(e => new { e.Module, e.Action }).IsUnique();
        });

        // 3. Users
        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Username).HasColumnName("username").HasMaxLength(100).IsRequired();
            entity.HasIndex(e => e.Username).IsUnique();
            entity.Property(e => e.Email).HasColumnName("email").HasMaxLength(255);
            entity.HasIndex(e => e.Email).IsUnique();
            entity.Property(e => e.PasswordHash).HasColumnName("password_hash").IsRequired();
            entity.Property(e => e.IsActive).HasColumnName("is_active").HasDefaultValue(true);
            entity.Property(e => e.SecurityRevision).HasColumnName("security_revision").HasDefaultValue(1L);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            if (isNpgsql)
            {
                entity.Property(e => e.CreatedAt).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAt).HasColumnType("timestamptz");
            }
        });

        // 4. User Roles
        modelBuilder.Entity<UserRole>(entity =>
        {
            entity.ToTable("user_roles");
            entity.HasKey(e => new { e.UserId, e.RoleId });
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.RoleId).HasColumnName("role_id");
            entity.Property(e => e.AssignedAt).HasColumnName("assigned_at");
            if (isNpgsql) entity.Property(e => e.AssignedAt).HasColumnType("timestamptz");

            entity.HasOne(e => e.User)
                .WithMany(u => u.UserRoles)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Role)
                .WithMany(r => r.UserRoles)
                .HasForeignKey(e => e.RoleId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(e => e.RoleId).HasDatabaseName("idx_user_roles_role");
        });

        // 5. Role Permissions
        modelBuilder.Entity<RolePermission>(entity =>
        {
            entity.ToTable("role_permissions");
            entity.HasKey(e => new { e.RoleId, e.PermissionId });
            entity.Property(e => e.RoleId).HasColumnName("role_id");
            entity.Property(e => e.PermissionId).HasColumnName("permission_id");

            entity.HasOne(e => e.Role)
                .WithMany(r => r.RolePermissions)
                .HasForeignKey(e => e.RoleId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Permission)
                .WithMany(p => p.RolePermissions)
                .HasForeignKey(e => e.PermissionId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => e.PermissionId).HasDatabaseName("idx_role_permissions_permission");
        });

        // 6. Audit Logs
        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.Property(e => e.BranchIds).HasColumnName("branch_ids");
            if (isNpgsql)
                entity.HasQueryFilter(e => !IsBranchRestricted ||
                    (e.BranchIds.Length > 0 && e.BranchIds.All(id => BranchFilterIds.Contains(id))));
            else
                entity.HasQueryFilter(e => !IsBranchRestricted || CanReadBranchSet(e.BranchIds, BranchFilterIds));
            entity.ToTable("audit_logs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
            if (isNpgsql) entity.Property(e => e.Id).UseIdentityAlwaysColumn();

            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.Action).HasColumnName("action").HasMaxLength(100).IsRequired();
            entity.Property(e => e.TargetType).HasColumnName("target_type").HasMaxLength(50);
            entity.Property(e => e.TargetId).HasColumnName("target_id");
            entity.Property(e => e.Details).HasColumnName("details");
            if (isNpgsql) entity.Property(e => e.Details).HasColumnType("jsonb");
            entity.Property(e => e.OccurredAt).HasColumnName("occurred_at");
            if (isNpgsql) entity.Property(e => e.OccurredAt).HasColumnType("timestamptz");

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasIndex(e => new { e.UserId, e.OccurredAt }).HasDatabaseName("idx_audit_logs_user_time");
        });

        // 7. System Settings
        modelBuilder.Entity<UserBranchAssignment>(entity =>
        {
            entity.ToTable("user_branch_assignments");
            entity.HasKey(e => new { e.UserId, e.BranchId });
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.BranchId).HasColumnName("branch_id");
            entity.HasOne<User>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Branch>().WithMany().HasForeignKey(e => e.BranchId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SystemSetting>(entity =>
        {
            entity.ToTable("system_settings");
            entity.HasKey(e => e.SettingKey);
            entity.Property(e => e.SettingKey).HasColumnName("setting_key").HasMaxLength(100);
            entity.Property(e => e.SettingValue).HasColumnName("setting_value").IsRequired();
            if (isNpgsql) entity.Property(e => e.SettingValue).HasColumnType("jsonb");
            entity.Property(e => e.UpdatedBy).HasColumnName("updated_by");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            if (isNpgsql) entity.Property(e => e.UpdatedAt).HasColumnType("timestamptz");

            entity.HasOne(e => e.UpdatedByUser)
                .WithMany()
                .HasForeignKey(e => e.UpdatedBy)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // 8. Devices
        modelBuilder.Entity<Device>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (BranchFilterIds.Contains(EF.Property<Guid>(e, "BranchId"))));
            entity.ToTable("devices");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property<Guid>("BranchId").HasColumnName("branch_id").HasDefaultValue(Branch.DefaultBranchId);
            entity.Property(e => e.DeviceCode).HasColumnName("device_code").HasMaxLength(50).IsRequired();
            entity.HasIndex(e => e.DeviceCode).IsUnique();
            entity.Property(e => e.DisplayName).HasColumnName("display_name").HasMaxLength(100).IsRequired();
            entity.Property(e => e.Hostname).HasColumnName("hostname").HasMaxLength(255);
            entity.Property(e => e.HardwareFingerprintHash).HasColumnName("hardware_fingerprint_hash").HasMaxLength(128);
            entity.Property(e => e.AgentVersion).HasColumnName("agent_version").HasMaxLength(30);
            // A competing enrollment change must roll back the device and credential writes together.
            entity.Property(e => e.RegistrationStatus).HasColumnName("registration_status").HasMaxLength(20).HasDefaultValue("PENDING").IsRequired().IsConcurrencyToken();
            entity.Property(e => e.EnrollmentRevision).HasColumnName("enrollment_revision").HasDefaultValue(1).IsConcurrencyToken();
            entity.Property(e => e.ApprovedBy).HasColumnName("approved_by");
            entity.Property(e => e.ApprovedAt).HasColumnName("approved_at");
            entity.Property(e => e.IsMaintenance).HasColumnName("is_maintenance").HasDefaultValue(false);
            entity.Property(e => e.MaintenanceReason).HasColumnName("maintenance_reason");
            entity.Property(e => e.DesiredKioskState).HasColumnName("desired_kiosk_state").HasMaxLength(20).HasDefaultValue("LOCKED");
            entity.Property(e => e.ObservedKioskState).HasColumnName("observed_kiosk_state").HasMaxLength(20).HasDefaultValue("UNKNOWN");
            entity.Property(e => e.KioskStateUpdatedAtUtc).HasColumnName("kiosk_state_updated_at_utc");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            if (isNpgsql)
            {
                entity.Property(e => e.ApprovedAt).HasColumnType("timestamptz");
                entity.Property(e => e.KioskStateUpdatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.CreatedAt).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAt).HasColumnType("timestamptz");
            }

            entity.HasOne(e => e.ApprovedByUser)
                .WithMany()
                .HasForeignKey(e => e.ApprovedBy)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // 9. Device Credentials
        modelBuilder.Entity<DeviceCredential>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (Devices.Any(d => d.Id == e.DeviceId)));
            entity.ToTable("device_credentials");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property(e => e.CertificateThumbprint).HasColumnName("certificate_thumbprint").HasMaxLength(128).IsRequired();
            entity.HasIndex(e => e.CertificateThumbprint).IsUnique();
            entity.Property(e => e.CertificateSerialNumber).HasColumnName("certificate_serial_number").HasMaxLength(128);
            entity.Property(e => e.CertificateSubject).HasColumnName("certificate_subject");
            entity.Property(e => e.CredentialStatus).HasColumnName("credential_status").HasMaxLength(20).HasDefaultValue("PENDING").IsRequired();
            entity.Property(e => e.IssuedAt).HasColumnName("issued_at");
            entity.Property(e => e.ExpiresAt).HasColumnName("expires_at");
            entity.Property(e => e.RevokedAt).HasColumnName("revoked_at");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            if (isNpgsql)
            {
                entity.Property(e => e.IssuedAt).HasColumnType("timestamptz");
                entity.Property(e => e.ExpiresAt).HasColumnType("timestamptz");
                entity.Property(e => e.RevokedAt).HasColumnType("timestamptz");
                entity.Property(e => e.CreatedAt).HasColumnType("timestamptz");
            }

            entity.HasOne(e => e.Device)
                .WithMany(d => d.Credentials)
                .HasForeignKey(e => e.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => e.DeviceId).HasDatabaseName("idx_device_credentials_device");
        });

        // 10. Device Status
        modelBuilder.Entity<DeviceStatus>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (Devices.Any(d => d.Id == e.DeviceId)));
            entity.ToTable("device_status");
            entity.Property(e => e.MaintenanceExpiresAtUtc).HasColumnName("maintenance_expires_at_utc");
            entity.HasKey(e => e.DeviceId);
            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property(e => e.LastSeenAt).HasColumnName("last_seen_at");
            entity.Property(e => e.LastIpAddress).HasColumnName("last_ip_address");
            entity.Property(e => e.ReportedPowerState).HasColumnName("reported_power_state").HasMaxLength(20);
            entity.Property(e => e.LastStatusChangeAt).HasColumnName("last_status_change_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            if (isNpgsql)
            {
                entity.Property(e => e.LastSeenAt).HasColumnType("timestamptz");
                entity.Property(e => e.LastIpAddress).HasColumnType("inet").HasConversion(inetConverter);
                entity.Property(e => e.LastStatusChangeAt).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAt).HasColumnType("timestamptz");
            }

            entity.HasOne(e => e.Device)
                .WithOne(d => d.Status)
                .HasForeignKey<DeviceStatus>(e => e.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // 11. Device Network Interfaces
        modelBuilder.Entity<DeviceNetworkInterface>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (Devices.Any(d => d.Id == e.DeviceId)));
            entity.ToTable("device_network_interfaces");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property(e => e.InterfaceName).HasColumnName("interface_name").HasMaxLength(100);
            entity.Property(e => e.MacAddress).HasColumnName("mac_address").IsRequired();
            entity.Property(e => e.IpAddress).HasColumnName("ip_address");
            entity.Property(e => e.SubnetCidr).HasColumnName("subnet_cidr");
            entity.Property(e => e.IsPrimary).HasColumnName("is_primary").HasDefaultValue(false);
            entity.Property(e => e.WolEnabled).HasColumnName("wol_enabled").HasDefaultValue(false);
            entity.Property(e => e.WolSupported).HasColumnName("wol_supported");
            entity.Property(e => e.LastReportedAt).HasColumnName("last_reported_at");
            if (isNpgsql)
            {
                entity.Property(e => e.MacAddress).HasColumnType("macaddr").HasConversion(macConverter);
                entity.Property(e => e.IpAddress).HasColumnType("inet").HasConversion(inetConverter);
                entity.Property(e => e.SubnetCidr).HasColumnType("cidr").HasConversion(cidrConverter);
                entity.Property(e => e.LastReportedAt).HasColumnType("timestamptz");
            }

            entity.HasOne(e => e.Device)
                .WithMany(d => d.NetworkInterfaces)
                .HasForeignKey(e => e.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.DeviceId, e.MacAddress }).IsUnique();
        });

        // 12. Device Heartbeats
        modelBuilder.Entity<DeviceHeartbeat>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (Devices.Any(d => d.Id == e.DeviceId)));
            entity.ToTable("device_heartbeats");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
            if (isNpgsql) entity.Property(e => e.Id).UseIdentityAlwaysColumn();

            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property(e => e.ReceivedAt).HasColumnName("received_at");
            entity.Property(e => e.AgentVersion).HasColumnName("agent_version").HasMaxLength(30);
            entity.Property(e => e.SourceIp).HasColumnName("source_ip");
            if (isNpgsql)
            {
                entity.Property(e => e.ReceivedAt).HasColumnType("timestamptz");
                entity.Property(e => e.SourceIp).HasColumnType("inet").HasConversion(inetConverter);
            }

            entity.HasOne(e => e.Device)
                .WithMany(d => d.Heartbeats)
                .HasForeignKey(e => e.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.DeviceId, e.ReceivedAt }).HasDatabaseName("idx_device_heartbeats_device_time");
        });

        // 13. Device Connection Logs
        modelBuilder.Entity<DeviceConnectionLog>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (Devices.Any(d => d.Id == e.DeviceId)));
            entity.ToTable("device_connection_logs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
            if (isNpgsql) entity.Property(e => e.Id).UseIdentityAlwaysColumn();

            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property(e => e.EventType).HasColumnName("event_type").HasMaxLength(30).IsRequired();
            entity.Property(e => e.EventTime).HasColumnName("event_time");
            entity.Property(e => e.Details).HasColumnName("details");
            if (isNpgsql) entity.Property(e => e.EventTime).HasColumnType("timestamptz");

            entity.HasOne(e => e.Device)
                .WithMany(d => d.ConnectionLogs)
                .HasForeignKey(e => e.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.DeviceId, e.EventTime }).HasDatabaseName("idx_device_connections_device_time");
        });

        // 14. Agent Logs
        modelBuilder.Entity<AgentLog>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (Devices.Any(d => d.Id == e.DeviceId)));
            entity.ToTable("agent_logs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
            if (isNpgsql) entity.Property(e => e.Id).UseIdentityAlwaysColumn();

            entity.Property(e => e.EventId).HasColumnName("event_id").IsRequired();
            entity.HasIndex(e => e.EventId).IsUnique();
            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property(e => e.LogLevel).HasColumnName("log_level").HasMaxLength(20).IsRequired();
            entity.Property(e => e.EventType).HasColumnName("event_type").HasMaxLength(50).IsRequired();
            entity.Property(e => e.Message).HasColumnName("message").IsRequired();
            entity.Property(e => e.ExceptionDetails).HasColumnName("exception_details");
            entity.Property(e => e.CorrelationId).HasColumnName("correlation_id");
            entity.Property(e => e.OccurredAt).HasColumnName("occurred_at");
            entity.Property(e => e.ReceivedAt).HasColumnName("received_at");
            if (isNpgsql)
            {
                entity.Property(e => e.OccurredAt).HasColumnType("timestamptz");
                entity.Property(e => e.ReceivedAt).HasColumnType("timestamptz");
            }

            entity.HasOne(e => e.Device)
                .WithMany(d => d.AgentLogs)
                .HasForeignKey(e => e.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.DeviceId, e.OccurredAt }).HasDatabaseName("idx_agent_logs_device_time");
        });

        // 15. Device Commands
        modelBuilder.Entity<DeviceCommand>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (Devices.Any(d => d.Id == e.DeviceId)));
            entity.ToTable("device_commands");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property(e => e.RequestedBy).HasColumnName("requested_by");
            entity.Property(e => e.CommandType).HasColumnName("command_type").HasMaxLength(30).IsRequired();
            entity.Property(e => e.CommandStatus).HasColumnName("command_status").HasMaxLength(30).HasDefaultValue("PENDING").IsRequired().IsConcurrencyToken();
            entity.Property(e => e.Reason).HasColumnName("reason");
            entity.Property(e => e.RequestedAt).HasColumnName("requested_at");
            entity.Property(e => e.ExpiresAt).HasColumnName("expires_at");
            entity.Property(e => e.DispatchedAt).HasColumnName("dispatched_at");
            entity.Property(e => e.CompletedAt).HasColumnName("completed_at");
            entity.Property(e => e.ErrorMessage).HasColumnName("error_message");
            entity.Property(e => e.ResultPayload).HasColumnName("result_payload").HasColumnType("jsonb");
            entity.Property(e => e.CompletionSessionId).HasColumnName("completion_session_id");
            entity.Property(e => e.CompletionDeviceRevision).HasColumnName("completion_device_revision");
            entity.Property(e => e.CompletionDispatchAttempts).HasColumnName("completion_dispatch_attempts").IsConcurrencyToken();
            entity.Property(e => e.CompletionNextAttemptUtc).HasColumnName("completion_next_attempt_utc");
            entity.HasOne<GamingSession>().WithMany().HasForeignKey(e => e.CompletionSessionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => e.CompletionSessionId).IsUnique().HasDatabaseName("uq_device_commands_completion_session");
            if (isNpgsql)
            {
                entity.Property(e => e.RequestedAt).HasColumnType("timestamptz");
                entity.Property(e => e.ExpiresAt).HasColumnType("timestamptz");
                entity.Property(e => e.DispatchedAt).HasColumnType("timestamptz");
                entity.Property(e => e.CompletedAt).HasColumnType("timestamptz");
            }

            entity.HasOne(e => e.Device)
                .WithMany(d => d.Commands)
                .HasForeignKey(e => e.DeviceId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.RequestedByUser)
                .WithMany()
                .HasForeignKey(e => e.RequestedBy)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(e => new { e.DeviceId, e.CommandStatus, e.RequestedAt }).HasDatabaseName("idx_device_commands_device_status");
        });

        // 16. Device Command Logs
        modelBuilder.Entity<DeviceCommandLog>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (DeviceCommands.Any(c => c.Id == e.CommandId)));
            entity.ToTable("device_command_logs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
            if (isNpgsql) entity.Property(e => e.Id).UseIdentityAlwaysColumn();

            entity.Property(e => e.CommandId).HasColumnName("command_id");
            entity.Property(e => e.EventType).HasColumnName("event_type").HasMaxLength(30).IsRequired();
            entity.Property(e => e.Details).HasColumnName("details");
            entity.Property(e => e.EventTime).HasColumnName("event_time");
            if (isNpgsql) entity.Property(e => e.EventTime).HasColumnType("timestamptz");

            entity.HasOne(e => e.Command)
                .WithMany(c => c.CommandLogs)
                .HasForeignKey(e => e.CommandId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.CommandId, e.EventTime }).HasDatabaseName("idx_device_command_logs_command_time");
        });

        // 17. Security Events
        modelBuilder.Entity<SecurityEvent>(entity =>
        {
            entity.Property(e => e.BranchIds).HasColumnName("branch_ids");
            if (isNpgsql)
                entity.HasQueryFilter(e => !IsBranchRestricted ||
                    (e.BranchIds.Length > 0 && e.BranchIds.All(id => BranchFilterIds.Contains(id))));
            else
                entity.HasQueryFilter(e => !IsBranchRestricted || CanReadBranchSet(e.BranchIds, BranchFilterIds));
            entity.ToTable("security_events");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
            if (isNpgsql) entity.Property(e => e.Id).UseIdentityAlwaysColumn();

            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property(e => e.EventType).HasColumnName("event_type").HasMaxLength(60).IsRequired();
            entity.Property(e => e.Outcome).HasColumnName("outcome").HasMaxLength(20).IsRequired();
            entity.Property(e => e.Details).HasColumnName("details");
            entity.Property(e => e.OccurredAt).HasColumnName("occurred_at");
            if (isNpgsql) entity.Property(e => e.OccurredAt).HasColumnType("timestamptz");

            entity.HasOne(e => e.Device)
                .WithMany()
                .HasForeignKey(e => e.DeviceId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasIndex(e => new { e.DeviceId, e.OccurredAt }).HasDatabaseName("idx_security_events_device_time");
        });

        // 18. Session Rates
        modelBuilder.Entity<SessionRate>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (BranchFilterIds.Contains(EF.Property<Guid>(e, "BranchId"))));
            entity.ToTable("session_rates");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property<Guid>("BranchId").HasColumnName("branch_id").HasDefaultValue(Branch.DefaultBranchId);
            entity.Property(e => e.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
            entity.Property(e => e.Description).HasColumnName("description");
            entity.Property(e => e.HourlyRate).HasColumnName("hourly_rate").HasPrecision(10, 2);
            entity.Property(e => e.WeekendRate).HasColumnName("weekend_rate").HasPrecision(10, 2);
            entity.Property(e => e.PeakRate).HasColumnName("peak_rate").HasPrecision(10, 2);
            entity.Property(e => e.PeakStartHour).HasColumnName("peak_start_hour");
            entity.Property(e => e.PeakEndHour).HasColumnName("peak_end_hour");
            entity.Property(e => e.IsActive).HasColumnName("is_active").HasDefaultValue(true);
            entity.Property(e => e.IsDefault).HasColumnName("is_default").HasDefaultValue(false);
            entity.Property(e => e.MinimumCharge).HasColumnName("minimum_charge").HasPrecision(10, 2);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            if (isNpgsql)
            {
                entity.Property(e => e.CreatedAt).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAt).HasColumnType("timestamptz");
            }
        });

        // 19. Session Packages
        modelBuilder.Entity<SessionPackage>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (BranchFilterIds.Contains(EF.Property<Guid>(e, "BranchId"))));
            entity.ToTable("session_packages");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
            entity.Property(e => e.Description).HasColumnName("description");
            entity.Property(e => e.DurationMinutes).HasColumnName("duration_minutes");
            entity.Property<Guid>("BranchId").HasColumnName("branch_id").HasDefaultValue(Branch.DefaultBranchId);
            entity.Property(e => e.Price).HasColumnName("price").HasPrecision(10, 2);
            entity.Property(e => e.IsActive).HasColumnName("is_active").HasDefaultValue(true);
            entity.Property(e => e.SortOrder).HasColumnName("sort_order").HasDefaultValue(0);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            if (isNpgsql)
            {
                entity.Property(e => e.CreatedAt).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAt).HasColumnType("timestamptz");
            }
        });

        modelBuilder.Entity<Station>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (BranchFilterIds.Contains(e.BranchId)));
            entity.ToTable("stations");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.BranchId).HasColumnName("branch_id");
            entity.Property(e => e.Code).HasColumnName("code").HasMaxLength(83);
            entity.Property(e => e.DisplayName).HasColumnName("display_name").HasMaxLength(100);
            entity.Property(e => e.StationType).HasColumnName("station_type").HasMaxLength(32).IsConcurrencyToken();
            entity.Property(e => e.NeedsTypeReview).HasColumnName("needs_type_review").IsConcurrencyToken();
            entity.Property(e => e.IsActive).HasColumnName("is_active");
            entity.Property(e => e.DeviceId).HasColumnName("device_id").IsConcurrencyToken();
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        });

        // 20. Gaming Sessions
        modelBuilder.Entity<GamingSession>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted ||
                (BranchFilterIds.Contains(EF.Property<Guid>(e, "BranchId")) &&
                 Devices.Any(d => d.Id == e.DeviceId) &&
                 (!e.CustomerId.HasValue || Customers.Any(c => c.Id == e.CustomerId)) &&
                 (!e.RateId.HasValue || SessionRates.Any(r => r.Id == e.RateId)) &&
                 (!e.PackageId.HasValue || SessionPackages.Any(p => p.Id == e.PackageId)) &&
                 (!e.StationId.HasValue || Stations.Any(s => s.Id == e.StationId))));
            entity.ToTable("gaming_sessions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property<Guid>("BranchId").HasColumnName("branch_id").HasDefaultValue(Branch.DefaultBranchId);
            entity.Property(e => e.StationId).HasColumnName("station_id").ValueGeneratedOnAdd();
            entity.Property(e => e.CustomerId).HasColumnName("customer_id");
            entity.Property(e => e.CustomerName).HasColumnName("customer_name").HasMaxLength(100).IsRequired();
            entity.Property(e => e.CustomerPhone).HasColumnName("customer_phone").HasMaxLength(20);
            entity.Property(e => e.SessionStatus).HasColumnName("session_status").HasMaxLength(30).IsRequired().IsConcurrencyToken();
            entity.Property(e => e.PricingType).HasColumnName("pricing_type").HasMaxLength(30).IsRequired();
            
            entity.Property(e => e.RateId).HasColumnName("rate_id");
            entity.Property(e => e.AppliedRateName).HasColumnName("applied_rate_name").HasMaxLength(100).IsRequired();
            entity.Property(e => e.AppliedHourlyRate).HasColumnName("applied_hourly_rate").HasPrecision(10, 2);

            entity.Property(e => e.PackageId).HasColumnName("package_id");
            entity.Property(e => e.PackageNameSnapshot).HasColumnName("package_name_snapshot").HasMaxLength(100);
            entity.Property(e => e.PackageDurationMinutesSnapshot).HasColumnName("package_duration_minutes_snapshot");
            entity.Property(e => e.PackagePriceSnapshot).HasColumnName("package_price_snapshot").HasPrecision(10, 2);

            entity.Property(e => e.AllocatedDurationMinutes).HasColumnName("allocated_duration_minutes");
            entity.Property(e => e.ElapsedSeconds).HasColumnName("elapsed_seconds");
            entity.Property(e => e.StartTimeUtc).HasColumnName("start_time_utc");
            entity.Property(e => e.EndTimeUtc).HasColumnName("end_time_utc").IsConcurrencyToken();
            entity.Property(e => e.ActualEndTimeUtc).HasColumnName("actual_end_time_utc");
            entity.Property(e => e.PausedAtUtc).HasColumnName("paused_at_utc");
            entity.Property(e => e.TotalPausedSeconds).HasColumnName("total_paused_seconds");
            entity.Property(e => e.BaseAmount).HasColumnName("base_amount").HasPrecision(10, 2);
            entity.Property(e => e.DiscountAmount).HasColumnName("discount_amount").HasPrecision(10, 2);
            entity.Property(e => e.GstPercentageSnapshot).HasColumnName("gst_percentage_snapshot").HasPrecision(5, 2);
            entity.Property(e => e.TaxAmount).HasColumnName("tax_amount").HasPrecision(10, 2);
            entity.Property(e => e.TotalAmount).HasColumnName("total_amount").HasPrecision(10, 2);
            entity.Property(e => e.TaxMethodSnapshot).HasColumnName("tax_method_snapshot").HasMaxLength(20);
            entity.Property(e => e.RateTypeSnapshot).HasColumnName("rate_type_snapshot").HasMaxLength(20);
            entity.Property(e => e.RoundingRuleSnapshot).HasColumnName("rounding_rule_snapshot").HasMaxLength(40);
            entity.Property(e => e.MinimumChargeSnapshot).HasColumnName("minimum_charge_snapshot").HasPrecision(10, 2);
            entity.Property(e => e.ExtensionHourlyRateSnapshot).HasColumnName("extension_hourly_rate_snapshot").HasPrecision(10, 2);
            entity.Property(e => e.CustomerTypeSnapshot).HasColumnName("customer_type_snapshot").HasMaxLength(20);
            entity.Property(e => e.PricingCalculatedAtUtc).HasColumnName("pricing_calculated_at_utc");
            entity.Property(e => e.QuoteId).HasColumnName("quote_id");
            entity.Property(e => e.PaymentStatus).HasColumnName("payment_status").HasMaxLength(30).IsRequired();
            entity.Property(e => e.PaymentMethod).HasColumnName("payment_method").HasMaxLength(30);
            entity.Property(e => e.CreatedByUserId).HasColumnName("created_by_user_id");
            entity.Property(e => e.Notes).HasColumnName("notes");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").IsConcurrencyToken();

            if (isNpgsql)
            {
                entity.Property(e => e.StartTimeUtc).HasColumnType("timestamptz");
                entity.Property(e => e.EndTimeUtc).HasColumnType("timestamptz");
                entity.Property(e => e.ActualEndTimeUtc).HasColumnType("timestamptz");
                entity.Property(e => e.PausedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.PricingCalculatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.CreatedAt).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAt).HasColumnType("timestamptz");
            }

            entity.HasOne(e => e.Device)
                .WithMany()
                .HasForeignKey(e => e.DeviceId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.Customer)
                .WithMany(c => c.Sessions)
                .HasForeignKey(e => e.CustomerId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.Rate)
                .WithMany()
                .HasForeignKey(e => e.RateId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.Package)
                .WithMany()
                .HasForeignKey(e => e.PackageId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.CreatedByUser)
                .WithMany()
                .HasForeignKey(e => e.CreatedByUserId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasIndex(e => new { e.Id, e.DeviceId }).IsUnique().HasDatabaseName("uq_gaming_session_device_composite");
            entity.HasIndex(e => new { e.DeviceId, e.SessionStatus }).HasDatabaseName("idx_gaming_sessions_device_status");
        });

        // 21. Session Extension Requests
        modelBuilder.Entity<SessionExtensionRequest>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (GamingSessions.Any(s => s.Id == e.SessionId) && Devices.Any(d => d.Id == e.DeviceId)));
            entity.ToTable("session_extension_requests");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.SessionId).HasColumnName("session_id");
            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property(e => e.RequestedDurationMinutes).HasColumnName("requested_duration_minutes");
            entity.Property(e => e.CalculatedAmount).HasColumnName("calculated_amount").HasPrecision(10, 2);
            entity.Property(e => e.RequestStatus).HasColumnName("request_status").HasMaxLength(30).IsRequired().IsConcurrencyToken();
            entity.Property(e => e.AdminNotes).HasColumnName("admin_notes");
            entity.Property(e => e.ReviewedByUserId).HasColumnName("reviewed_by_user_id");
            entity.Property(e => e.RequestedAt).HasColumnName("requested_at");
            entity.Property(e => e.ReviewedAt).HasColumnName("reviewed_at");

            if (isNpgsql)
            {
                entity.Property(e => e.RequestedAt).HasColumnType("timestamptz");
                entity.Property(e => e.ReviewedAt).HasColumnType("timestamptz");
            }

            entity.HasOne(e => e.Session)
                .WithMany(s => s.ExtensionRequests)
                .HasForeignKey(e => e.SessionId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.Device)
                .WithMany()
                .HasForeignKey(e => e.DeviceId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.ReviewedByUser)
                .WithMany()
                .HasForeignKey(e => e.ReviewedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // 22. Session Transactions (PostgreSQL View over session_payments)
        modelBuilder.Entity<SessionTransaction>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (GamingSessions.Any(s => s.Id == e.SessionId)));
            if (isNpgsql)
                entity.ToView("session_transactions");
            else
                entity.ToTable("session_transactions");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.SessionId).HasColumnName("session_id");
            entity.Property(e => e.TransactionType).HasColumnName("transaction_type").HasMaxLength(30).IsRequired();
            entity.Property(e => e.Amount).HasColumnName("amount").HasPrecision(10, 2);
            entity.Property(e => e.Currency).HasColumnName("currency").HasMaxLength(10).IsRequired();
            entity.Property(e => e.PaymentStatus).HasColumnName("payment_status").HasMaxLength(30).IsRequired();
            entity.Property(e => e.PaymentMethod).HasColumnName("payment_method").HasMaxLength(30);
            entity.Property(e => e.ReferenceId).HasColumnName("reference_id").HasMaxLength(100);
            entity.Property(e => e.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(128).IsRequired();
            entity.Property(e => e.ProcessedByUserId).HasColumnName("processed_by_user_id");
            entity.Property(e => e.Notes).HasColumnName("notes");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");

            if (isNpgsql)
                entity.Property(e => e.CreatedAt).HasColumnType("timestamptz");
            else
                entity.HasIndex(e => e.IdempotencyKey).IsUnique();

            entity.HasOne(e => e.Session)
                .WithMany(s => s.Transactions)
                .HasForeignKey(e => e.SessionId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.ProcessedByUser)
                .WithMany()
                .HasForeignKey(e => e.ProcessedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // 23. Session Events
        modelBuilder.Entity<SessionEvent>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted ||
                (GamingSessions.Any(s => s.Id == e.SessionId) && Devices.Any(d => d.Id == e.DeviceId)));
            entity.ToTable("session_events");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.SessionId).HasColumnName("session_id");
            entity.Property(e => e.DeviceId).HasColumnName("device_id");
            entity.Property(e => e.EventType).HasColumnName("event_type").HasMaxLength(50).IsRequired();
            entity.Property(e => e.ElapsedSecondsAtEvent).HasColumnName("elapsed_seconds_at_event");
            entity.Property(e => e.RemainingSecondsAtEvent).HasColumnName("remaining_seconds_at_event");
            entity.Property(e => e.TriggeredByUserId).HasColumnName("triggered_by_user_id");
            entity.Property(e => e.ActorType).HasColumnName("actor_type").HasMaxLength(20).HasDefaultValue("SYSTEM");
            entity.Property(e => e.EventData).HasColumnName("event_data");
            entity.Property(e => e.OccurredAt).HasColumnName("occurred_at");

            if (isNpgsql)
            {
                entity.Property(e => e.OccurredAt).HasColumnType("timestamptz");
                entity.Property(e => e.EventData).HasColumnType("jsonb");
            }

            entity.HasOne(e => e.Session)
                .WithMany(s => s.Events)
                .HasForeignKey(e => e.SessionId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.Device)
                .WithMany()
                .HasForeignKey(e => e.DeviceId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.TriggeredByUser)
                .WithMany()
                .HasForeignKey(e => e.TriggeredByUserId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasIndex(e => new { e.SessionId, e.OccurredAt }).HasDatabaseName("idx_session_events_session_timeline");
            entity.HasIndex(e => new { e.DeviceId, e.OccurredAt }).HasDatabaseName("idx_session_events_device_time");
        });

        // 24. Customers
        modelBuilder.Entity<Customer>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (BranchFilterIds.Contains(EF.Property<Guid>(e, "BranchId"))));
            entity.ToTable("customers");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property<Guid>("BranchId").HasColumnName("branch_id").HasDefaultValue(Branch.DefaultBranchId);
            entity.Property(e => e.CustomerCode).HasColumnName("customer_code").HasMaxLength(50).IsRequired();
            entity.HasIndex(e => e.CustomerCode).IsUnique();
            entity.Property(e => e.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
            entity.Property(e => e.Phone).HasColumnName("phone").HasMaxLength(20);
            entity.HasIndex(e => e.Phone);
            entity.Property(e => e.Email).HasColumnName("email").HasMaxLength(100);
            entity.Property(e => e.IsActive).HasColumnName("is_active").HasDefaultValue(true);
            entity.Property(e => e.Notes).HasColumnName("notes");
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc");

            if (isNpgsql)
            {
                entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAtUtc).HasColumnType("timestamptz");
            }
        });

        // 25. Session Invoices
        modelBuilder.Entity<SessionInvoice>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (GamingSessions.Any(s => s.Id == e.SessionId)));
            entity.ToTable("session_invoices");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.SessionId).HasColumnName("session_id");
            entity.Property(e => e.InvoiceNumber).HasColumnName("invoice_number").HasMaxLength(100).IsRequired();
            entity.HasIndex(e => e.InvoiceNumber).IsUnique();
            entity.Property(e => e.Subtotal).HasColumnName("subtotal").HasPrecision(10, 2);
            entity.Property(e => e.DiscountAmount).HasColumnName("discount_amount").HasPrecision(10, 2).HasDefaultValue(0.00m);
            entity.Property(e => e.TaxAmount).HasColumnName("tax_amount").HasPrecision(10, 2).HasDefaultValue(0.00m);
            entity.Property(e => e.TaxPercentageSnapshot).HasColumnName("tax_percentage_snapshot").HasPrecision(5, 2);
            entity.Property(e => e.TaxMethodSnapshot).HasColumnName("tax_method_snapshot").HasMaxLength(20);
            entity.Property(e => e.TotalAmount).HasColumnName("total_amount").HasPrecision(10, 2);
            entity.Property(e => e.Currency).HasColumnName("currency").HasMaxLength(10).HasDefaultValue("INR");
            entity.Property(e => e.InvoiceStatus).HasColumnName("invoice_status").HasMaxLength(50).IsRequired().IsConcurrencyToken();
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc").IsConcurrencyToken();

            if (isNpgsql)
            {
                entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAtUtc).HasColumnType("timestamptz");
            }

            entity.HasOne(e => e.Session)
                .WithMany(s => s.Invoices)
                .HasForeignKey(e => e.SessionId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(e => e.SessionId).HasDatabaseName("idx_session_invoices_session");
        });

        // 26. Session Payments
        modelBuilder.Entity<SessionPayment>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (GamingSessions.Any(s => s.Id == e.SessionId)));
            entity.ToTable("session_payments");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.InvoiceId).HasColumnName("invoice_id");
            entity.Property(e => e.SessionId).HasColumnName("session_id");
            entity.Property(e => e.PaymentType).HasColumnName("payment_type").HasMaxLength(30).IsRequired();
            entity.Property(e => e.Amount).HasColumnName("amount").HasPrecision(10, 2);
            entity.Property(e => e.Currency).HasColumnName("currency").HasMaxLength(10).HasDefaultValue("INR");
            entity.Property(e => e.PaymentMethod).HasColumnName("payment_method").HasMaxLength(30).IsRequired();
            entity.Property(e => e.PaymentReference).HasColumnName("payment_reference").HasMaxLength(100);
            entity.Property(e => e.PaymentStatus).HasColumnName("payment_status").HasMaxLength(30).IsRequired();
            entity.Property(e => e.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(128).IsRequired();
            entity.HasIndex(e => e.IdempotencyKey).IsUnique();
            entity.Property(e => e.RecordedByUserId).HasColumnName("recorded_by_user_id");
            entity.Property(e => e.PaidAt).HasColumnName("paid_at");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");

            if (isNpgsql)
            {
                entity.Property(e => e.PaidAt).HasColumnType("timestamptz");
                entity.Property(e => e.CreatedAt).HasColumnType("timestamptz");
            }

            entity.HasOne(e => e.Invoice)
                .WithMany(i => i.Payments)
                .HasForeignKey(e => e.InvoiceId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.Session)
                .WithMany(s => s.Payments)
                .HasForeignKey(e => e.SessionId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.RecordedByUser)
                .WithMany()
                .HasForeignKey(e => e.RecordedByUserId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasIndex(e => e.InvoiceId).HasDatabaseName("idx_session_payments_invoice");
            entity.HasIndex(e => e.SessionId).HasDatabaseName("idx_session_payments_session");

            entity.Property(e => e.RequestFingerprint).HasColumnName("request_fingerprint").HasMaxLength(64);
            entity.Property(e => e.RelatedPaymentId).HasColumnName("related_payment_id");
            entity.Property(e => e.Reason).HasColumnName("reason").HasMaxLength(500);
            entity.HasOne(e => e.RelatedPayment)
                .WithMany()
                .HasForeignKey(e => e.RelatedPaymentId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => e.RelatedPaymentId).HasDatabaseName("idx_session_payments_related");
        });

        modelBuilder.Entity<PaymentReceipt>(entity =>
        {
            entity.ToTable("payment_receipts");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.ReceiptNumber).HasColumnName("receipt_number").HasMaxLength(40).IsRequired();
            entity.HasIndex(e => e.ReceiptNumber).IsUnique().HasDatabaseName("uq_payment_receipts_number");
            entity.Property(e => e.PaymentId).HasColumnName("payment_id");
            entity.HasIndex(e => e.PaymentId).IsUnique().HasDatabaseName("uq_payment_receipts_payment");
            entity.Property(e => e.InvoiceId).HasColumnName("invoice_id");
            entity.HasIndex(e => e.InvoiceId).HasDatabaseName("idx_payment_receipts_invoice");
            entity.Property(e => e.ReceiptType).HasColumnName("receipt_type").HasMaxLength(20).IsRequired();
            entity.Property(e => e.Amount).HasColumnName("amount").HasPrecision(10, 2);
            entity.Property(e => e.Currency).HasColumnName("currency").HasMaxLength(10).IsRequired();
            entity.Property(e => e.PaymentMethod).HasColumnName("payment_method").HasMaxLength(30).IsRequired();
            entity.Property(e => e.PaymentReference).HasColumnName("payment_reference").HasMaxLength(100);
            entity.Property(e => e.PaidAtUtc).HasColumnName("paid_at_utc");
            entity.Property(e => e.IssuedByUserId).HasColumnName("issued_by_user_id");
            entity.Property(e => e.InvoiceTotal).HasColumnName("invoice_total").HasPrecision(10, 2);
            entity.Property(e => e.AmountSettledAfter).HasColumnName("amount_settled_after").HasPrecision(10, 2);
            entity.Property(e => e.AmountRefundedAfter).HasColumnName("amount_refunded_after").HasPrecision(10, 2);
            entity.Property(e => e.OutstandingAfter).HasColumnName("outstanding_after").HasPrecision(10, 2);
            entity.Property(e => e.IssuedAtUtc).HasColumnName("issued_at_utc");
            if (isNpgsql)
            {
                entity.Property(e => e.PaidAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.IssuedAtUtc).HasColumnType("timestamptz");
            }
            entity.HasOne(e => e.Payment).WithOne(p => p.Receipt).HasForeignKey<PaymentReceipt>(e => e.PaymentId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Invoice).WithMany().HasForeignKey(e => e.InvoiceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.IssuedByUser).WithMany().HasForeignKey(e => e.IssuedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PaymentReconciliation>(entity =>
        {
            entity.ToTable("payment_reconciliations");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.BusinessDate).HasColumnName("business_date");
            entity.HasIndex(e => e.BusinessDate).IsUnique().HasDatabaseName("uq_payment_reconciliations_business_date");
            entity.Property(e => e.TimeZone).HasColumnName("time_zone").HasMaxLength(64).IsRequired();
            entity.Property(e => e.WindowStartUtc).HasColumnName("window_start_utc");
            entity.Property(e => e.WindowEndUtc).HasColumnName("window_end_utc");
            entity.Property(e => e.InvoiceCount).HasColumnName("invoice_count");
            entity.Property(e => e.InvoiceTotal).HasColumnName("invoice_total").HasPrecision(12, 2);
            entity.Property(e => e.InvoiceSettledTotal).HasColumnName("invoice_settled_total").HasPrecision(12, 2);
            entity.Property(e => e.InvoiceOutstandingTotal).HasColumnName("invoice_outstanding_total").HasPrecision(12, 2);
            entity.Property(e => e.PaymentCount).HasColumnName("payment_count");
            entity.Property(e => e.PaymentsTotal).HasColumnName("payments_total").HasPrecision(12, 2);
            entity.Property(e => e.RefundsTotal).HasColumnName("refunds_total").HasPrecision(12, 2);
            entity.Property(e => e.VoidsTotal).HasColumnName("voids_total").HasPrecision(12, 2);
            entity.Property(e => e.AdjustmentsTotal).HasColumnName("adjustments_total").HasPrecision(12, 2);
            entity.Property(e => e.NetCollected).HasColumnName("net_collected").HasPrecision(12, 2);
            entity.Property(e => e.ReceiptCount).HasColumnName("receipt_count");
            entity.Property(e => e.ReceiptsTotal).HasColumnName("receipts_total").HasPrecision(12, 2);
            entity.Property(e => e.PaymentsWithoutReceipt).HasColumnName("payments_without_receipt");
            entity.Property(e => e.CashNet).HasColumnName("cash_net").HasPrecision(12, 2);
            entity.Property(e => e.UpiNet).HasColumnName("upi_net").HasPrecision(12, 2);
            entity.Property(e => e.CardNet).HasColumnName("card_net").HasPrecision(12, 2);
            entity.Property(e => e.OtherNet).HasColumnName("other_net").HasPrecision(12, 2);
            entity.Property(e => e.ShiftCount).HasColumnName("shift_count");
            entity.Property(e => e.OpeningCash).HasColumnName("opening_cash").HasPrecision(12, 2);
            entity.Property(e => e.CashAdditions).HasColumnName("cash_additions").HasPrecision(12, 2);
            entity.Property(e => e.CashWithdrawals).HasColumnName("cash_withdrawals").HasPrecision(12, 2);
            entity.Property(e => e.ExpectedClosingCash).HasColumnName("expected_closing_cash").HasPrecision(12, 2);
            entity.Property(e => e.CountedCash).HasColumnName("counted_cash").HasPrecision(12, 2);
            entity.Property(e => e.CashDifference).HasColumnName("cash_difference").HasPrecision(12, 2);
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
            entity.Property(e => e.Notes).HasColumnName("notes").HasMaxLength(1000);
            entity.Property(e => e.ReconciledByUserId).HasColumnName("reconciled_by_user_id");
            entity.Property(e => e.ReconciledAtUtc).HasColumnName("reconciled_at_utc");
            if (isNpgsql)
            {
                entity.Property(e => e.WindowStartUtc).HasColumnType("timestamptz");
                entity.Property(e => e.WindowEndUtc).HasColumnType("timestamptz");
                entity.Property(e => e.ReconciledAtUtc).HasColumnType("timestamptz");
            }
            entity.HasOne(e => e.ReconciledByUser).WithMany().HasForeignKey(e => e.ReconciledByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PricingQuote>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || ((!e.CustomerId.HasValue || Customers.Any(c => c.Id == e.CustomerId)) && (!e.PackageId.HasValue || SessionPackages.Any(p => p.Id == e.PackageId)) && (!e.RateId.HasValue || SessionRates.Any(r => r.Id == e.RateId))));
            entity.ToTable("pricing_quotes");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.QuoteStatus).HasColumnName("quote_status").HasMaxLength(20).IsRequired().IsConcurrencyToken();
            entity.Property(e => e.PricingType).HasColumnName("pricing_type").HasMaxLength(30).IsRequired();
            entity.Property(e => e.DurationMinutes).HasColumnName("duration_minutes");
            entity.Property(e => e.RateId).HasColumnName("rate_id");
            entity.Property(e => e.PackageId).HasColumnName("package_id");
            entity.Property(e => e.PackageNameSnapshot).HasColumnName("package_name_snapshot").HasMaxLength(100);
            entity.Property(e => e.AppliedRateName).HasColumnName("applied_rate_name").HasMaxLength(100).IsRequired();
            entity.Property(e => e.AppliedHourlyRate).HasColumnName("applied_hourly_rate").HasPrecision(10, 2);
            entity.Property(e => e.RateTypeApplied).HasColumnName("rate_type_applied").HasMaxLength(20).IsRequired();
            entity.Property(e => e.MinimumCharge).HasColumnName("minimum_charge").HasPrecision(10, 2);
            entity.Property(e => e.MinimumChargeApplied).HasColumnName("minimum_charge_applied");
            entity.Property(e => e.ExtensionHourlyRate).HasColumnName("extension_hourly_rate").HasPrecision(10, 2);
            entity.Property(e => e.BaseAmount).HasColumnName("base_amount").HasPrecision(10, 2);
            entity.Property(e => e.DiscountAmount).HasColumnName("discount_amount").HasPrecision(10, 2);
            entity.Property(e => e.TaxPercent).HasColumnName("tax_percent").HasPrecision(5, 2);
            entity.Property(e => e.TaxMethod).HasColumnName("tax_method").HasMaxLength(20).IsRequired();
            entity.Property(e => e.TaxAmount).HasColumnName("tax_amount").HasPrecision(10, 2);
            entity.Property(e => e.TotalAmount).HasColumnName("total_amount").HasPrecision(10, 2);
            entity.Property(e => e.Currency).HasColumnName("currency").HasMaxLength(10).IsRequired();
            entity.Property(e => e.RoundingRule).HasColumnName("rounding_rule").HasMaxLength(40).IsRequired();
            entity.Property(e => e.CustomerId).HasColumnName("customer_id");
            entity.Property(e => e.CustomerType).HasColumnName("customer_type").HasMaxLength(20).IsRequired();
            entity.Property(e => e.CalculatedAtUtc).HasColumnName("calculated_at_utc");
            entity.Property(e => e.ExpiresAtUtc).HasColumnName("expires_at_utc");
            entity.Property(e => e.CreatedByUserId).HasColumnName("created_by_user_id");
            entity.Property(e => e.ConsumedBySessionId).HasColumnName("consumed_by_session_id");
            entity.Property(e => e.ConsumedAtUtc).HasColumnName("consumed_at_utc");
            if (isNpgsql)
            {
                entity.Property(e => e.CalculatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.ExpiresAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.ConsumedAtUtc).HasColumnType("timestamptz");
            }
        });

        modelBuilder.Entity<NotificationOutbox>(entity =>
        {
            entity.Property(e => e.FirstFailureAtUtc).HasColumnName("first_failure_at_utc");
            entity.Property(e => e.LastAttemptAtUtc).HasColumnName("last_attempt_at_utc");
            entity.Property(e => e.BranchIds).HasColumnName("branch_ids");
            if (isNpgsql)
                entity.HasQueryFilter(e => !IsBranchRestricted ||
                    (e.TargetGroup == "AdminDashboard" && e.BranchIds != null && e.BranchIds.Length > 0 &&
                     e.BranchIds.All(id => BranchFilterIds.Contains(id))));
            else
                entity.HasQueryFilter(e => !IsBranchRestricted ||
                    (e.TargetGroup == "AdminDashboard" && CanReadBranchSet(e.BranchIds, BranchFilterIds)));
            entity.ToTable("notification_outbox");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.EventType).HasColumnName("event_type").HasMaxLength(100).IsRequired();
            entity.Property(e => e.TargetGroup).HasColumnName("target_group").HasMaxLength(100).IsRequired();
            entity.Property(e => e.MethodName).HasColumnName("method_name").HasMaxLength(100).IsRequired();
            entity.Property(e => e.PayloadJson).HasColumnName("payload_json").IsRequired();
            if (isNpgsql) entity.Property(e => e.PayloadJson).HasColumnType("jsonb");
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(20).HasDefaultValue("PENDING").IsRequired();
            entity.Property(e => e.AttemptCount).HasColumnName("attempt_count");
            entity.Property(e => e.MaxAttempts).HasColumnName("max_attempts").HasDefaultValue(5);
            entity.Property(e => e.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc");
            entity.Property(e => e.LastError).HasColumnName("last_error");
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.DeliveredAtUtc).HasColumnName("delivered_at_utc");
            if (isNpgsql)
            {
                entity.Property(e => e.NextAttemptAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.DeliveredAtUtc).HasColumnType("timestamptz");
            }
        });

        modelBuilder.Entity<Branch>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (BranchFilterIds.Contains(e.Id)));
            entity.ToTable("branches");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Code).HasColumnName("code").HasMaxLength(32).IsRequired();
            entity.HasIndex(e => e.Code).IsUnique();
            entity.Property(e => e.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
            entity.Property(e => e.TimeZone).HasColumnName("time_zone").HasMaxLength(64).IsRequired();
            entity.Property(e => e.TaxPercent).HasColumnName("tax_percent").HasPrecision(5, 2);
            entity.Property(e => e.TaxInclusive).HasColumnName("tax_inclusive");
            entity.Property(e => e.IsActive).HasColumnName("is_active").HasDefaultValue(true);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            if (isNpgsql)
            {
                entity.Property(e => e.CreatedAt).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAt).HasColumnType("timestamptz");
            }
        });

        modelBuilder.Entity<UserNotification>(entity =>
        {
            entity.Property(e => e.BranchIds).HasColumnName("branch_ids");
            entity.Property(e => e.AdminOnly).HasColumnName("admin_only");
            if (isNpgsql)
                entity.HasQueryFilter(e => (CanReadAdminNotifications || !e.AdminOnly) &&
                    (!IsBranchRestricted ||
                     (e.BranchIds != null && e.BranchIds.Length > 0 && e.BranchIds.All(id => BranchFilterIds.Contains(id)))));
            else
                entity.HasQueryFilter(e => (CanReadAdminNotifications || !e.AdminOnly) &&
                    (!IsBranchRestricted || CanReadBranchSet(e.BranchIds, BranchFilterIds)));
            entity.ToTable("user_notifications");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.RecipientUserId).HasColumnName("recipient_user_id");
            entity.Property(e => e.SourceOutboxId).HasColumnName("source_outbox_id");
            entity.Property(e => e.Title).HasColumnName("title").HasMaxLength(160).IsRequired();
            entity.Property(e => e.Message).HasColumnName("message").IsRequired();
            entity.Property(e => e.NotificationType).HasColumnName("notification_type").HasMaxLength(64).IsRequired();
            entity.Property(e => e.EntityType).HasColumnName("entity_type").HasMaxLength(64);
            entity.Property(e => e.EntityId).HasColumnName("entity_id");
            entity.Property(e => e.MetadataJson).HasColumnName("metadata_json");
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(20).HasDefaultValue("UNREAD").IsRequired();
            entity.Property(e => e.IsRead).HasColumnName("is_read").HasDefaultValue(false);
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.ReadAtUtc).HasColumnName("read_at_utc");
            if (isNpgsql)
            {
                entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.ReadAtUtc).HasColumnType("timestamptz");
            }

            entity.HasOne(e => e.RecipientUser)
                .WithMany()
                .HasForeignKey(e => e.RecipientUserId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.SourceOutboxId, e.RecipientUserId })
                .IsUnique()
                .HasDatabaseName("uq_user_notifications_outbox_recipient");
            entity.HasIndex(e => new { e.RecipientUserId, e.IsRead, e.CreatedAtUtc })
                .HasDatabaseName("idx_user_notifications_recipient_status_created");
        });

        modelBuilder.Entity<CustomerWallet>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (Customers.Any(c => c.Id == e.CustomerId)));
            entity.ToTable("customer_wallets");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.CustomerId).HasColumnName("customer_id");
            entity.HasIndex(e => e.CustomerId).IsUnique().HasDatabaseName("uq_customer_wallets_customer");
            entity.Property(e => e.Currency).HasColumnName("currency").HasMaxLength(10).HasDefaultValue("INR").IsRequired();
            entity.Property(e => e.Balance).HasColumnName("balance").HasPrecision(12, 2).HasDefaultValue(0.00m);
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(20).HasDefaultValue("ACTIVE").IsRequired();
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc");
            entity.Property(e => e.RowVersion).HasColumnName("row_version").HasDefaultValue(1).IsConcurrencyToken();
            if (isNpgsql)
            {
                entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
                entity.Property(e => e.UpdatedAtUtc).HasColumnType("timestamptz");
            }

            entity.HasOne(e => e.Customer)
                .WithMany()
                .HasForeignKey(e => e.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<WalletTransaction>(entity =>
        {
            entity.HasQueryFilter(e => !IsBranchRestricted || (Customers.Any(c => c.Id == e.CustomerId) && (!e.SessionId.HasValue || GamingSessions.Any(s => s.Id == e.SessionId))));
            entity.ToTable("wallet_transactions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.WalletId).HasColumnName("wallet_id");
            entity.Property(e => e.CustomerId).HasColumnName("customer_id");
            entity.Property(e => e.TransactionType).HasColumnName("transaction_type").HasMaxLength(24).IsRequired();
            entity.Property(e => e.Amount).HasColumnName("amount").HasPrecision(12, 2);
            entity.Property(e => e.BalanceBefore).HasColumnName("balance_before").HasPrecision(12, 2);
            entity.Property(e => e.BalanceAfter).HasColumnName("balance_after").HasPrecision(12, 2);
            entity.Property(e => e.Currency).HasColumnName("currency").HasMaxLength(10).HasDefaultValue("INR").IsRequired();
            entity.Property(e => e.PaymentMethod).HasColumnName("payment_method").HasMaxLength(20).HasDefaultValue("WALLET").IsRequired();
            entity.Property(e => e.ReferenceCode).HasColumnName("reference_code").HasMaxLength(100);
            entity.Property(e => e.Reason).HasColumnName("reason").HasMaxLength(300);
            entity.Property(e => e.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(120).IsRequired();
            entity.Property(e => e.InvoiceId).HasColumnName("invoice_id");
            entity.Property(e => e.SessionId).HasColumnName("session_id");
            entity.Property(e => e.SessionPaymentId).HasColumnName("session_payment_id");
            entity.Property(e => e.RelatedWalletTransactionId).HasColumnName("related_wallet_transaction_id");
            entity.Property(e => e.RecordedByUserId).HasColumnName("recorded_by_user_id");
            entity.Property(e => e.CreatedAtUtc).HasColumnName("created_at_utc");
            if (isNpgsql)
            {
                entity.Property(e => e.CreatedAtUtc).HasColumnType("timestamptz");
            }

            entity.HasOne(e => e.Wallet)
                .WithMany(w => w.Transactions)
                .HasForeignKey(e => e.WalletId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.Customer)
                .WithMany()
                .HasForeignKey(e => e.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.RecordedByUser)
                .WithMany()
                .HasForeignKey(e => e.RecordedByUserId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasIndex(e => new { e.WalletId, e.IdempotencyKey })
                .IsUnique()
                .HasDatabaseName("uq_wallet_transactions_wallet_idempotency");
            entity.HasIndex(e => new { e.WalletId, e.CreatedAtUtc })
                .HasDatabaseName("idx_wallet_transactions_wallet_created");
        });
    }
}
