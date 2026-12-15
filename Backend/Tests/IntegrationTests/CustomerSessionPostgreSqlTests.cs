using System.Net;
using System.Net.Http.Json;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace GamingCafe.IntegrationTests;

/// <summary>
/// A signed-in customer starts a paid session on their station from the prepaid wallet, through the real application
/// wiring (pricing with tax, reservation protection, session start, invoice, wallet ledger) on an isolated database.
/// </summary>
public sealed class CustomerSessionPostgreSqlTests
{
    private sealed record Ctx(WebApplicationFactory<Program> Factory, Guid Device, Guid Customer, Guid OtherCustomer, Guid Package, Guid Staff);

    private static async Task WithAppAsync(Func<Ctx, Task> body)
    {
        var expected = Environment.GetEnvironmentVariable("GAMINGCAFE_TEST_TARGET_DATABASE");
        var settings = new NpgsqlConnectionStringBuilder(DatabaseTargetGuard.ValidateIsolatedTestConnection(
            Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"), expected, hasExpectedDatabaseEnvVar: true));
        Assert.True(settings.Host is "localhost" or "127.0.0.1" or "::1");
        var databaseName = DatabaseTargetGuard.ValidateTargetDatabaseName($"gcms_custsession_test_{Guid.NewGuid():N}");
        var isolated = new NpgsqlConnectionStringBuilder(settings.ConnectionString) { Database = databaseName, Pooling = false };
        await using var provisioning = new NpgsqlConnection(settings.ConnectionString);
        await provisioning.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {databaseName} TEMPLATE template0", provisioning) { CommandTimeout = 120 })
            await create.ExecuteNonQueryAsync();
        try
        {
            var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(isolated.ConnectionString).Options;
            await using (var migrate = new GamingCafeDbContext(options)) { migrate.Database.SetCommandTimeout(120); await migrate.Database.MigrateAsync(); }
            using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
            {
                host.UseEnvironment("Development");
                host.UseSetting("ConnectionStrings:DefaultConnection", isolated.ConnectionString);
                host.ConfigureServices(services => services.RemoveAll<IHostedService>());
            });
            Guid device, customer, other, package, staff;
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
                var admin = await IntegrationTestUser.CreateAsync(db);
                staff = admin.Id;
                var pc = new Device { DeviceCode = $"CS-{Guid.NewGuid():N}"[..16], DisplayName = "PC 1", RegistrationStatus = "APPROVED" };
                var c1 = new Customer { CustomerCode = $"CUST-{Guid.NewGuid():N}", Name = "Wallet Player", Phone = "+919000000011" };
                var c2 = new Customer { CustomerCode = $"CUST-{Guid.NewGuid():N}", Name = "Booker", Phone = "+919000000012" };
                var p = new SessionPackage { Name = "1 Hour", DurationMinutes = 60, Price = 100, IsActive = true };
                db.Devices.Add(pc); db.Customers.AddRange(c1, c2); db.SessionPackages.Add(p);
                await db.SaveChangesAsync();
                var systemSettings = scope.ServiceProvider.GetRequiredService<ISystemSettingsRepository>();
                await systemSettings.SetSettingValueAsync("billing.tax_percent", "18");
                await systemSettings.SetSettingValueAsync("billing.tax_method", "\"INCLUSIVE\"");
                var wallets = scope.ServiceProvider.GetRequiredService<CustomerWalletService>();
                await wallets.ProvisionWalletAsync(c1.Id, "INR", staff);
                await wallets.TopUpCashAsync(c1.Id, 250m, "seed-topup-1", staff, reason: "test");
                (device, customer, other, package) = (pc.Id, c1.Id, c2.Id, p.Id);
            }
            // The station's Agent is connected (a paid start is refused for an offline PC).
            factory.Services.GetRequiredService<DeviceConnectionTracker>().Add(AgentConnection, device);
            await body(new Ctx(factory, device, customer, other, package, staff));
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {databaseName} WITH (FORCE)", provisioning) { CommandTimeout = 120 };
            await drop.ExecuteNonQueryAsync();
        }
    }

    private const string AgentConnection = "agent-test-connection";

    private static async Task<T> InScopeAsync<T>(Ctx ctx, Func<IServiceProvider, Task<T>> action)
    {
        using var scope = ctx.Factory.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    [Fact]
    public Task WalletPaidStart_ChargesOnce_StartsTheSession_AndARetryReturnsTheSameSession() => WithAppAsync(async ctx =>
    {
        var offers = await InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().GetOffersAsync(ctx.Device, ctx.Customer));
        var offer = offers.Packages.Single(p => p.PackageId == ctx.Package); // migrations also seed default packages
        Assert.True(offer.Available);
        Assert.Equal(250m, offers.WalletBalance);

        var started = await InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().StartAsync(ctx.Device, ctx.Customer, ctx.Package, "click-0001-abcd"));
        Assert.False(started.AlreadyStarted);
        Assert.Equal(offer.Price, started.Charged);
        Assert.Equal(250m - offer.Price, started.WalletBalance);
        var retry = await InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().StartAsync(ctx.Device, ctx.Customer, ctx.Package, "click-0001-abcd"));
        Assert.True(retry.AlreadyStarted);
        Assert.Equal(started.SessionId, retry.SessionId);
        Assert.Equal(started.WalletBalance, retry.WalletBalance); // charged once

        await InScopeAsync(ctx, async sp =>
        {
            var db = sp.GetRequiredService<GamingCafeDbContext>();
            var session = await db.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == started.SessionId);
            Assert.Equal("ACTIVE", session.SessionStatus);
            Assert.Equal("WALLET", session.PaymentMethod);
            Assert.Equal(CustomerSessionService.SelfServiceActorId, session.CreatedByUserId);
            Assert.Equal(1, await db.SessionPayments.CountAsync(p => p.SessionId == started.SessionId && p.PaymentMethod == "WALLET" && p.PaymentStatus == "PAID"));
            var actor = await db.Users.AsNoTracking().SingleAsync(u => u.Id == CustomerSessionService.SelfServiceActorId);
            Assert.False(actor.IsActive); // the self-service actor can never sign in
            return 0;
        });

        var busy = await InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().GetOffersAsync(ctx.Device, ctx.Customer));
        Assert.All(busy.Packages, p => Assert.False(p.Available)); // a session is already running
    });

    [Fact]
    public Task InsufficientBalanceOrAComingReservation_MakesThePackageUnavailable_AndNothingStarts() => WithAppAsync(async ctx =>
    {
        // The other customer has no wallet: nothing can be bought.
        var poor = await InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().GetOffersAsync(ctx.Device, ctx.OtherCustomer));
        Assert.Contains("Recharge", poor.Packages.Single(p => p.PackageId == ctx.Package).UnavailableReason);
        var refused = await Assert.ThrowsAsync<CustomerAuthException>(() =>
            InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().StartAsync(ctx.Device, ctx.OtherCustomer, ctx.Package, "click-poor-0001")));
        Assert.Equal("package_unavailable", refused.Code);

        // A confirmed booking by someone else in 30 minutes: a 60-minute package does not fit (5 minutes preparation).
        await InScopeAsync(ctx, async sp =>
        {
            var bookings = sp.GetRequiredService<BookingService>();
            var b = await bookings.CreateBookingAsync(ctx.OtherCustomer, ctx.Device, DateTime.UtcNow.AddMinutes(30), 60, null, ctx.Staff);
            await bookings.ConfirmBookingAsync(b.Id, ctx.Staff);
            return 0;
        });
        var offers = await InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().GetOffersAsync(ctx.Device, ctx.Customer));
        Assert.InRange(offers.MaxMinutesBeforeReservation!.Value, 23, 25);
        Assert.Contains("reserved soon", offers.Packages.Single(p => p.PackageId == ctx.Package).UnavailableReason);
        Assert.All(offers.Packages.Where(p => p.DurationMinutes > offers.MaxMinutesBeforeReservation), p => Assert.False(p.Available));
        Assert.DoesNotContain("Booker", offers.Restriction); // never reveals who booked
        await Assert.ThrowsAsync<CustomerAuthException>(() =>
            InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().StartAsync(ctx.Device, ctx.Customer, ctx.Package, "click-booked-01")));
        await InScopeAsync(ctx, async sp =>
        {
            var db = sp.GetRequiredService<GamingCafeDbContext>();
            Assert.Equal(0, await db.GamingSessions.CountAsync());
            Assert.Equal(250m, (await sp.GetRequiredService<CustomerWalletService>().GetWalletStatusAsync(ctx.Customer)).Balance);
            return 0;
        });
    });

    [Fact]
    public Task WalletPaymentFailure_CancelsTheNewSession_AndChargesNothing() => WithAppAsync(async ctx =>
    {
        // Freeze the wallet: the offer still shows (balance is enough) but the ledger refuses the debit.
        await InScopeAsync(ctx, async sp =>
        {
            var db = sp.GetRequiredService<GamingCafeDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE customer_wallets SET status = 'FROZEN' WHERE customer_id = {ctx.Customer}");
            return 0;
        });
        var error = await Assert.ThrowsAsync<CustomerAuthException>(() =>
            InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().StartAsync(ctx.Device, ctx.Customer, ctx.Package, "click-frozen-01")));
        Assert.Equal("payment_failed", error.Code);
        await InScopeAsync(ctx, async sp =>
        {
            var db = sp.GetRequiredService<GamingCafeDbContext>();
            var session = await db.GamingSessions.AsNoTracking().SingleAsync();
            Assert.Equal("CANCELLED", session.SessionStatus);                 // access withdrawn
            Assert.Equal(0, await db.SessionPayments.CountAsync(p => p.PaymentStatus == "PAID"));
            Assert.Equal(250m, (await sp.GetRequiredService<CustomerWalletService>().GetWalletStatusAsync(ctx.Customer)).Balance);
            return 0;
        });
    });

    // ---- P0: a paid session must be confirmed unlocked, or refunded once and cancelled ----

    private static Task<CustomerSessionStarted> StartAsync(Ctx ctx, string key = "click-activation-01") =>
        InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().StartAsync(ctx.Device, ctx.Customer, ctx.Package, key));

    private static Task<int> ReconcileAsync(Ctx ctx, DateTime? now = null) =>
        InScopeAsync(ctx, sp => sp.GetRequiredService<SessionActivationReconciler>().ReconcileAsync(now));

    private static Task<SessionActivation> ActivationAsync(Ctx ctx, Guid sessionId) =>
        InScopeAsync(ctx, sp => sp.GetRequiredService<GamingCafeDbContext>().SessionActivations.AsNoTracking().SingleAsync(a => a.SessionId == sessionId));

    private static Task<DeviceCommand> UnlockCommandAsync(Ctx ctx) =>
        InScopeAsync(ctx, sp => sp.GetRequiredService<GamingCafeDbContext>().DeviceCommands.AsNoTracking()
            .SingleAsync(c => c.DeviceId == ctx.Device && c.CommandType == "UNLOCK" && c.RequestedBy == CustomerSessionService.SelfServiceActorId));

    private static Task SetUnlockStatusAsync(Ctx ctx, string status) => InScopeAsync(ctx, async sp =>
    {
        var db = sp.GetRequiredService<GamingCafeDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE device_commands SET command_status = {status}, completed_at = now() WHERE device_id = {ctx.Device} AND command_type = 'UNLOCK'");
        return 0;
    });

    private static Task<(decimal Balance, int Refunds, string SessionStatus, int Locks, int Audits)> MoneyAsync(Ctx ctx, Guid sessionId) => InScopeAsync(ctx, async sp =>
    {
        var db = sp.GetRequiredService<GamingCafeDbContext>();
        var balance = (await sp.GetRequiredService<CustomerWalletService>().GetWalletStatusAsync(ctx.Customer)).Balance;
        var refunds = await db.SessionPayments.CountAsync(p => p.SessionId == sessionId && p.PaymentType == "REFUND");
        var status = await db.GamingSessions.Where(s => s.Id == sessionId).Select(s => s.SessionStatus).SingleAsync();
        var locks = await db.DeviceCommands.CountAsync(c => c.DeviceId == ctx.Device && c.CommandType == "LOCK");
        var audits = await db.AuditLogs.CountAsync(a => a.TargetId == sessionId && a.Action == "SESSION_ACTIVATION_FAILED_REFUNDED");
        return (balance, refunds, status, locks, audits);
    });

    [Fact]
    public Task AgentOffline_IsRefusedBeforeAnyCharge() => WithAppAsync(async ctx =>
    {
        ctx.Factory.Services.GetRequiredService<DeviceConnectionTracker>().Remove(AgentConnection, out _);
        var error = await Assert.ThrowsAsync<CustomerAuthException>(() => StartAsync(ctx));
        Assert.Equal("station_offline", error.Code);
        await InScopeAsync(ctx, async sp =>
        {
            var db = sp.GetRequiredService<GamingCafeDbContext>();
            Assert.Equal(0, await db.GamingSessions.CountAsync());
            Assert.Equal(250m, (await sp.GetRequiredService<CustomerWalletService>().GetWalletStatusAsync(ctx.Customer)).Balance);
            return 0;
        });
    });

    [Fact]
    public Task ConfirmedUnlock_ActivatesTheSession_WithoutAnyRefund() => WithAppAsync(async ctx =>
    {
        var started = await StartAsync(ctx);
        Assert.Equal("ACTIVATING", started.ActivationStatus);
        var pending = await ActivationAsync(ctx, started.SessionId);
        Assert.Equal("PENDING_UNLOCK", pending.Status);
        Assert.Equal(started.Charged, pending.Amount);

        Assert.Equal(0, await ReconcileAsync(ctx)); // nothing confirmed yet, deadline not reached: keep waiting
        await SetUnlockStatusAsync(ctx, "SUCCEEDED");
        Assert.Equal(1, await ReconcileAsync(ctx));

        var activation = await ActivationAsync(ctx, started.SessionId);
        Assert.Equal("ACTIVE", activation.Status);
        Assert.Equal((await UnlockCommandAsync(ctx)).Id, activation.UnlockCommandId);
        var money = await MoneyAsync(ctx, started.SessionId);
        Assert.Equal(250m - started.Charged, money.Balance);
        Assert.Equal(0, money.Refunds);
        Assert.Equal("ACTIVE", money.SessionStatus);
        var view = await InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().GetActivationAsync(ctx.Device, started.SessionId));
        Assert.Equal("ACTIVE", view!.Status);
        var replay = await StartAsync(ctx); // a retry reports the outcome and starts nothing new
        Assert.True(replay.AlreadyStarted);
        Assert.Equal("ACTIVE", replay.ActivationStatus);
    });

    [Fact]
    public Task FailedUnlock_RefundsExactlyOnce_CancelsTheSession_AndLocksThePc_EvenIfALateSuccessArrives() => WithAppAsync(async ctx =>
    {
        var started = await StartAsync(ctx);
        await SetUnlockStatusAsync(ctx, "FAILED");
        Assert.Equal(1, await ReconcileAsync(ctx));
        Assert.Equal(0, await ReconcileAsync(ctx)); // duplicate pass: nothing more happens

        var money = await MoneyAsync(ctx, started.SessionId);
        Assert.Equal(250m, money.Balance);           // full refund
        Assert.Equal(1, money.Refunds);              // exactly once
        Assert.Equal("CANCELLED", money.SessionStatus);
        Assert.True(money.Locks >= 1);               // the cancellation queued a LOCK for the station
        Assert.Equal(1, money.Audits);
        var activation = await ActivationAsync(ctx, started.SessionId);
        Assert.Equal("REFUNDED", activation.Status);
        var notices = await InScopeAsync(ctx, sp => sp.GetRequiredService<GamingCafeDbContext>().NotificationOutbox.AsNoTracking()
            .Where(o => o.EventType == "SESSION_ACTIVATION_FAILED").Select(o => o.PayloadJson).ToListAsync());
        Assert.Single(notices, n => n.Contains(started.SessionId.ToString())); // staff are told

        // A late "unlocked" acknowledgement changes nothing: still cancelled, still refunded once.
        await SetUnlockStatusAsync(ctx, "SUCCEEDED");
        Assert.Equal(0, await ReconcileAsync(ctx));
        var after = await MoneyAsync(ctx, started.SessionId);
        Assert.Equal((250m, 1, "CANCELLED"), (after.Balance, after.Refunds, after.SessionStatus));
        Assert.Equal("REFUNDED", (await ActivationAsync(ctx, started.SessionId)).Status);

        // The customer retries the same purchase: the same (cancelled) session is reported, nothing is charged or started.
        var retry = await StartAsync(ctx);
        Assert.True(retry.AlreadyStarted);
        Assert.Equal(started.SessionId, retry.SessionId);
        Assert.Equal("REFUNDED", retry.ActivationStatus);
        Assert.Equal(250m, retry.WalletBalance);
        var view = await InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().GetActivationAsync(ctx.Device, started.SessionId));
        Assert.Equal("REFUNDED", view!.Status);
        Assert.Equal(started.Charged, view.RefundedAmount);
        Assert.Null(await InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().GetActivationAsync(Guid.NewGuid(), started.SessionId))); // other stations cannot read it
    });

    [Fact]
    public Task LostAcknowledgement_WaitsUntilTheDeadline_ThenRefundsAndCancelsTheWaitingUnlock() => WithAppAsync(async ctx =>
    {
        var started = await StartAsync(ctx);
        var activation = await ActivationAsync(ctx, started.SessionId);
        Assert.Equal(0, await ReconcileAsync(ctx, activation.DeadlineUtc.AddSeconds(-1))); // a delayed ack is still accepted
        Assert.Equal("PENDING_UNLOCK", (await ActivationAsync(ctx, started.SessionId)).Status);
        await SetUnlockStatusAsync(ctx, "PENDING"); // the Agent never picked it up

        Assert.Equal(1, await ReconcileAsync(ctx, activation.DeadlineUtc.AddSeconds(1)));
        var money = await MoneyAsync(ctx, started.SessionId);
        Assert.Equal((250m, 1, "CANCELLED"), (money.Balance, money.Refunds, money.SessionStatus));
        Assert.Equal("CANCELLED", (await UnlockCommandAsync(ctx)).CommandStatus); // can never run later
        Assert.Equal("REFUNDED", (await ActivationAsync(ctx, started.SessionId)).Status);
    });

    [Fact]
    public Task ConcurrentReconcilers_RefundOnlyOnce() => WithAppAsync(async ctx =>
    {
        var started = await StartAsync(ctx);
        await SetUnlockStatusAsync(ctx, "EXPIRED");
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => ReconcileAsync(ctx))));
        Assert.Equal(1, results.Sum());
        var money = await MoneyAsync(ctx, started.SessionId);
        Assert.Equal((250m, 1, "CANCELLED", 1), (money.Balance, money.Refunds, money.SessionStatus, money.Audits));
    });

    [Fact]
    public Task RestartAfterRefundCommitted_IsRecordedAsRefunded_NotRefundedAgain() => WithAppAsync(async ctx =>
    {
        var started = await StartAsync(ctx);
        var activation = await ActivationAsync(ctx, started.SessionId);
        // The previous process refunded and cancelled, then stopped before recording the outcome.
        await InScopeAsync(ctx, async sp =>
        {
            await sp.GetRequiredService<CustomerWalletService>().RefundToWalletAsync(activation.InvoiceId, activation.Amount,
                SessionActivationReconciler.RefundKey(started.SessionId), CustomerSessionService.SelfServiceActorId, "test");
            await sp.GetRequiredService<IGamingSessionService>().CancelSessionAsync(started.SessionId, CustomerSessionService.SelfServiceActorId, "ACTIVATION_FAILED");
            return 0;
        });
        Assert.Equal(1, await ReconcileAsync(ctx)); // a fresh reconciler (new scope) resumes from the database
        Assert.Equal("REFUNDED", (await ActivationAsync(ctx, started.SessionId)).Status);
        var money = await MoneyAsync(ctx, started.SessionId);
        Assert.Equal((250m, 1), (money.Balance, money.Refunds));
    });

    [Fact]
    public Task StaffEndingTheSessionFirst_SupersedesTheActivation_WithoutAutomaticMoneyMovement() => WithAppAsync(async ctx =>
    {
        var started = await StartAsync(ctx);
        await InScopeAsync(ctx, sp => sp.GetRequiredService<IGamingSessionService>().EndSessionAsync(started.SessionId, ctx.Staff, "ADMIN_ENDED"));
        await SetUnlockStatusAsync(ctx, "FAILED");
        Assert.Equal(1, await ReconcileAsync(ctx));
        Assert.Equal("SUPERSEDED", (await ActivationAsync(ctx, started.SessionId)).Status);
        Assert.Equal(0, (await MoneyAsync(ctx, started.SessionId)).Refunds);
    });

    [Fact]
    public Task RefundThatKeepsFailing_IsRetried_ThenGoesToReview_AndTheStationIsStillLocked() => WithAppAsync(async ctx =>
    {
        var started = await StartAsync(ctx);
        var activation = await ActivationAsync(ctx, started.SessionId);
        await SetUnlockStatusAsync(ctx, "FAILED");
        await InScopeAsync(ctx, async sp =>
        {
            await sp.GetRequiredService<GamingCafeDbContext>().Database.ExecuteSqlInterpolatedAsync($"UPDATE customer_wallets SET status = 'FROZEN' WHERE customer_id = {ctx.Customer}");
            return 0;
        });
        Assert.Equal(0, await ReconcileAsync(ctx)); // refund refused: retried later, nothing half-done
        var retrying = await ActivationAsync(ctx, started.SessionId);
        Assert.Equal(("PENDING_UNLOCK", 1), (retrying.Status, retrying.Attempts));
        Assert.Equal(0, (await MoneyAsync(ctx, started.SessionId)).Refunds);

        Assert.Equal(1, await ReconcileAsync(ctx, activation.DeadlineUtc + SessionActivationReconciler.ReviewAfter + TimeSpan.FromSeconds(1)));
        Assert.Equal("REVIEW", (await ActivationAsync(ctx, started.SessionId)).Status);
        var money = await MoneyAsync(ctx, started.SessionId);
        Assert.Equal(0, money.Refunds);
        Assert.NotEqual("ACTIVE", money.SessionStatus); // ended: the station is locked
        Assert.True(money.Locks >= 1);
        await InScopeAsync(ctx, async sp =>
        {
            var db = sp.GetRequiredService<GamingCafeDbContext>();
            Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.TargetId == started.SessionId && a.Action == "SESSION_ACTIVATION_NEEDS_REVIEW"));
            Assert.Equal(1, await db.NotificationOutbox.CountAsync(o => o.EventType == "SESSION_ACTIVATION_REVIEW"));
            return 0;
        });
        Assert.Equal(0, await ReconcileAsync(ctx, DateTime.UtcNow.AddHours(1))); // resolved: never retried again
    });

    // ---- Customer self-service extensions (wallet-paid, limited by the next reservation) ----

    private static Task<CustomerExtensionOptions> ExtensionOptionsAsync(Ctx ctx) =>
        InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().GetExtensionOptionsAsync(ctx.Device, ctx.Customer));

    private static Task<CustomerExtensionResult> ExtendAsync(Ctx ctx, int minutes, string key) =>
        InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().ExtendAsync(ctx.Device, ctx.Customer, minutes, key));

    [Fact]
    public Task Extension_IsPaidFromTheWallet_AndARetryOrADuplicateNeverExtendsTwice() => WithAppAsync(async ctx =>
    {
        var started = await StartAsync(ctx);
        var options = await ExtensionOptionsAsync(ctx);
        Assert.Null(options.MaxAdditionalMinutes); // no reservation follows
        var thirty = options.Options.Single(o => o.Minutes == 30);
        Assert.True(thirty.Available);
        var before = await InScopeAsync(ctx, sp => sp.GetRequiredService<GamingCafeDbContext>().GamingSessions.AsNoTracking().SingleAsync(s => s.Id == started.SessionId));

        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(() => ExtendAsync(ctx, 30, "extend-key-0001"))));
        Assert.Single(results, r => !r.AlreadyApplied);
        Assert.All(results, r => Assert.Equal(before.EndTimeUtc!.Value.AddMinutes(30), r.NewEndUtc));
        var retry = await ExtendAsync(ctx, 30, "extend-key-0001");
        Assert.True(retry.AlreadyApplied);
        Assert.Equal(started.WalletBalance - thirty.Price, retry.WalletBalance); // charged once

        await InScopeAsync(ctx, async sp =>
        {
            var db = sp.GetRequiredService<GamingCafeDbContext>();
            var session = await db.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == started.SessionId);
            Assert.Equal(before.AllocatedDurationMinutes + 30, session.AllocatedDurationMinutes);
            var request = await db.SessionExtensionRequests.AsNoTracking().SingleAsync(r => r.SessionId == started.SessionId);
            Assert.Equal(("APPROVED", CustomerSessionService.SelfServiceActorId), (request.RequestStatus, request.ReviewedByUserId!.Value));
            Assert.Equal(1, await db.SessionPayments.CountAsync(p => p.SessionId == started.SessionId && p.PaymentMethod == "WALLET" && p.PaymentStatus == "PAID" &&
                p.IdempotencyKey!.StartsWith("cust-extend:")));
            return 0;
        });

        // A different click is a new extension.
        var again = await ExtendAsync(ctx, 15, "extend-key-0002");
        Assert.False(again.AlreadyApplied);
        Assert.Equal(before.EndTimeUtc!.Value.AddMinutes(45), again.NewEndUtc);
    });

    [Fact]
    public Task Extension_IsLimitedByTheNextReservation_OffersTheLongestPossible_AndSuggestsAFreeStation() => WithAppAsync(async ctx =>
    {
        var started = await StartAsync(ctx);
        var spareStation = await InScopeAsync(ctx, async sp =>
        {
            var db = sp.GetRequiredService<GamingCafeDbContext>();
            var pc = new Device { DeviceCode = $"CS-{Guid.NewGuid():N}"[..16], DisplayName = "PC 7", RegistrationStatus = "APPROVED" };
            db.Devices.Add(pc);
            await db.SaveChangesAsync();
            var end = (await db.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == started.SessionId)).EndTimeUtc!.Value;
            // Someone else booked this PC 30 minutes after the session ends; 5 minutes preparation => at most 25 more minutes.
            var bookings = sp.GetRequiredService<BookingService>();
            var b = await bookings.CreateBookingAsync(ctx.OtherCustomer, ctx.Device, end.AddMinutes(30), 60, null, ctx.Staff);
            await bookings.ConfirmBookingAsync(b.Id, ctx.Staff);
            return pc.Id;
        });
        ctx.Factory.Services.GetRequiredService<DeviceConnectionTracker>().Add("agent-spare", spareStation);

        var options = await ExtensionOptionsAsync(ctx);
        Assert.InRange(options.MaxAdditionalMinutes!.Value, 24, 25);
        Assert.NotNull(options.LatestEndUtc);
        Assert.Equal(5, options.PreparationBufferMinutes);
        Assert.True(options.Options.Single(o => o.Minutes == 15).Available);
        var thirty = options.Options.Single(o => o.Minutes == 30);
        Assert.False(thirty.Available);
        Assert.Contains($"at most {options.MaxAdditionalMinutes} minutes", thirty.UnavailableReason);
        var longest = options.Options.Single(o => o.IsLongestPossible);
        Assert.Equal(options.MaxAdditionalMinutes, longest.Minutes);
        Assert.True(longest.Available);
        Assert.Contains("PC 7", options.AlternativeStations);
        Assert.DoesNotContain("Booker", options.Restriction ?? string.Empty); // never reveals who booked

        var refused = await Assert.ThrowsAsync<CustomerAuthException>(() => ExtendAsync(ctx, 30, "extend-too-long-1"));
        Assert.Equal("extension_unavailable", refused.Code);
        var ok = await ExtendAsync(ctx, 15, "extend-fits-0001");
        Assert.Equal(15, ok.AddedMinutes);
        await InScopeAsync(ctx, async sp =>
        {
            var db = sp.GetRequiredService<GamingCafeDbContext>();
            Assert.Equal(1, await db.SessionPayments.CountAsync(p => p.IdempotencyKey!.StartsWith("cust-extend:")));
            Assert.Equal(0, await db.SessionExtensionRequests.CountAsync(r => r.RequestStatus == "PENDING")); // nothing left for staff
            return 0;
        });
    });

    [Fact]
    public Task Extension_WithoutARunningSession_IsRefused() => WithAppAsync(async ctx =>
    {
        var error = await Assert.ThrowsAsync<CustomerAuthException>(() => ExtensionOptionsAsync(ctx));
        Assert.Equal("no_active_session", error.Code);
        await Assert.ThrowsAsync<CustomerAuthException>(() => ExtendAsync(ctx, 30, "extend-nothing-01"));
    });

    [Fact]
    public Task Bill_ListsGamingTimeAndExtraTime_WithWhatIsPaid() => WithAppAsync(async ctx =>
    {
        var started = await StartAsync(ctx);
        var extended = await ExtendAsync(ctx, 30, "extend-bill-0001");
        var bill = await InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().GetBillAsync(ctx.Device, ctx.Customer));
        Assert.Equal(started.SessionId, bill.SessionId);
        Assert.Equal(2, bill.Lines.Count);
        Assert.Equal(("GAMING", "PAID", started.Charged), (bill.Lines[0].Kind, bill.Lines[0].Status, bill.Lines[0].Amount));
        Assert.Contains("(60 min)", bill.Lines[0].Description);
        Assert.Equal(("EXTENSION", "PAID", extended.Charged), (bill.Lines[1].Kind, bill.Lines[1].Status, bill.Lines[1].Amount));
        Assert.Contains("30 min", bill.Lines[1].Description);
        Assert.Equal(started.Charged + extended.Charged, bill.Total);
        Assert.Equal(bill.Total, bill.Paid);
        Assert.Equal(0m, bill.Due);
        Assert.Equal(extended.WalletBalance, bill.WalletBalance);
        await Assert.ThrowsAsync<CustomerAuthException>(() =>
            InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().GetBillAsync(ctx.Device, ctx.OtherCustomer))); // another customer sees nothing
    });

    // ---- Interrupted sales: nobody keeps unpaid time, and nobody is charged without a recovery record ----

    private static Task SqlAsync(Ctx ctx, string sql) => InScopeAsync(ctx, async sp =>
    {
        await sp.GetRequiredService<GamingCafeDbContext>().Database.ExecuteSqlRawAsync(sql);
        return 0;
    });

    /// <summary>PostgreSQL raises a serialization failure at COMMIT (not at INSERT) for the next <paramref name="times"/> ledger writes.</summary>
    private static Task FailLedgerCommitAsync(Ctx ctx, int times) => SqlAsync(ctx, $$"""
        CREATE SEQUENCE test_commit_failures;
        CREATE FUNCTION test_fail_commit() RETURNS trigger LANGUAGE plpgsql AS $f$
        BEGIN
          IF nextval('test_commit_failures') <= {{times}} THEN
            RAISE EXCEPTION 'simulated serialization failure at commit' USING ERRCODE = 'serialization_failure';
          END IF;
          RETURN NULL;
        END $f$;
        CREATE CONSTRAINT TRIGGER test_fail_commit AFTER INSERT ON wallet_transactions
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION test_fail_commit();
        """);

    private static Task<(decimal Balance, int Payments)> LedgerAsync(Ctx ctx) => InScopeAsync(ctx, async sp =>
    {
        var db = sp.GetRequiredService<GamingCafeDbContext>();
        return ((await sp.GetRequiredService<CustomerWalletService>().GetWalletStatusAsync(ctx.Customer)).Balance,
            await db.SessionPayments.CountAsync(p => p.PaymentStatus == "PAID"));
    });

    private static Task<GamingSession> OnlySessionAsync(Ctx ctx) =>
        InScopeAsync(ctx, sp => sp.GetRequiredService<GamingCafeDbContext>().GamingSessions.AsNoTracking().SingleAsync());

    /// <summary>A self-service session that was started and then abandoned before the wallet debit (the server stopped there).</summary>
    private static Task<Guid> AbandonedStartAsync(Ctx ctx) => InScopeAsync(ctx, async sp =>
    {
        var db = sp.GetRequiredService<GamingCafeDbContext>();
        db.Users.Add(new User { Id = CustomerSessionService.SelfServiceActorId, Username = CustomerSessionService.SelfServiceUsername, IsActive = false, PasswordHash = "x" });
        await db.SaveChangesAsync();
        var session = await sp.GetRequiredService<IGamingSessionService>().StartSessionAsync(new StartSessionRequestDto
        {
            DeviceId = ctx.Device, CustomerId = ctx.Customer, CustomerName = "Wallet Player", PricingType = "PACKAGE",
            PackageId = ctx.Package, DurationMinutes = 60, PaymentMethod = "WALLET",
        }, CustomerSessionService.SelfServiceActorId);
        return session.Id;
    });

    [Fact]
    public Task ATransientFailureAtCommit_IsRetried_AndChargedOnce() => WithAppAsync(async ctx =>
    {
        await FailLedgerCommitAsync(ctx, times: 1);
        var started = await StartAsync(ctx);
        Assert.Equal((250m - started.Charged, 1), await LedgerAsync(ctx));
        Assert.Equal("ACTIVE", (await OnlySessionAsync(ctx)).SessionStatus);
    });

    [Fact]
    public Task APaymentThatCannotCommit_CancelsTheSession_AndChargesNothing() => WithAppAsync(async ctx =>
    {
        await FailLedgerCommitAsync(ctx, times: 100);
        var error = await Assert.ThrowsAsync<CustomerAuthException>(() => StartAsync(ctx));
        Assert.Equal("payment_failed", error.Code);
        Assert.Equal((250m, 0), await LedgerAsync(ctx));
        var session = await OnlySessionAsync(ctx);
        Assert.Equal("CANCELLED", session.SessionStatus);
        Assert.Equal("SUPERSEDED", (await ActivationAsync(ctx, session.Id)).Status);
    });

    [Fact]
    public Task TheRecoveryRecordExistsBeforeAnyMoneyMoves() => WithAppAsync(async ctx =>
    {
        await SqlAsync(ctx, """
            CREATE FUNCTION test_needs_activation() RETURNS trigger LANGUAGE plpgsql AS $f$
            BEGIN
              IF NOT EXISTS (SELECT 1 FROM session_activations a WHERE a.session_id = NEW.session_id) THEN
                RAISE EXCEPTION 'charged without an activation record';
              END IF;
              RETURN NEW;
            END $f$;
            CREATE TRIGGER test_needs_activation BEFORE INSERT ON wallet_transactions
              FOR EACH ROW EXECUTE FUNCTION test_needs_activation();
            """);
        var started = await StartAsync(ctx);
        Assert.Equal("ACTIVATING", started.ActivationStatus);
    });

    [Fact]
    public Task TheCustomerPcDroppingTheRequestMidSale_DoesNotLeaveItHalfDone() => WithAppAsync(async ctx =>
    {
        await SqlAsync(ctx, """
            CREATE FUNCTION test_slow_ledger() RETURNS trigger LANGUAGE plpgsql AS $f$
            BEGIN PERFORM pg_sleep(2); RETURN NEW; END $f$;
            CREATE TRIGGER test_slow_ledger BEFORE INSERT ON wallet_transactions
              FOR EACH ROW EXECUTE FUNCTION test_slow_ledger();
            """);
        using var request = new CancellationTokenSource();
        var sale = Task.Run(() => InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>()
            .StartAsync(ctx.Device, ctx.Customer, ctx.Package, "click-dropped-01", request.Token)));
        await InScopeAsync(ctx, async sp =>
        {
            var db = sp.GetRequiredService<GamingCafeDbContext>();
            for (var i = 0; i < 300; i++)
            {
                if (await db.Database.SqlQueryRaw<int>(
                        "SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event = 'PgSleep'").SingleAsync() > 0)
                    return 0;
                await Task.Delay(50);
            }
            throw new TimeoutException("The debit never started.");
        });
        request.Cancel(); // the Agent gave up while the ledger was being written

        var started = await sale;
        Assert.Equal((250m - started.Charged, 1), await LedgerAsync(ctx));
        Assert.Equal("PENDING_UNLOCK", (await ActivationAsync(ctx, started.SessionId)).Status);
    });

    [Fact]
    public Task ASessionAbandonedBeforePayment_IsCancelledByTheReconciler() => WithAppAsync(async ctx =>
    {
        var sessionId = await AbandonedStartAsync(ctx);
        await ReconcileAsync(ctx); // still inside the activation window: the sale may be in progress
        Assert.Equal("ACTIVE", (await OnlySessionAsync(ctx)).SessionStatus);

        await ReconcileAsync(ctx, DateTime.UtcNow + CustomerSessionService.ActivationDeadline + TimeSpan.FromSeconds(5));
        var money = await MoneyAsync(ctx, sessionId);
        Assert.Equal((250m, 0, "CANCELLED"), (money.Balance, money.Refunds, money.SessionStatus));
        Assert.True(money.Locks >= 1);
    });

    [Fact]
    public Task AnUnpaidActivation_IsNeverReportedActive_AndIsCancelledWithoutARefund() => WithAppAsync(async ctx =>
    {
        var sessionId = await AbandonedStartAsync(ctx);
        var deadline = DateTime.UtcNow.AddSeconds(90);
        await InScopeAsync(ctx, async sp =>
        {
            var db = sp.GetRequiredService<GamingCafeDbContext>();
            var invoice = await db.SessionInvoices.AsNoTracking().SingleAsync(i => i.SessionId == sessionId);
            db.SessionActivations.Add(new SessionActivation
            {
                Id = Guid.NewGuid(), SessionId = sessionId, CustomerId = ctx.Customer, DeviceId = ctx.Device, InvoiceId = invoice.Id,
                Amount = invoice.TotalAmount, Status = "PENDING_UNLOCK", CreatedAtUtc = DateTime.UtcNow, DeadlineUtc = deadline,
            });
            await db.SaveChangesAsync();
            return 0;
        });
        await SetUnlockStatusAsync(ctx, "SUCCEEDED");
        Assert.Equal(0, await ReconcileAsync(ctx)); // unlocked but not yet paid: wait, never call it paid
        Assert.Equal("PENDING_UNLOCK", (await ActivationAsync(ctx, sessionId)).Status);

        Assert.Equal(1, await ReconcileAsync(ctx, deadline.AddSeconds(1)));
        var money = await MoneyAsync(ctx, sessionId);
        Assert.Equal((250m, 0, "CANCELLED"), (money.Balance, money.Refunds, money.SessionStatus));
        Assert.Equal("SUPERSEDED", (await ActivationAsync(ctx, sessionId)).Status);
        var view = await InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().GetActivationAsync(ctx.Device, sessionId));
        Assert.Contains("Nothing was charged", view!.Message);
    });

    private static Task<(int Audits, int Notices)> UnpaidExtensionReportsAsync(Ctx ctx) => InScopeAsync(ctx, async sp =>
    {
        var db = sp.GetRequiredService<GamingCafeDbContext>();
        return (await db.AuditLogs.CountAsync(a => a.Action == "SELF_SERVICE_EXTENSION_UNPAID"),
            await db.NotificationOutbox.CountAsync(o => o.EventType == "SELF_SERVICE_EXTENSION_UNPAID"));
    });

    [Fact]
    public Task AnExtensionPaymentThatCannotCommit_IsReportedToStaff() => WithAppAsync(async ctx =>
    {
        var started = await StartAsync(ctx);
        await FailLedgerCommitAsync(ctx, times: 100);
        var error = await Assert.ThrowsAsync<CustomerAuthException>(() => ExtendAsync(ctx, 30, "extend-commit-001"));
        Assert.Equal("payment_failed", error.Code);
        Assert.Equal((250m - started.Charged, 1), await LedgerAsync(ctx)); // only the original sale
        Assert.Equal((1, 1), await UnpaidExtensionReportsAsync(ctx));
    });

    /// <summary>The server stopped after adding the time and before debiting the wallet.</summary>
    private static Task AbandonedExtensionAsync(Ctx ctx, Guid sessionId) => InScopeAsync(ctx, async sp =>
    {
        var db = sp.GetRequiredService<GamingCafeDbContext>();
        var quoted = await sp.GetRequiredService<CustomerSessionService>().GetExtensionOptionsAsync(ctx.Device, ctx.Customer);
        var request = new SessionExtensionRequest
        {
            Id = Guid.NewGuid(), SessionId = sessionId, DeviceId = ctx.Device, RequestedDurationMinutes = 30,
            CalculatedAmount = quoted.Options.Single(o => o.Minutes == 30).Price, RequestStatus = "PENDING", RequestedAt = DateTime.UtcNow,
        };
        db.SessionExtensionRequests.Add(request);
        db.CustomerExtensionOrders.Add(new CustomerExtensionOrder
        {
            IdempotencyKey = $"cust-extend:{ctx.Customer:N}:abandoned-0001", CustomerId = ctx.Customer, SessionId = sessionId,
            ExtensionRequestId = request.Id, CreatedAtUtc = DateTime.UtcNow.AddMinutes(-5),
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await sp.GetRequiredService<IGamingSessionService>().ReviewExtensionRequestAsync(request.Id,
            new ReviewExtensionRequestDto { Approved = true, PaymentMethod = "WALLET" }, CustomerSessionService.SelfServiceActorId);
        return 0;
    });

    [Fact]
    public Task AnExtensionAbandonedBeforePayment_IsChargedOnce() => WithAppAsync(async ctx =>
    {
        var started = await StartAsync(ctx);
        await AbandonedExtensionAsync(ctx, started.SessionId);
        await ReconcileAsync(ctx);
        await ReconcileAsync(ctx);
        var (balance, payments) = await LedgerAsync(ctx);
        Assert.Equal(2, payments);
        Assert.True(balance < 250m - started.Charged);
        Assert.Equal((0, 0), await UnpaidExtensionReportsAsync(ctx));
    });

    [Fact]
    public Task AnAbandonedExtensionThatCannotBeCharged_IsReportedOnce_AndNotRetried() => WithAppAsync(async ctx =>
    {
        var started = await StartAsync(ctx);
        await AbandonedExtensionAsync(ctx, started.SessionId);
        await SqlAsync(ctx, "UPDATE customer_wallets SET status = 'FROZEN'");
        await ReconcileAsync(ctx);
        await ReconcileAsync(ctx);
        Assert.Equal((1, 1), await UnpaidExtensionReportsAsync(ctx));
        await SqlAsync(ctx, "UPDATE customer_wallets SET status = 'ACTIVE'");
        await ReconcileAsync(ctx); // staff own it now: no surprise charge later
        Assert.Equal((250m - started.Charged, 1), await LedgerAsync(ctx));
    });

    // ---- A gaming PC's normal traffic is not throttled; guessing passwords from it is ----

    [Fact]
    public Task AGamingPcCanPollAndLoadItsScreens_WhileSignInStaysTightlyLimited() => WithAppAsync(async ctx =>
    {
        var thumbprint = $"{Guid.NewGuid():N}{Guid.NewGuid():N}".ToUpperInvariant();
        var token = await InScopeAsync(ctx, async sp =>
        {
            var db = sp.GetRequiredService<GamingCafeDbContext>();
            var device = await db.Devices.FirstAsync(d => d.Id == ctx.Device);
            db.DeviceCredentials.Add(new DeviceCredential { DeviceId = device.Id, CertificateThumbprint = thumbprint, CredentialStatus = "ACTIVE" });
            await db.SaveChangesAsync();
            return sp.GetRequiredService<IJwtTokenService>().GenerateDeviceToken(device, thumbprint);
        });
        using var client = ctx.Factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);

        // Unlock polling (every 2 seconds), menu photos, bill and order status all come from this one address.
        for (var i = 0; i < 120; i++)
        {
            var reply = await client.PostAsJsonAsync("api/customer-portal/sessions/activation", new { sessionId = Guid.NewGuid() });
            Assert.Equal(HttpStatusCode.NotFound, reply.StatusCode);
        }

        var signIns = new List<HttpStatusCode>();
        for (var i = 0; i < 40; i++)
            signIns.Add((await client.PostAsJsonAsync("api/customer-portal/login", new { identifier = "nobody", password = "wrong-password-1" })).StatusCode);
        Assert.Contains(HttpStatusCode.TooManyRequests, signIns);
    });

    // ---- Food ordered to the seat ----

    private static Task<(Guid Burger, Guid Cola)> SeedMenuAsync(Ctx ctx, int burgerStock = 5, int colaStock = 20) => InScopeAsync(ctx, async sp =>
    {
        var db = sp.GetRequiredService<GamingCafeDbContext>();
        var category = new PosCategory { Name = $"Snacks {Guid.NewGuid():N}"[..20], IsActive = true };
        var burger = new PosProduct { Category = category, Name = "Burger", SellingPrice = 80, StockQuantity = burgerStock };
        var cola = new PosProduct { Category = category, Name = "Cola", SellingPrice = 30, StockQuantity = colaStock };
        db.PosProducts.AddRange(burger, cola);
        await db.SaveChangesAsync();
        return (burger.Id, cola.Id);
    });

    private static Task<FoodOrderPlaced> OrderAsync(Ctx ctx, decimal expected, string key, params (Guid Product, int Qty)[] lines) =>
        InScopeAsync(ctx, sp => sp.GetRequiredService<FoodOrderService>().PlaceAsync(ctx.Device, ctx.Customer,
            lines.Select(l => new FoodCartLine(l.Product, l.Qty)).ToList(), expected, key, "no onions"));

    private static Task<(decimal Balance, int BurgerStock, int FoodOrders)> FoodStateAsync(Ctx ctx, Guid burger) => InScopeAsync(ctx, async sp =>
    {
        var db = sp.GetRequiredService<GamingCafeDbContext>();
        return ((await sp.GetRequiredService<CustomerWalletService>().GetWalletStatusAsync(ctx.Customer)).Balance,
            await db.PosProducts.Where(p => p.Id == burger).Select(p => p.StockQuantity).SingleAsync(),
            await db.FoodOrders.CountAsync());
    });

    [Fact]
    public Task FoodOrder_IsPaidFromTheWallet_TakesStock_ShowsOnTheBill_AndARetryNeverOrdersTwice() => WithAppAsync(async ctx =>
    {
        var (burger, cola) = await SeedMenuAsync(ctx);
        var started = await StartAsync(ctx);
        var menu = await InScopeAsync(ctx, sp => sp.GetRequiredService<FoodOrderService>().GetMenuAsync(ctx.Device, ctx.Customer));
        Assert.True(menu.CanOrder);
        Assert.Equal(80m, menu.Items.Single(i => i.ProductId == burger).Price);
        Assert.Null(menu.Items.Single(i => i.ProductId == burger).ImageVersion);

        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(() => OrderAsync(ctx, 110m, "food-key-0001", (burger, 1), (cola, 1)))));
        Assert.Single(results, r => !r.AlreadyPlaced);
        Assert.Single(results.Select(r => r.Order.Id).Distinct());
        var order = results[0].Order;
        Assert.Equal(("NEW", 110m, "no onions"), (order.Status, order.Total, order.Note));
        var state = await FoodStateAsync(ctx, burger);
        Assert.Equal((started.WalletBalance - 110m, 4, 1), state); // charged and taken from stock once

        var bill = await InScopeAsync(ctx, sp => sp.GetRequiredService<CustomerSessionService>().GetBillAsync(ctx.Device, ctx.Customer));
        Assert.Contains(bill.Lines, l => l.Kind == "FOOD" && l.Amount == 110m && l.Status == "PAID");
        Assert.Equal(started.Charged + 110m, bill.Total);
        Assert.Equal(0m, bill.Due);
        var kitchen = await InScopeAsync(ctx, sp => sp.GetRequiredService<FoodOrderService>().ListAsync(open: true, null));
        Assert.Equal("PC 1", Assert.Single(kitchen).StationName);
    });

    [Fact]
    public Task FoodOrder_IsRefused_ForAPriceChange_SoldOutItems_NoMoney_OrNoSession_AndNothingChanges() => WithAppAsync(async ctx =>
    {
        var (burger, cola) = await SeedMenuAsync(ctx, burgerStock: 1);
        var noSession = await Assert.ThrowsAsync<CustomerAuthException>(() => OrderAsync(ctx, 80m, "food-none-001", (burger, 1)));
        Assert.Equal("no_active_session", noSession.Code);
        await StartAsync(ctx);
        var before = await FoodStateAsync(ctx, burger);

        Assert.Equal("price_changed", (await Assert.ThrowsAsync<CustomerAuthException>(() => OrderAsync(ctx, 70m, "food-price-01", (burger, 1)))).Code);
        Assert.Equal("sold_out", (await Assert.ThrowsAsync<CustomerAuthException>(() => OrderAsync(ctx, 160m, "food-stock-01", (burger, 2)))).Code);
        var poor = await Assert.ThrowsAsync<CustomerAuthException>(() => OrderAsync(ctx, 80m + 30m * 9, "food-poor-001", (burger, 1), (cola, 9)));
        Assert.Contains("too low", poor.Message); // 350 > the wallet
        Assert.Equal(before, await FoodStateAsync(ctx, burger));
    });

    [Fact]
    public Task KitchenSteps_OnlyMoveForward_AndCancellingReturnsStockAndMoneyOnce() => WithAppAsync(async ctx =>
    {
        var (burger, cola) = await SeedMenuAsync(ctx);
        await StartAsync(ctx);
        var before = await FoodStateAsync(ctx, burger);
        var order = (await OrderAsync(ctx, 110m, "food-cancel-1", (burger, 1), (cola, 1))).Order;
        Task<FoodOrderView> Status(string s) => InScopeAsync(ctx, sp => sp.GetRequiredService<FoodOrderService>().SetStatusAsync(order.Id, s, ctx.Staff));
        Task<FoodOrderView> Cancel() => InScopeAsync(ctx, sp => sp.GetRequiredService<FoodOrderService>().CancelAsync(order.Id, "Out of buns", ctx.Staff));

        Assert.Equal("PREPARING", (await Status("PREPARING")).Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Status("NEW"));
        // The counter's POS cancel must not be able to cancel it without refunding the wallet.
        var posOrder = await InScopeAsync(ctx, sp => sp.GetRequiredService<GamingCafeDbContext>().FoodOrders.Where(f => f.Id == order.Id).Select(f => f.PosOrderId).SingleAsync());
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InScopeAsync(ctx, sp => sp.GetRequiredService<PosService>().CancelOrderAsync(posOrder, "counter", ctx.Staff)));
        Assert.Contains("Kitchen", refused.Message);

        Assert.Equal("CANCELLED", (await Cancel()).Status);
        Assert.Equal("CANCELLED", (await Cancel()).Status); // twice: nothing more happens
        Assert.Equal((before.Balance, before.BurgerStock, 1), await FoodStateAsync(ctx, burger));
        await InScopeAsync(ctx, async sp =>
        {
            var db = sp.GetRequiredService<GamingCafeDbContext>();
            Assert.Equal(1, await db.WalletTransactions.CountAsync(t => t.TransactionType == "REFUND" && t.Amount == 110m));
            Assert.Equal(2, await db.PosStockMovements.CountAsync(m => m.MovementType == "REVERSAL")); // one per item
            return 0;
        });

        var delivered = (await OrderAsync(ctx, 80m, "food-deliver-1", (burger, 1))).Order;
        await InScopeAsync(ctx, sp => sp.GetRequiredService<FoodOrderService>().SetStatusAsync(delivered.Id, "DELIVERED", ctx.Staff));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InScopeAsync(ctx, sp => sp.GetRequiredService<FoodOrderService>().CancelAsync(delivered.Id, "too late", ctx.Staff)));
    });

    [Fact]
    public Task AStockRaceBetweenPlayers_NeverSellsMoreThanThereIs() => WithAppAsync(async ctx =>
    {
        var (burger, _) = await SeedMenuAsync(ctx, burgerStock: 1);
        await StartAsync(ctx);
        var attempts = await Task.WhenAll(Enumerable.Range(1, 4).Select(i => Task.Run(async () =>
        {
            try { await OrderAsync(ctx, 80m, $"food-race-{i:000}", (burger, 1)); return true; }
            catch (CustomerAuthException) { return false; }
        })));
        Assert.Single(attempts, ok => ok);
        Assert.Equal(0, (await FoodStateAsync(ctx, burger)).BurgerStock);
    });
}
