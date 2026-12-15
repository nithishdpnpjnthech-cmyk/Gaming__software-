using GamingCafe.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Api.Repositories;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Security.Claims;

namespace GamingCafe.IntegrationTests;

[Collection("Branch and station migrations")]
public sealed class PackagedMigrationTests
{
    private sealed class BarrierPricing(IPricingEngine inner, TaskCompletionSource entered, TaskCompletionSource release) : IPricingEngine
    {
        public Task<PriceCalculationResultDto> CalculateSessionPriceAsync(string pricingType, int durationMinutes,
            Guid? packageId = null, decimal discountAmount = 0, DateTime? calculationTimeUtc = null, CancellationToken ct = default, Guid? rateId = null) =>
            inner.CalculateSessionPriceAsync(pricingType, durationMinutes, packageId, discountAmount, calculationTimeUtc, ct, rateId);

        public async Task<PriceCalculationResultDto> CalculateExtensionPriceAsync(GamingSession session, int additionalMinutes,
            DateTime? calculationTimeUtc = null, CancellationToken ct = default)
        {
            var result = await inner.CalculateExtensionPriceAsync(session, additionalMinutes, calculationTimeUtc, ct);
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return result;
        }
    }
    private const string Initial = "20261202120000_InitialPostgreSqlSchema";
    private const string Branch = "20261203120000_BranchFoundation";
    private const string Station = "20261203121000_StationFoundation";
    private const string Revision = "20261203122000_EnrollmentRevision";
    private const string K01 = "20261203170000_K01LayoutsAndTelemetry";
    private const string BusinessModules = "20261203202951_BusinessModulesAndArenaActions";
    private const string CommandLifecycle = "20261204190000_CommandLifecycle";
    private const string CommandObservation = "20261204200000_CommandObservation";
    private const string SessionRevision = "20261206160000_SessionRevision";
    private const string DeviceSessionRevision = "20261206170000_DeviceSessionRevision";
    private const string SessionTransferEvent = "20261206180000_SessionTransferEvent";
    private const string SessionOperationIdempotency = "20261207120000_SessionOperationIdempotency";
    private const string DurableSessionCompletionLock = "20261207130000_DurableSessionCompletionLock";
    private const string SessionInvoiceFinalization = "20261207140000_SessionInvoiceFinalization";
    private const string PricingSnapshotAndQuotes = "20261203120000_PricingSnapshotAndQuotes";
    private const string SessionEventTypesUnion = "20261208100000_SessionEventTypesUnion";
    private const string SessionFinalInvoices = "20261208120000_SessionFinalInvoices";
    private const string HumanSecurityRevision = "20261209180000_HumanSecurityRevision";
    private const string UserNotificationsAndCustomerWallets = "20261209140000_UserNotificationsAndCustomerWallets";
    private const string AuthRefreshAndBranchScope = "20261208100000_AuthRefreshAndBranchScope";
    private const string BranchScopeBusinessModules = "20261208101000_BranchScopeBusinessModules";
#if EXPERIMENTAL_MEMBERSHIP
    private const string MembershipAndWalletsFoundation = "20261208102000_MembershipAndWalletsFoundation";
#endif
    private const string ApprovedGameLaunchCatalog = "20261209100000_ApprovedGameLaunchCatalog";
    private const string GameCatalogArtwork = "20261209110000_GameCatalogArtwork";
    private const string ReferentialIntegrityFollowUp = "20261210120000_ReferentialIntegrityFollowUp";
    private const string BookingOccupancyProtection = "20261213120000_BookingOccupancyProtection";
    private const string CustomerPortalAndDeviceEnrollment = "20261213140010_CustomerPortalAndDeviceEnrollment";
    private const string SessionActivationRecovery = "20261213181133_SessionActivationRecovery";
    private const string CustomerSelfServiceExtensions = "20261213190238_CustomerSelfServiceExtensions";
    private const string FoodOrderingAndPhotos = "20261214051748_FoodOrderingAndPhotos";
    private const string RemoteCommandTypes = "20261215090000_RemoteCommandTypes";
    private static readonly string[] ExpectedAllMigrations = [
        Initial, Branch, PricingSnapshotAndQuotes, Station, Revision, K01, BusinessModules,
        CommandLifecycle, CommandObservation, SessionRevision, DeviceSessionRevision,
        SessionTransferEvent, SessionOperationIdempotency, DurableSessionCompletionLock,
        SessionInvoiceFinalization, AuthRefreshAndBranchScope, SessionEventTypesUnion,
        BranchScopeBusinessModules,
#if EXPERIMENTAL_MEMBERSHIP
        MembershipAndWalletsFoundation,
#endif
        SessionFinalInvoices, ApprovedGameLaunchCatalog, GameCatalogArtwork,
        UserNotificationsAndCustomerWallets, HumanSecurityRevision, ReferentialIntegrityFollowUp, BookingOccupancyProtection,
        CustomerPortalAndDeviceEnrollment, SessionActivationRecovery, CustomerSelfServiceExtensions,
        FoodOrderingAndPhotos, RemoteCommandTypes
    ];

#if EXPERIMENTAL_MEMBERSHIP
    [BranchFoundationFact]
    public Task ExperimentalMembershipWallet_PreservesLedgerAndRejectsConflictingReplays() => InScratchSchemaAsync(async db =>
    {
        await db.Database.MigrateAsync();
        var actor = new User { Username = $"wallet-{Guid.NewGuid():N}", PasswordHash = "unused" };
        var customer = new Customer { CustomerCode = $"W-{Guid.NewGuid():N}"[..20], Name = "Wallet integration customer" };
        db.AddRange(actor, customer);
        await db.SaveChangesAsync();
        var service = new WalletAndMembershipService(db);
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreatePlanAsync(new SaveMembershipPlanRequest("INVALID", "Invalid", null, 1.001m, 0, 0, false), actor.Id));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreatePlanAsync(new SaveMembershipPlanRequest("INVALID", "Invalid", null, 1m, 1.001m, 0, false), actor.Id));
        var plan = await service.CreatePlanAsync(new SaveMembershipPlanRequest("TEST", "Test plan", null, 100, 10, 60, true), actor.Id);
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdatePlanAsync(plan.Id, new SaveMembershipPlanRequest("TEST", "Test plan", null, 100.001m, 10, 60, true), actor.Id));
        var otherBranch = new Branch { Code = $"WALLET-{Guid.NewGuid():N}"[..18].ToUpperInvariant(), Name = "Other wallet branch" };
        var otherCustomer = new Customer { BranchId = otherBranch.Id, CustomerCode = $"O-{Guid.NewGuid():N}"[..20], Name = "Other branch customer" };
        db.AddRange(otherBranch, otherCustomer);
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AssignMembershipAsync(otherCustomer.Id, plan.Id, 30, actor.Id));
        var membership = await service.AssignMembershipAsync(customer.Id, plan.Id, 30, actor.Id);
        Assert.Equal(60, membership.RemainingIncludedMinutes);
        var topup = await service.TopUpWalletAsync(customer.Id, 100m, "CASH", "topup-test", null, actor.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.TopUpWalletAsync(customer.Id, 9999999999.99m, "CASH", "overflow-test", null, actor.Id));
        await Assert.ThrowsAsync<ArgumentException>(() => service.TopUpWalletAsync(customer.Id, 10000000000m, "CASH", "too-large-test", null, actor.Id));
        var replay = await service.TopUpWalletAsync(customer.Id, 100m, "CASH", "topup-test", null, actor.Id);
        Assert.Equal(topup.Id, replay.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.TopUpWalletAsync(customer.Id, 101m, "CASH", "topup-test", null, actor.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.TopUpWalletAsync(customer.Id, 1m, "UPI", "unverified-upi", null, actor.Id));
        var reference = Guid.NewGuid();
        var debit = await service.DebitWalletAsync(customer.Id, 30m, "INVOICE", reference, "debit-test", null, actor.Id);
        Assert.Equal(debit.Id, (await service.DebitWalletAsync(customer.Id, 30m, "INVOICE", reference, "debit-test", null, actor.Id)).Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DebitWalletAsync(customer.Id, 30m, "INVOICE", Guid.NewGuid(), "debit-test", null, actor.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DebitWalletAsync(customer.Id, 71m, "INVOICE", reference, "overdraft-test", null, actor.Id));
        db.ChangeTracker.Clear();
        Assert.Equal(70m, (await db.WalletAccounts.SingleAsync(w => w.CustomerId == customer.Id)).Balance);
        var entries = await db.WalletTransactions.Where(w => w.CustomerId == customer.Id).OrderBy(w => w.CreatedAtUtc).ToListAsync();
        Assert.Equal(2, entries.Count);
        Assert.Equal(new[] { 100m, -30m }, entries.Select(w => w.Amount));
    });

    [BranchFoundationFact]
    public Task ExperimentalWallet_ConcurrentDebitsCannotOverspend() => InScratchSchemaAsync(async db =>
    {
        await db.Database.MigrateAsync();
        var actor = new User { Username = $"wallet-race-{Guid.NewGuid():N}", PasswordHash = "unused" };
        var customer = new Customer { CustomerCode = $"WR-{Guid.NewGuid():N}"[..20], Name = "Wallet concurrency customer" };
        db.AddRange(actor, customer);
        await db.SaveChangesAsync();
        await new WalletAndMembershipService(db).TopUpWalletAsync(customer.Id, 100m, "CASH", "race-fund", null, actor.Id);

        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(ScratchConnectionString(db)).Options;
        async Task<bool> Debit(string key)
        {
            await using var worker = new GamingCafeDbContext(options);
            try
            {
                await new WalletAndMembershipService(worker).DebitWalletAsync(customer.Id, 70m, "INVOICE", Guid.NewGuid(), key, null, actor.Id);
                return true;
            }
            catch (InvalidOperationException) { return false; }
        }
        var outcomes = await Task.WhenAll(Debit("race-debit-a"), Debit("race-debit-b"));
        Assert.Single(outcomes, success => success);
        db.ChangeTracker.Clear();
        Assert.Equal(30m, (await db.WalletAccounts.SingleAsync(w => w.CustomerId == customer.Id)).Balance);
        Assert.Single(await db.WalletTransactions.Where(t => t.CustomerId == customer.Id && t.TransactionType == "DEBIT").ToListAsync());
    });

    [BranchFoundationFact]
    public Task ExperimentalMembership_ConcurrentReplacementRetainsExactlyOneActivePlan() => InScratchSchemaAsync(async db =>
    {
        await db.Database.MigrateAsync();
        var actor = new User { Username = $"membership-race-{Guid.NewGuid():N}", PasswordHash = "unused" };
        var customer = new Customer { CustomerCode = $"MR-{Guid.NewGuid():N}"[..20], Name = "Membership concurrency customer" };
        db.AddRange(actor, customer);
        await db.SaveChangesAsync();
        var service = new WalletAndMembershipService(db);
        var plan = await service.CreatePlanAsync(new SaveMembershipPlanRequest("RACE", "Race plan", null, 0, 0, 60, true), actor.Id);
        await service.AssignMembershipAsync(customer.Id, plan.Id, 30, actor.Id);
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(ScratchConnectionString(db)).Options;
        async Task Replace()
        {
            await using var worker = new GamingCafeDbContext(options);
            await new WalletAndMembershipService(worker).AssignMembershipAsync(customer.Id, plan.Id, 30, actor.Id);
        }
        await Task.WhenAll(Replace(), Replace());
        db.ChangeTracker.Clear();
        var rows = await db.CustomerMemberships.Where(m => m.CustomerId == customer.Id).ToListAsync();
        Assert.Equal(3, rows.Count);
        Assert.Equal(180, Assert.Single(rows, m => m.Status == "ACTIVE").RemainingIncludedMinutes);
        Assert.Equal(2, rows.Count(m => m.Status == "CANCELLED"));
        var duplicate = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO customer_memberships
                (id, branch_id, customer_id, plan_id, status, starts_at_utc, expires_at_utc,
                 remaining_included_minutes, assigned_by_user_id, created_at_utc, updated_at_utc)
            SELECT gen_random_uuid(), branch_id, customer_id, plan_id, status, starts_at_utc, expires_at_utc,
                   remaining_included_minutes, assigned_by_user_id, created_at_utc, updated_at_utc
            FROM customer_memberships WHERE customer_id = {customer.Id} AND status = 'ACTIVE'
            """));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicate.SqlState);
    });

    [BranchFoundationFact]
    public async Task ExperimentalMembership_DowngradeRefusesToDiscardPlansOrAccounts()
    {
        foreach (var keepPlan in new[] { true, false })
        {
            await InScratchSchemaAsync(async db =>
            {
                await db.Database.MigrateAsync();
                if (keepPlan)
                    db.MembershipPlans.Add(new MembershipPlan { Code = "KEEP", Name = "Preserved plan" });
                else
                {
                    var customer = new Customer { CustomerCode = $"KEEP-{Guid.NewGuid():N}"[..20], Name = "Preserved account customer" };
                    db.Customers.Add(customer);
                    db.WalletAccounts.Add(new WalletAccount { CustomerId = customer.Id, Customer = customer });
                }
                await db.SaveChangesAsync();
                var error = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync(BranchScopeBusinessModules));
                Assert.Contains("would discard wallet or membership records", error.MessageText);
                Assert.Contains(MembershipAndWalletsFoundation, await db.Database.GetAppliedMigrationsAsync());
                Assert.Equal(keepPlan ? 1 : 0, await db.MembershipPlans.CountAsync());
                Assert.Equal(keepPlan ? 0 : 1, await db.WalletAccounts.CountAsync());
            });
        }
    }
#endif

    [BranchFoundationFact]
    public Task RestrictedRole_SessionOrderingRequiresOnlyExplicitTablePrivileges() => InScratchSchemaAsync(async db =>
    {
        await db.Database.MigrateAsync();
        var device = Guid.NewGuid(); var destination = Guid.NewGuid(); var session = Guid.NewGuid(); var expiring = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO devices (id, device_code, display_name, registration_status)
            VALUES ({device}, 'ROLE-PC', 'Role PC', 'APPROVED'), ({destination}, 'ROLE-DEST', 'Role destination', 'APPROVED')
            """);
        var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        var schema = new NpgsqlConnectionStringBuilder(conn.ConnectionString).SearchPath!;
        Assert.StartsWith("packaged_test_", schema, StringComparison.Ordinal);
        var role = "gcms_role_test_" + Guid.NewGuid().ToString("N");
        var quote = new NpgsqlCommandBuilder();
        var schemaIdentifier = quote.QuoteIdentifier(schema);
        var roleIdentifier = quote.QuoteIdentifier(role);
        await using var tx = await conn.BeginTransactionAsync();
        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, conn, tx);
            await command.ExecuteNonQueryAsync();
        }
        await Execute($"CREATE ROLE {roleIdentifier} NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION");
        await Execute($"GRANT USAGE ON SCHEMA {schemaIdentifier} TO {roleIdentifier}");
        await Execute($"GRANT SELECT ON {schemaIdentifier}.devices, {schemaIdentifier}.stations TO {roleIdentifier}");
        await Execute($"GRANT SELECT, INSERT, UPDATE ON {schemaIdentifier}.gaming_sessions TO {roleIdentifier}");
        await Execute("SAVEPOINT before_missing_grant");
        await Execute($"SET LOCAL ROLE {roleIdentifier}");
        var insert = $"INSERT INTO gaming_sessions (id, device_id, customer_name, session_status, applied_rate_name, applied_hourly_rate, allocated_duration_minutes, gst_percentage_snapshot, total_amount, start_time_utc, end_time_utc) VALUES ('{session}', '{device}', 'Guest', 'ACTIVE', 'Test', 60, 60, 18, 42.50, now(), now() + interval '1 hour')";
        var missing = await Assert.ThrowsAsync<PostgresException>(() => Execute(insert));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, missing.SqlState);
        await Execute("ROLLBACK TO SAVEPOINT before_missing_grant");
        await Execute($"GRANT SELECT, INSERT, UPDATE ON {schemaIdentifier}.device_session_revisions TO {roleIdentifier}");
        await Execute($"SET LOCAL ROLE {roleIdentifier}");
        await Execute(insert);
        await Execute($"UPDATE gaming_sessions SET session_status = 'PAUSED', paused_at_utc = now() WHERE id = '{session}'");
        await Execute($"UPDATE gaming_sessions SET session_status = 'ACTIVE', paused_at_utc = NULL WHERE id = '{session}'");
        await Execute($"UPDATE gaming_sessions SET allocated_duration_minutes = 90, end_time_utc = end_time_utc + interval '30 minutes' WHERE id = '{session}'");
        await Execute($"UPDATE gaming_sessions SET device_id = '{destination}', station_id = (SELECT id FROM stations WHERE device_id = '{destination}') WHERE id = '{session}'");
        await Execute($"UPDATE gaming_sessions SET session_status = 'COMPLETED' WHERE id = '{session}'");
        await Execute($"INSERT INTO gaming_sessions (id, device_id, customer_name, session_status, applied_rate_name, applied_hourly_rate, allocated_duration_minutes, gst_percentage_snapshot, total_amount, start_time_utc, end_time_utc) VALUES ('{expiring}', '{device}', 'Expiry guest', 'ACTIVE', 'Test', 60, 60, 18, 42.50, now() - interval '2 hours', now() - interval '1 hour')");
        await Execute($"UPDATE gaming_sessions SET session_status = 'COMPLETED', actual_end_time_utc = end_time_utc WHERE id = '{expiring}'");
        await Execute("SAVEPOINT before_rollback_check");
        await Execute($"UPDATE gaming_sessions SET allocated_duration_minutes = 120 WHERE id = '{expiring}'");
        await Execute("ROLLBACK TO SAVEPOINT before_rollback_check");
        await using (var check = new NpgsqlCommand("SELECT revision, has_schema_privilege(current_user, current_schema(), 'CREATE'), rolsuper, rolcreatedb, rolcreaterole FROM device_session_revisions CROSS JOIN pg_roles WHERE device_id = @id AND rolname = current_user", conn, tx))
        {
            check.Parameters.AddWithValue("id", device);
            await using var reader = await check.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(7, reader.GetInt64(0));
            for (var i = 1; i < 5; i++) Assert.False(reader.GetBoolean(i));
        }
        await using (var destinationCheck = new NpgsqlCommand("SELECT revision FROM device_session_revisions WHERE device_id = @id", conn, tx))
        {
            destinationCheck.Parameters.AddWithValue("id", destination);
            Assert.Equal(2L, (long)(await destinationCheck.ExecuteScalarAsync())!);
        }
        await Execute("RESET ROLE");
        await tx.RollbackAsync(); // also removes the temporary test role and its grants
    });

    [BranchFoundationFact]
    public Task ExtensionCrossingExpiry_UsesLifecycleServicesAndPreservesPaidLedger() => InScratchSchemaAsync(async db =>
    {
        await db.Database.MigrateAsync();
        var device = Guid.NewGuid(); var session = Guid.NewGuid(); var admin = Guid.NewGuid();
        var deadline = DateTime.UtcNow.AddMinutes(2);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO devices (id, device_code, display_name, registration_status) VALUES ({device}, 'EXPIRY-RACE', 'Expiry race', 'APPROVED');
            INSERT INTO gaming_sessions (id, device_id, customer_name, session_status, applied_rate_name, applied_hourly_rate,
                allocated_duration_minutes, gst_percentage_snapshot, total_amount, start_time_utc, end_time_utc)
            VALUES ({session}, {device}, 'Paid guest', 'ACTIVE', 'Test', 60, 60, 18, 42.50,
                {deadline.AddHours(-1)}, {deadline});
            """);
        await new SystemSettingsRepository(db).SetSettingValueAsync("billing.tax_percent", "18");
        await new SystemSettingsRepository(db).SetSettingValueAsync("billing.tax_method", "\"INCLUSIVE\"");
        if (!await db.SessionRates.AnyAsync(x => x.IsActive))
        {
            db.SessionRates.Add(new SessionRate { Name = "Race rate", HourlyRate = 60, IsActive = true, IsDefault = true });
            await db.SaveChangesAsync();
        }
        var invoice = new SessionInvoice { SessionId = session, InvoiceNumber = $"RACE-{Guid.NewGuid():N}", Subtotal = 36,
            TaxAmount = 6.5m, TaxPercentageSnapshot = 18, TotalAmount = 42.5m, InvoiceStatus = "PAID" };
        db.SessionInvoices.Add(invoice);
        db.SessionPayments.Add(new SessionPayment { SessionId = session, InvoiceId = invoice.Id, Amount = 42.5m });
        await db.SaveChangesAsync();
        async Task<string> Ledger() => System.Text.Json.JsonSerializer.Serialize(new {
            Invoices = await db.Database.SqlQuery<string>($"SELECT COALESCE(jsonb_agg(to_jsonb(i) ORDER BY i.id), '[]'::jsonb)::text AS \"Value\" FROM session_invoices i WHERE i.session_id = {session}").SingleAsync(),
            Payments = await db.Database.SqlQuery<string>($"SELECT COALESCE(jsonb_agg(to_jsonb(p) ORDER BY p.id), '[]'::jsonb)::text AS \"Value\" FROM session_payments p WHERE p.session_id = {session}").SingleAsync()
        });
        var before = await Ledger();
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(ScratchConnectionString(db)).Options;
        await using var extensionDb = new GamingCafeDbContext(options);
        await using var expiryDb = new GamingCafeDbContext(options);
        var repo = new SessionRepository(extensionDb);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gatedPrice = new BarrierPricing(new PricingEngine(repo, new SystemSettingsRepository(extensionDb)), entered, release);
        var extension = new GamingSessionService(repo, new DeviceRepository(extensionDb), gatedPrice, new LogRepository(extensionDb), Mock.Of<IDeviceCommandService>());
        var expiry = new GamingSessionService(new SessionRepository(expiryDb), new DeviceRepository(expiryDb),
            Mock.Of<IPricingEngine>(), new LogRepository(expiryDb), Mock.Of<IDeviceCommandService>());
        deadline = DateTime.UtcNow.AddSeconds(5);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE gaming_sessions SET start_time_utc = {deadline.AddHours(-1)}, end_time_utc = {deadline} WHERE id = {session}");
        var pending = extension.ExtendSessionAsync(session, new ExtendSessionRequestDto { AdditionalMinutes = 15 }, admin);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var wait = deadline - DateTime.UtcNow + TimeSpan.FromMilliseconds(200);
            if (wait > TimeSpan.Zero) await Task.Delay(wait);
            await expiry.SyncSessionTimersAsync();
        }
        finally { release.TrySetResult(); }
        await Assert.ThrowsAsync<SessionConflictException>(() => pending);
        var final = await db.GamingSessions.AsNoTracking().SingleAsync(x => x.Id == session);
        Assert.Equal("COMPLETED", final.SessionStatus);
        Assert.Equal(60, final.AllocatedDurationMinutes);
        Assert.Equal(42.50m, final.TotalAmount);
        Assert.Equal(before, await Ledger());
        Assert.Equal(1, await db.SessionEvents.CountAsync(x => x.SessionId == session && x.EventType == "SESSION_EXPIRED"));
        Assert.Equal(0, await db.SessionEvents.CountAsync(x => x.SessionId == session && x.EventType == "EXTENSION_APPROVED"));

        // Reverse the ordering: hold a real timer's already-read snapshot,
        // commit a paid extension, then let the stale expiry attempt continue.
        var secondDevice = Guid.NewGuid(); var secondSession = Guid.NewGuid();
        db.Users.Add(new User { Id = admin, Username = $"race-{admin:N}", PasswordHash = "unused" });
        await db.SaveChangesAsync();
        var oldDeadline = DateTime.UtcNow.AddSeconds(6);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO devices (id, device_code, display_name, registration_status) VALUES ({secondDevice}, 'EXTEND-WINS', 'Extension race', 'APPROVED');
            INSERT INTO gaming_sessions (id, device_id, customer_name, session_status, applied_rate_name, applied_hourly_rate,
                allocated_duration_minutes, gst_percentage_snapshot, total_amount, start_time_utc, end_time_utc)
            VALUES ({secondSession}, {secondDevice}, 'Paid guest', 'ACTIVE', 'Test', 60, 60, 18, 42.50,
                {oldDeadline.AddHours(-1)}, {oldDeadline});
            """);
        var paidInvoice = new SessionInvoice { SessionId = secondSession, InvoiceNumber = $"RACE-{Guid.NewGuid():N}",
            Subtotal = 36, TaxAmount = 6.5m, TaxPercentageSnapshot = 18, TotalAmount = 42.5m, InvoiceStatus = "PAID" };
        db.SessionInvoices.Add(paidInvoice);
        var paidPayment = new SessionPayment { SessionId = secondSession, InvoiceId = paidInvoice.Id, Amount = 42.5m };
        db.SessionPayments.Add(paidPayment);
        await db.SaveChangesAsync();
        async Task<string> OriginalPaidRows() => System.Text.Json.JsonSerializer.Serialize(new {
            Invoice = await db.Database.SqlQuery<string>($"SELECT to_jsonb(i)::text AS \"Value\" FROM session_invoices i WHERE i.id = {paidInvoice.Id}").SingleAsync(),
            Payment = await db.Database.SqlQuery<string>($"SELECT to_jsonb(p)::text AS \"Value\" FROM session_payments p WHERE p.id = {paidPayment.Id}").SingleAsync()
        });
        var originalPaidRows = await OriginalPaidRows();
        await using var timerDb = new GamingCafeDbContext(options);
        await using var winnerDb = new GamingCafeDbContext(options);
        var realTimerRepo = new SessionRepository(timerDb);
        var timerRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumeTimer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gatedTimerRepo = new Mock<ISessionRepository>();
        gatedTimerRepo.Setup(x => x.GetActiveSessionsAsync(It.IsAny<CancellationToken>())).Returns(async (CancellationToken ct) => {
            var rows = await realTimerRepo.GetActiveSessionsAsync(ct);
            timerRead.TrySetResult();
            await resumeTimer.Task.WaitAsync(ct);
            return rows;
        });
        gatedTimerRepo.Setup(x => x.SaveLifecycleAsync(It.IsAny<GamingSession>(), It.IsAny<SessionEvent>(), It.IsAny<AuditLog?>(), It.IsAny<CancellationToken>()))
            .Returns((GamingSession row, SessionEvent evt, AuditLog? audit, CancellationToken ct) => realTimerRepo.SaveLifecycleAsync(row, evt, audit, ct));
        var timer = new GamingSessionService(gatedTimerRepo.Object, new DeviceRepository(timerDb), Mock.Of<IPricingEngine>(),
            new LogRepository(timerDb), Mock.Of<IDeviceCommandService>());
        var winnerRepo = new SessionRepository(winnerDb);
        var winner = new GamingSessionService(winnerRepo, new DeviceRepository(winnerDb),
            new PricingEngine(winnerRepo, new SystemSettingsRepository(winnerDb)), new LogRepository(winnerDb), Mock.Of<IDeviceCommandService>());
        oldDeadline = DateTime.UtcNow.AddSeconds(6);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE gaming_sessions SET start_time_utc = {oldDeadline.AddHours(-1)}, end_time_utc = {oldDeadline} WHERE id = {secondSession}");
        var timerTask = timer.SyncSessionTimersAsync();
        try
        {
            await timerRead.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var extended = await winner.ExtendSessionAsync(secondSession, new ExtendSessionRequestDto { AdditionalMinutes = 15 }, admin);
            Assert.Equal(75, extended.AllocatedDurationMinutes);
            var oldRemaining = oldDeadline - DateTime.UtcNow + TimeSpan.FromMilliseconds(200);
            if (oldRemaining > TimeSpan.Zero) await Task.Delay(oldRemaining);
        }
        finally { resumeTimer.TrySetResult(); }
        await timerTask;
        gatedTimerRepo.Verify(x => x.SaveLifecycleAsync(It.Is<GamingSession>(row => row.Id == secondSession),
            It.IsAny<SessionEvent>(), It.IsAny<AuditLog?>(), It.IsAny<CancellationToken>()), Times.Once);
        var survived = await db.GamingSessions.AsNoTracking().SingleAsync(x => x.Id == secondSession);
        Assert.Equal("ACTIVE", survived.SessionStatus);
        Assert.Equal(75, survived.AllocatedDurationMinutes);
        Assert.True(survived.EndTimeUtc > DateTime.UtcNow);
        Assert.Equal(1, await db.SessionEvents.CountAsync(x => x.SessionId == secondSession && x.EventType == "EXTENSION_APPROVED"));
        Assert.Equal(0, await db.SessionEvents.CountAsync(x => x.SessionId == secondSession && x.EventType == "SESSION_EXPIRED"));
        Assert.Equal(2, await db.SessionInvoices.CountAsync(x => x.SessionId == secondSession));
        Assert.Equal(1, await db.SessionPayments.CountAsync(x => x.SessionId == secondSession));
        Assert.Equal(originalPaidRows, await OriginalPaidRows());
    });

    [BranchFoundationFact]
    public Task DeviceRevision_ConcurrentTransactionsSerializeUntilCommit() => InScratchSchemaAsync(async db =>
    {
        await db.Database.MigrateAsync();
        var device = Guid.NewGuid(); var first = Guid.NewGuid(); var second = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO devices (id, device_code, display_name, registration_status) VALUES ({device}, 'ORDER-RACE', 'Race', 'APPROVED');
            INSERT INTO gaming_sessions (id, device_id, customer_name, session_status, applied_rate_name,
                applied_hourly_rate, allocated_duration_minutes, gst_percentage_snapshot, total_amount)
            VALUES ({first}, {device}, 'One', 'COMPLETED', 'Test', 60, 60, 18, 42.50),
                   ({second}, {device}, 'Two', 'COMPLETED', 'Test', 60, 60, 18, 42.50);
            """);
        await using var a = new NpgsqlConnection(ScratchConnectionString(db));
        await using var b = new NpgsqlConnection(ScratchConnectionString(db));
        await a.OpenAsync(); await b.OpenAsync();
        await using var txA = await a.BeginTransactionAsync();
        await using var cmdA = new NpgsqlCommand("UPDATE gaming_sessions SET allocated_duration_minutes = 61 WHERE id = @id", a, txA);
        cmdA.Parameters.AddWithValue("id", first);
        await cmdA.ExecuteNonQueryAsync();
        await using var txB = await b.BeginTransactionAsync();
        await using var cmdB = new NpgsqlCommand("UPDATE gaming_sessions SET allocated_duration_minutes = 62 WHERE id = @id", b, txB);
        cmdB.Parameters.AddWithValue("id", second);
        var pending = cmdB.ExecuteNonQueryAsync();
        Assert.NotSame(pending, await Task.WhenAny(pending, Task.Delay(200)));
        await txA.CommitAsync();
        await pending.WaitAsync(TimeSpan.FromSeconds(10));
        await txB.CommitAsync();
        var revision = await db.Database.SqlQuery<long>($"SELECT revision AS \"Value\" FROM device_session_revisions WHERE device_id = {device}").SingleAsync();
        Assert.Equal(4, revision);
    });

    [BranchFoundationFact]
    public Task OrderedSnapshot_ReadsSessionAndIdleWithCommittedWatermark() => InScratchSchemaAsync(async db =>
    {
        await db.Database.MigrateAsync();
        var device = Guid.NewGuid(); var session = Guid.NewGuid(); var invoice = Guid.NewGuid(); var thumb = new string('D', 64);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO devices (id, device_code, display_name, registration_status) VALUES ({device}, 'ORDERED', 'Ordered', 'APPROVED');
            INSERT INTO gaming_sessions (id, device_id, customer_name, session_status, applied_rate_name,
                applied_hourly_rate, allocated_duration_minutes, gst_percentage_snapshot, total_amount, start_time_utc, end_time_utc)
            VALUES ({session}, {device}, 'Guest', 'ACTIVE', 'Test', 60, 60, 18, 42.50, now(), now() + interval '1 hour');
            INSERT INTO session_invoices (id, session_id, invoice_number, subtotal, total_amount)
                VALUES ({invoice}, {session}, 'SNAPSHOT-TEST', 42.50, 42.50);
            INSERT INTO session_payments (invoice_id, session_id, amount, idempotency_key)
                VALUES ({invoice}, {session}, 42.50, 'snapshot-test-payment');
            """);
        var approved = new Device { Id = device, RegistrationStatus = "APPROVED", Credentials =
            [new DeviceCredential { CertificateThumbprint = thumb, CredentialStatus = "ACTIVE" }] };
        var repo = new Mock<IDeviceRepository>();
        repo.Setup(x => x.GetByIdAsync(device, It.IsAny<CancellationToken>())).ReturnsAsync(approved);
        var context = new Mock<HubCallerContext>();
        context.Setup(x => x.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(new[]
            { new Claim("device_id", device.ToString()), new Claim("thumbprint", thumb) }, "test")));
        var hub = new AgentHub(repo.Object, Mock.Of<ICommandRepository>(), Mock.Of<ILogRepository>(),
            Mock.Of<IDeviceCommandService>(), NullLogger<AgentHub>.Instance, db: db) { Context = context.Object };
        var active = await hub.GetOrderedSessionSnapshot();
        Assert.Equal(1, active.DeviceRevision);
        Assert.Equal(1, active.SessionRevision);
        Assert.Equal(session, active.Session!.SessionId);
        Assert.InRange(active.Session.RemainingSeconds, 3500, 3600);
        for (var i = 0; i < 3; i++) Assert.Equal(active.DeviceRevision, (await hub.GetOrderedSessionSnapshot()).DeviceRevision);
        Assert.Equal(1, await db.Database.SqlQuery<long>($"SELECT COUNT(*) AS \"Value\" FROM session_invoices WHERE session_id = {session}").SingleAsync());
        Assert.Equal(1, await db.Database.SqlQuery<long>($"SELECT COUNT(*) AS \"Value\" FROM session_payments WHERE session_id = {session}").SingleAsync());
        Assert.Equal(42.50m, await db.Database.SqlQuery<decimal>($"SELECT total_amount AS \"Value\" FROM session_invoices WHERE id = {invoice}").SingleAsync());
        Assert.Equal(42.50m, await db.Database.SqlQuery<decimal>($"SELECT amount AS \"Value\" FROM session_payments WHERE invoice_id = {invoice}").SingleAsync());
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE gaming_sessions SET session_status = 'COMPLETED' WHERE id = {session}");
        var idle = await hub.GetOrderedSessionSnapshot();
        Assert.Equal(2, idle.DeviceRevision);
        Assert.Null(idle.Session);
    });

    [BranchFoundationFact]
    public Task DeviceSessionRevision_TracksTransfersAndRollbacks() => InScratchSchemaAsync(async db =>
    {
        await db.GetService<IMigrator>().MigrateAsync(SessionRevision);
        var first = Guid.NewGuid(); var second = Guid.NewGuid(); var session = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO devices (id, device_code, display_name, registration_status) VALUES
                ({first}, 'REV-A', 'Revision A', 'APPROVED'), ({second}, 'REV-B', 'Revision B', 'APPROVED');
            INSERT INTO gaming_sessions (id, device_id, customer_name, session_status, applied_rate_name,
                applied_hourly_rate, allocated_duration_minutes, gst_percentage_snapshot, total_amount)
            VALUES ({session}, {first}, 'Guest', 'COMPLETED', 'Test', 60, 60, 18, 42.50);
            """);
        await db.Database.MigrateAsync();
        async Task<long> Revision(Guid device) => await db.Database.SqlQuery<long>($"SELECT revision AS \"Value\" FROM device_session_revisions WHERE device_id = {device}").SingleAsync();
        Assert.Equal(0, await Revision(first));
        Assert.Equal(0, await Revision(second));
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE gaming_sessions SET allocated_duration_minutes = 90 WHERE id = {session}");
        Assert.Equal(1, await Revision(first));
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE gaming_sessions SET allocated_duration_minutes = 100 WHERE id = {session}");
            await tx.RollbackAsync();
        }
        Assert.Equal(1, await Revision(first));
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE gaming_sessions SET device_id = {second} WHERE id = {session}");
        Assert.Equal(2, await Revision(first));
        Assert.Equal(1, await Revision(second));
    });

    [BranchFoundationFact]
    public Task SessionRevision_UpgradePreservesRowsAndRollsBackWithTransition() => InScratchSchemaAsync(async db =>
    {
        await db.GetService<IMigrator>().MigrateAsync(CommandObservation);
        var deviceId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO devices (id, device_code, display_name, registration_status)
                VALUES ({deviceId}, 'REVISION-TEST', 'Revision PC', 'APPROVED');
            INSERT INTO gaming_sessions (id, device_id, customer_name, session_status, applied_rate_name,
                applied_hourly_rate, allocated_duration_minutes, gst_percentage_snapshot, total_amount)
                VALUES ({sessionId}, {deviceId}, 'Revision Guest', 'COMPLETED', 'Test', 60, 60, 18, 42.50);
            """);
        await db.Database.MigrateAsync();
        var conn = db.Database.GetDbConnection();
        async Task<long> ReadRevision()
        {
            await using var command = conn.CreateCommand();
            command.CommandText = $"SELECT session_revision FROM gaming_sessions WHERE id = '{sessionId}'";
            return (long)(await command.ExecuteScalarAsync())!;
        }
        Assert.Equal(1, await ReadRevision());
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE gaming_sessions SET allocated_duration_minutes = 90 WHERE id = {sessionId}");
        Assert.Equal(2, await ReadRevision());
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE gaming_sessions SET notes = 'unchanged entitlement' WHERE id = {sessionId}");
        Assert.Equal(2, await ReadRevision());
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE gaming_sessions SET allocated_duration_minutes = 120 WHERE id = {sessionId}");
            await tx.RollbackAsync();
        }
        Assert.Equal(2, await ReadRevision());
        Assert.Equal(42.50m, await db.Database.SqlQuery<decimal>($"SELECT total_amount AS \"Value\" FROM gaming_sessions WHERE id = {sessionId}").SingleAsync());
    });

    [BranchFoundationFact]
    public Task FreshInstall_UsesPackagedSchemaAndApprovalTrigger() => InScratchSchemaAsync(async db =>
    {
        await db.Database.MigrateAsync();
        Assert.Equal(ExpectedAllMigrations, await db.Database.GetAppliedMigrationsAsync());
        await using (var command = db.Database.GetDbConnection().CreateCommand())
        {
            command.CommandText = "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'device_commands'::regclass AND conname = 'device_commands_command_status_check'";
            var definition = (string)(await command.ExecuteScalarAsync())!;
            Assert.Contains("SCHEDULED", definition);
            Assert.Contains("UNKNOWN", definition);
            Assert.Contains("EXPIRED", definition);
        Assert.True(await db.Database.SqlQueryRaw<bool>("SELECT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'device_commands' AND column_name = 'result_payload') AS \"Value\"").SingleAsync());
        }
        await AssertApprovalTriggerAsync(db);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    });

    [BranchFoundationFact]
    public Task SessionOperationMigration_EnforcesScopedKeyAndCanBeReapplied() => InScratchSchemaAsync(async db =>
    {
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(SessionTransferEvent);
        await migrator.MigrateAsync(SessionOperationIdempotency);
        var caller = Guid.NewGuid();
        var otherCaller = Guid.NewGuid();
        Task InsertAsync(Guid user, string operation) => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO session_operations
                (caller_id, operation, idempotency_key, request_fingerprint, status_code, response_body, created_at_utc)
            VALUES ({user}, {operation}, 'same-key', repeat('A', 64), 200, 'null', now())
            """);
        await InsertAsync(caller, "start");
        await InsertAsync(otherCaller, "start");
        await InsertAsync(caller, "pause");
        var conflict = await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(caller, "start"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, conflict.SqlState);
        Assert.Equal("pk_session_operations", conflict.ConstraintName);
        await migrator.MigrateAsync(SessionTransferEvent);
        Assert.False(await db.Database.SqlQueryRaw<bool>(
            "SELECT to_regclass('session_operations') IS NOT NULL AS \"Value\"").SingleAsync());
        await migrator.MigrateAsync(SessionOperationIdempotency);
        Assert.Empty(await db.Set<SessionOperation>().ToListAsync());
        await InsertAsync(caller, "start");
        Assert.Single(await db.Set<SessionOperation>().ToListAsync());
    });

    [BranchFoundationFact]
    public Task FinalizationMigrationPreservesLedgerAndEnforcesUniqueness() => InScratchSchemaAsync(async db =>
    {
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(DurableSessionCompletionLock);
        var device = Guid.NewGuid();
        var session = Guid.NewGuid();
        var invoice = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO devices (id, device_code, display_name, registration_status)
            VALUES ({device}, 'TASK6-HISTORY', 'Task 6 historical PC', 'APPROVED');
            INSERT INTO gaming_sessions (id, device_id, customer_name, session_status, applied_rate_name,
                applied_hourly_rate, allocated_duration_minutes, gst_percentage_snapshot, total_amount)
            VALUES ({session}, {device}, 'Historical Guest', 'COMPLETED', 'Standard', 60, 60, 18, 42.50);
            INSERT INTO session_events (session_id, device_id, event_type) VALUES ({session}, {device}, 'SESSION_TERMINATED');
            INSERT INTO session_invoices (id, session_id, invoice_number, subtotal, total_amount, invoice_status)
            VALUES ({invoice}, {session}, 'TASK6-HISTORICAL', 42.50, 42.50, 'PAID');
            INSERT INTO session_payments (invoice_id, session_id, amount, payment_status, idempotency_key)
            VALUES ({invoice}, {session}, 42.50, 'PAID', 'task6-upgrade-payment');
            """);
        Task<string> LedgerAsync() => db.Database.SqlQuery<string>($"""
            SELECT (to_jsonb(i)::text || to_jsonb(p)::text) AS "Value"
            FROM session_invoices i JOIN session_payments p ON p.invoice_id = i.id WHERE i.id = {invoice}
            """).SingleAsync();
        Task InsertAsync() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO session_invoice_finalizations (id, session_id, session_event_id, terminal_status,
                reason, completed_at_utc, finalized_at_utc, billing_policy, invoice_ids, correlation_id)
            SELECT {Guid.NewGuid()}, {session}, id, 'COMPLETED', 'TEST', now(), now(), 'purchased-duration-v1',
                ARRAY[{invoice}]::uuid[], {Guid.NewGuid()} FROM session_events WHERE session_id = {session}
            """);
        var before = await LedgerAsync();
        await migrator.MigrateAsync(SessionInvoiceFinalization);
        Assert.Equal(before, await LedgerAsync());
        Assert.Equal(0L, await db.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM session_invoice_finalizations").SingleAsync());
        await migrator.MigrateAsync(DurableSessionCompletionLock);
        Assert.Equal(before, await LedgerAsync());
        await migrator.MigrateAsync(SessionInvoiceFinalization);
        Assert.Equal(before, await LedgerAsync());
        Assert.Equal(0L, await db.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM session_invoice_finalizations").SingleAsync());
        await InsertAsync();
        var conflict = await Assert.ThrowsAsync<PostgresException>(() => InsertAsync());
        Assert.Equal("uq_session_invoice_finalizations_session", conflict.ConstraintName);
        var downgrade = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(DurableSessionCompletionLock));
        Assert.Contains("would discard session invoice finalization history", downgrade.MessageText);
        Assert.Equal(before, await LedgerAsync());
    });

    [BranchFoundationFact]
    public Task Upgrade_PreservesInitialHistoryAndBackfillsExistingRows() => VerifyUpgradeAsync(adoptManualStages: false);

    [BranchFoundationFact]
    public Task Upgrade_AdoptsPreviouslyAppliedSqlWithoutChangingStationAssignments() => VerifyUpgradeAsync(adoptManualStages: true);

    [BranchFoundationFact]
    public Task Upgrade_AdoptsScriptOnlyDatabaseWithoutCreatingDuplicateRows() =>
        VerifyUpgradeAsync(adoptManualStages: true, hasInitialHistory: false);

    [BranchFoundationFact]
    public Task Upgrade_RefusesAnIncompleteExistingStationStage() => InScratchSchemaAsync(async db =>
    {
        await db.GetService<IMigrator>().MigrateAsync(Branch);
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE stations (id uuid PRIMARY KEY);");
        var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync());
        Assert.Contains("Incomplete existing schema", error.MessageText);
        Assert.Equal(new[] { Initial, Branch, PricingSnapshotAndQuotes }, await db.Database.GetAppliedMigrationsAsync());
    });

    private static Task VerifyUpgradeAsync(bool adoptManualStages, bool hasInitialHistory = true) => InScratchSchemaAsync(async db =>
    {
        await db.GetService<IMigrator>().MigrateAsync(Initial);
        var historical = Guid.NewGuid();
        var resubmitted = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO devices (id, device_code, display_name, registration_status)
                VALUES ({historical}, 'HISTORICAL', 'Historical PC', 'APPROVED'),
                       ({resubmitted}, 'RESUBMITTED', 'Resubmitted PC', 'PENDING');
            INSERT INTO device_credentials (device_id, certificate_thumbprint, credential_status)
                VALUES ({resubmitted}, repeat('A',64), 'PENDING');
            INSERT INTO audit_logs (action, target_type, target_id)
                VALUES ('DEVICE_REJECTED', 'Device', {resubmitted});
            INSERT INTO gaming_sessions (device_id, customer_name, session_status, applied_rate_name,
                applied_hourly_rate, allocated_duration_minutes, gst_percentage_snapshot, total_amount)
                VALUES ({historical}, 'Historical Guest', 'COMPLETED', 'Standard', 60, 60, 18, 42.50);
            """);
        if (adoptManualStages)
        {
            foreach (var file in new[] { "06_branch_foundation.sql", "07_stations.sql" })
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "BranchFoundation", file));
                await command.ExecuteNonQueryAsync();
            }
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE stations SET display_name = 'Operator override' WHERE device_id = {historical}");
        }
        if (!hasInitialHistory)
            await db.Database.ExecuteSqlRawAsync("""DROP TABLE "__EFMigrationsHistory";""");
        var expectedHistory = hasInitialHistory ? new[] { Initial } : Array.Empty<string>();
        Assert.Equal(expectedHistory, await db.Database.GetAppliedMigrationsAsync());

        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();

        Assert.Equal(ExpectedAllMigrations, await db.Database.GetAppliedMigrationsAsync());
        var session = await db.GamingSessions.SingleAsync(row => row.DeviceId == historical);
        Assert.Equal(42.50m, session.TotalAmount);
        Assert.Equal(historical, session.StationId);
        var station = await db.Stations.SingleAsync(row => row.Id == session.StationId);
        Assert.Equal(historical, station.DeviceId);
        Assert.Equal(adoptManualStages ? "Operator override" : "Historical PC", station.DisplayName);
        var device = await db.Devices.Include(row => row.Credentials).SingleAsync(row => row.Id == resubmitted);
        Assert.Equal(2, device.EnrollmentRevision);
        Assert.Equal(new string('A', 64), Assert.Single(device.Credentials).CertificateThumbprint);
        Assert.Single(await db.AuditLogs.Where(row => row.TargetId == resubmitted).ToListAsync());
        await AssertApprovalTriggerAsync(db);
    });

    private static async Task AssertApprovalTriggerAsync(GamingCafeDbContext db)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO devices (id, device_code, display_name, registration_status)
                VALUES ({id}, 'APPROVAL-TRIGGER', 'Approval trigger test', 'PENDING');
            """);
        Assert.Equal(1, (await db.Devices.SingleAsync(device => device.Id == id)).EnrollmentRevision);
        Assert.False(await db.Stations.AnyAsync(station => station.DeviceId == id));
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE devices SET registration_status = 'APPROVED' WHERE id = {id}");
        Assert.True(await db.Stations.AnyAsync(station => station.DeviceId == id));
    }

    private static string ScratchConnectionString(GamingCafeDbContext db)
    {
        // Npgsql redacts passwords from an already-open connection. Rebuild
        // from the isolated test input, retaining this test's scratch schema.
        var active = new NpgsqlConnectionStringBuilder(db.Database.GetDbConnection().ConnectionString);
        var config = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(BranchFoundationMigrationTests.ConnectionVariable)!);
        Assert.Contains(config.Host, new[] { "127.0.0.1", "localhost" });
        Assert.StartsWith("gcms_branch_stage1_test_", config.Database, StringComparison.Ordinal);
        Assert.StartsWith("packaged_test_", active.SearchPath, StringComparison.Ordinal);
        config.SearchPath = active.SearchPath;
        config.Pooling = false;
        return config.ConnectionString;
    }

    private static async Task InScratchSchemaAsync(Func<GamingCafeDbContext, Task> check)
    {
        var config = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(BranchFoundationMigrationTests.ConnectionVariable)!);
        Assert.Contains(config.Host, new[] { "127.0.0.1", "localhost" });
        Assert.StartsWith("gcms_branch_stage1_test_", config.Database, StringComparison.Ordinal);
        var schema = $"packaged_test_{Guid.NewGuid():N}";
        config.Pooling = false;
        config.SearchPath = schema;
        await using var connection = new NpgsqlConnection(config.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE SCHEMA {schema}";
        await command.ExecuteNonQueryAsync();
        try
        {
            var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(connection).Options;
            await using var db = new GamingCafeDbContext(options);
            await check(db);
        }
        finally
        {
            command.CommandText = $"DROP SCHEMA {schema} CASCADE";
            await command.ExecuteNonQueryAsync();
        }
    }
}
