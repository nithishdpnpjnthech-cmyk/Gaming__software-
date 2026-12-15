using FluentAssertions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace GamingCafe.Api.Tests;

public class BusinessModulesTests
{
    private static GamingCafeDbContext CreateDb()
    {
        var opts = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new GamingCafeDbContext(opts);
    }

    [Fact]
    public async Task ExpenseCreation_RejectsFractionalCentsWithoutRecordingAnExpense()
    {
        await using var db = CreateDb();
        var service = new ExpenseService(db);
        var staff = Guid.NewGuid();
        var category = await service.CreateCategoryAsync("Utilities", staff);
        await FluentActions.Invoking(() => service.CreateExpenseAsync(category.Id, 0.001m, "Water", DateTime.UtcNow, staff))
            .Should().ThrowAsync<ArgumentException>();
        (await db.Expenses.CountAsync()).Should().Be(0);
        (await service.CreateExpenseAsync(category.Id, 10.25m, "Water", DateTime.UtcNow, staff)).Amount.Should().Be(10.25m);
    }

    [Fact]
    public async Task CashDrawer_RejectsFractionalCentsWithoutChangingTheLedger()
    {
        await using var db = CreateDb();
        var user = new User { Username = $"cash-{Guid.NewGuid():N}", PasswordHash = "unused" };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var svc = new CashDrawerService(db);
        await FluentActions.Invoking(() => svc.OpenShiftAsync(100.001m, null, user.Id)).Should().ThrowAsync<ArgumentException>();
        (await db.CashDrawerShifts.CountAsync()).Should().Be(0);
        var shift = await svc.OpenShiftAsync(100.01m, null, user.Id);
        await FluentActions.Invoking(() => svc.RecordMovementAsync(shift.Id, "ADDITION", 0.001m, "Float", user.Id)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => svc.CloseShiftAsync(shift.Id, 100.005m, null, user.Id)).Should().ThrowAsync<ArgumentException>();
        (await db.CashDrawerMovements.CountAsync()).Should().Be(0);
        (await db.CashDrawerShifts.FindAsync(shift.Id))!.Status.Should().Be("OPEN");
        var closed = await svc.CloseShiftAsync(shift.Id, 100.01m, null, user.Id);
        closed.ExpectedClosingCash.Should().Be(100.01m);
        closed.Discrepancy.Should().Be(0m);
    }

    [Fact]
    public async Task CashDrawer_OpenMoveClose_PreventsDuplicateAndTracksDiscrepancy()
    {
        await using var db = CreateDb();
        var user = new User { Id = Guid.NewGuid(), Username = "cashier", Email = "c@test.local", PasswordHash = "x" };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var svc = new CashDrawerService(db);
        var shift = await svc.OpenShiftAsync(500m, "Morning shift", user.Id);
        await FluentActions.Invoking(() => svc.OpenShiftAsync(100m, null, user.Id)).Should().ThrowAsync<InvalidOperationException>();

        await svc.RecordMovementAsync(shift.Id, "ADDITION", 200m, "Float top-up", user.Id);
        await svc.RecordMovementAsync(shift.Id, "WITHDRAWAL", 50m, "Courier tip", user.Id);

        var closed = await svc.CloseShiftAsync(shift.Id, 640m, "End of shift", user.Id);
        closed.Status.Should().Be("CLOSED");
        closed.ExpectedClosingCash.Should().Be(650m);
        closed.ActualClosingCash.Should().Be(640m);
        closed.Discrepancy.Should().Be(-10m);

        await FluentActions.Invoking(() => svc.RecordMovementAsync(shift.Id, "ADDITION", 10m, "Late", user.Id)).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Invoking(() => svc.CloseShiftAsync(shift.Id, 640m, "Duplicate close", user.Id)).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task CashDrawer_ReconciliationSummary_CombinesSessionCashPaymentsRefundsAndMovements()
    {
        await using var db = CreateDb();
        var user = new User { Id = Guid.NewGuid(), Username = "shift-mgr", Email = "m@test.local", PasswordHash = "x" };
        var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), SessionStatus = "ACTIVE", CustomerName = "P1" };
        var invoice = new SessionInvoice { Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = "INV-CD-1", TotalAmount = 200m, InvoiceStatus = "ISSUED" };
        db.Users.Add(user);
        db.GamingSessions.Add(session);
        db.SessionInvoices.Add(invoice);
        await db.SaveChangesAsync();

        var drawer = new CashDrawerService(db);
        var shift = await drawer.OpenShiftAsync(500m, "Day shift", user.Id);
        await drawer.RecordMovementAsync(shift.Id, "ADDITION", 100m, "Extra change", user.Id);
        await drawer.RecordMovementAsync(shift.Id, "WITHDRAWAL", 50m, "Petty cash", user.Id);

        var billing = new BillingService(db);
        await billing.ConfirmCashAsync(invoice.Id, 200m, "cd-pay-1", user.Id, default);
        await billing.ConfirmCashRefundAsync(invoice.Id, 200m, "cd-ref-1", user.Id, default, reason: "Test refund");
        var inv2 = new SessionInvoice { Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = "INV-CD-2", TotalAmount = 120m, InvoiceStatus = "ISSUED" };
        db.SessionInvoices.Add(inv2);
        await db.SaveChangesAsync();
        await billing.ConfirmCashAsync(inv2.Id, 120m, "cd-pay-2", user.Id, default);

        var summary = await drawer.GetReconciliationSummaryAsync(shift.Id);
        summary.ActiveShift.Should().NotBeNull();
        summary.ActiveShift!.OpeningBalance.Should().Be(500m);
        summary.ActiveShift.CashReceived.Should().Be(320m);
        summary.ActiveShift.CashRefunded.Should().Be(200m);
        summary.ActiveShift.Additions.Should().Be(100m);
        summary.ActiveShift.Withdrawals.Should().Be(50m);
        summary.ActiveShift.ExpectedClosingCash.Should().Be(670m);
        summary.TotalCashReceived.Should().Be(320m);
        summary.TotalCashRefunded.Should().Be(200m);
        summary.ExpectedNetCash.Should().Be(670m);
    }

    [Fact]
    public async Task CashDrawer_CloseShift_IncludesInShiftCashPosOrders_AndDeductsCrossShiftCashRefunds()
    {
        await using var db = CreateDb();
        var user = new User { Id = Guid.NewGuid(), Username = "cashier2", Email = "c2@test.local", PasswordHash = "x" };
        db.Users.Add(user);

        var svc = new CashDrawerService(db);
        var shiftOpenedEarlier = DateTime.UtcNow.AddMinutes(-10);
        // Prior-shift cash order cancelled inside current shift should be deducted from expected cash
        db.PosOrders.Add(new PosOrder
        {
            Id = Guid.NewGuid(),
            OrderNumber = "POS-PRIOR-1",
            TotalAmount = 75m,
            PaymentMethod = "CASH",
            PaymentStatus = "CANCELLED",
            CreatedByUserId = user.Id,
            CancelledByUserId = user.Id,
            CancellationReason = "Refunded during next shift",
            CreatedAtUtc = shiftOpenedEarlier.AddHours(-2),
            CancelledAtUtc = shiftOpenedEarlier.AddMinutes(5)
        });
        // In-shift paid cash order (+120)
        db.PosOrders.Add(new PosOrder
        {
            Id = Guid.NewGuid(),
            OrderNumber = "POS-INSHIFT-CASH",
            TotalAmount = 120m,
            PaymentMethod = "CASH",
            PaymentStatus = "PAID",
            CreatedByUserId = user.Id,
            CreatedAtUtc = shiftOpenedEarlier.AddMinutes(2)
        });
        // In-shift paid UPI order must NOT change physical cash drawer expected balance
        db.PosOrders.Add(new PosOrder
        {
            Id = Guid.NewGuid(),
            OrderNumber = "POS-INSHIFT-UPI",
            TotalAmount = 250m,
            PaymentMethod = "UPI",
            PaymentStatus = "PAID",
            CreatedByUserId = user.Id,
            CreatedAtUtc = shiftOpenedEarlier.AddMinutes(3)
        });
        // In-shift cancelled cash order has net 0 impact
        db.PosOrders.Add(new PosOrder
        {
            Id = Guid.NewGuid(),
            OrderNumber = "POS-INSHIFT-CANCEL",
            TotalAmount = 40m,
            PaymentMethod = "CASH",
            PaymentStatus = "CANCELLED",
            CreatedByUserId = user.Id,
            CancelledByUserId = user.Id,
            CreatedAtUtc = shiftOpenedEarlier.AddMinutes(4),
            CancelledAtUtc = shiftOpenedEarlier.AddMinutes(6)
        });

        var shift = new CashDrawerShift
        {
            Id = Guid.NewGuid(),
            OpenedByUserId = user.Id,
            OpenedAtUtc = shiftOpenedEarlier,
            OpeningBalance = 500m,
            Status = "OPEN"
        };
        db.CashDrawerShifts.Add(shift);
        await db.SaveChangesAsync();

        // Expected: 500 opening + 120 in-shift cash POS - 75 prior-shift cash refund = 545
        var closed = await svc.CloseShiftAsync(shift.Id, 545m, "Shift reconciled", user.Id);
        closed.ExpectedClosingCash.Should().Be(545m);
        closed.Discrepancy.Should().Be(0m);
    }

    [Fact]
    public async Task Expenses_And_Offers_EnforceValidationAndPreventNegativeTotals()
    {
        await using var db = CreateDb();
        var staff = Guid.NewGuid();
        var expSvc = new ExpenseService(db);
        var cat = await expSvc.CreateCategoryAsync("Electricity", staff);
        var exp = await expSvc.CreateExpenseAsync(cat.Id, 1200m, "Monthly bill", DateTime.UtcNow, staff);
        var rev = await expSvc.ReverseExpenseAsync(exp.Id, "Duplicate entry", staff);
        rev.Status.Should().Be("REVERSED");
        await FluentActions.Invoking(() => expSvc.ReverseExpenseAsync(exp.Id, "Again", staff)).Should().ThrowAsync<InvalidOperationException>();

        var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), SessionStatus = "ACTIVE", PaymentStatus = "PENDING" };
        var invoice = new SessionInvoice { Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = "INV-OFF-1", Subtotal = 100m, TotalAmount = 100m, InvoiceStatus = "ISSUED" };
        db.GamingSessions.Add(session);
        db.SessionInvoices.Add(invoice);
        await db.SaveChangesAsync();

        var offerSvc = new OfferService(db);
        var offer = await offerSvc.CreateOfferAsync("Flat 150", "FLAT150", "FIXED", 150m, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1), staff);
        var app = await offerSvc.ApplyOfferToInvoiceAsync(invoice.Id, offer.Code, staff);
        app.DiscountAmount.Should().Be(100m);
        (await db.SessionInvoices.FindAsync(invoice.Id))!.TotalAmount.Should().Be(0m);
        await FluentActions.Invoking(() => offerSvc.ApplyOfferToInvoiceAsync(invoice.Id, offer.Code, staff)).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Pos_OrderAndCancel_UpdatesInventoryTransactionallyAndPreventsNegativeStock()
    {
        await using var db = CreateDb();
        var staff = Guid.NewGuid();
        var pos = new PosService(db);
        var cat = await pos.CreateCategoryAsync("Snacks", staff);
        var prod = await pos.CreateProductAsync(cat.Id, "Cold Brew", 110m, 5, true, staff);

        await FluentActions.Invoking(() => pos.CreateOrderAsync([(prod.Id, 6)], "CASH", null, null, staff)).Should().ThrowAsync<InvalidOperationException>();

        var order = await pos.CreateOrderAsync([(prod.Id, 2)], "CASH", null, null, staff);
        order.TotalAmount.Should().Be(220m);
        (await db.PosProducts.FindAsync(prod.Id))!.StockQuantity.Should().Be(3);

        var cancelled = await pos.CancelOrderAsync(order.Id, "Customer changed mind", staff);
        cancelled.PaymentStatus.Should().Be("CANCELLED");
        (await db.PosProducts.FindAsync(prod.Id))!.StockQuantity.Should().Be(5);
        (await db.PosStockMovements.CountAsync()).Should().Be(3); // RESTOCK + SALE + REVERSAL
    }

    [Fact]
    public async Task Bookings_Games_And_Tournaments_EnforceOverlapAndLimits()
    {
        await using var db = CreateDb();
        var staff = Guid.NewGuid();
        var customer = new Customer { Id = Guid.NewGuid(), CustomerCode = "C-1", Name = "Player One", IsActive = true };
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-10", DisplayName = "PC 10", RegistrationStatus = "APPROVED" };
        db.Customers.Add(customer);
        db.Devices.Add(device);
        await db.SaveChangesAsync();

        var sessionSvc = new StubSessionService();
        var bookingSvc = new BookingService(db, sessionSvc);
        var start = DateTime.UtcNow.AddHours(2);
        var booking = await bookingSvc.CreateBookingAsync(customer.Id, device.Id, start, 60, "VIP", staff);
        await FluentActions.Invoking(() => bookingSvc.CreateBookingAsync(customer.Id, device.Id, start.AddMinutes(30), 60, null, staff))
            .Should().ThrowAsync<InvalidOperationException>();

        await bookingSvc.ConfirmBookingAsync(booking.Id, staff);
        var (converted, session) = await bookingSvc.ConvertToSessionAsync(booking.Id, staff);
        converted.Status.Should().Be("CONVERTED");
        converted.ConvertedSessionId.Should().Be(session.Id);

        var gameSvc = new GameLibraryService(db);
        var game = await gameSvc.CreateGameAsync("Valorant", "FPS", "Riot Games", true, [device.Id], staff);
        (await gameSvc.ListGamesAsync("val", "FPS", true)).Should().ContainSingle();

        var tourSvc = new TournamentService(db);
        var tour = await tourSvc.CreateTournamentAsync("Weekend Cup", game.Id, DateTime.UtcNow.AddDays(1), 1, staff);
        var p1 = await tourSvc.RegisterParticipantAsync(tour.Id, customer.Id, "Player One", staff);
        await FluentActions.Invoking(() => tourSvc.RegisterParticipantAsync(tour.Id, null, "Player Two", staff))
            .Should().ThrowAsync<InvalidOperationException>();
        var finished = await tourSvc.RecordResultAsync(tour.Id, p1.Id, "2-0 Finals", staff);
        finished.Status.Should().Be("COMPLETED");
        finished.WinnerParticipantId.Should().Be(p1.Id);
    }

    [Fact]
    public async Task ArenaActions_TransferAndMessaging_ValidateConnectivityAndRecordTruthfully()
    {
        await using var db = CreateDb();
        var staff = Guid.NewGuid();
        var fromDevice = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-A", DisplayName = "PC A", RegistrationStatus = "APPROVED" };
        var toDevice = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-B", DisplayName = "PC B", RegistrationStatus = "APPROVED" };
        var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = fromDevice.Id, CustomerName = "Gamer", SessionStatus = "ACTIVE", AllocatedDurationMinutes = 60, EndTimeUtc = DateTime.UtcNow.AddMinutes(45) };
        db.Devices.AddRange(fromDevice, toDevice);
        db.Stations.Add(new Station
        {
            Id = Guid.NewGuid(),
            BranchId = toDevice.BranchId,
            Code = "PC-B",
            DisplayName = "PC B",
            IsActive = true,
            DeviceId = toDevice.Id
        });
        db.GamingSessions.Add(session);
        await db.SaveChangesAsync();

        var tracker = new DeviceConnectionTracker();
        var arena = new ArenaActionsService(db, new NoopHubContext(), tracker);

        // Offline destination fails transfer, and offline message records FAILED truthfully
        await FluentActions.Invoking(() => arena.TransferSessionAsync(session.Id, toDevice.Id, "Mouse issue", staff))
            .Should().ThrowAsync<InvalidOperationException>();
        var failedMsg = await arena.SendPlayerMessageAsync(toDevice.Id, "Hello!", staff);
        failedMsg.DeliveryStatus.Should().Be("FAILED");

        // Connected destination succeeds transfer & message
        tracker.Add("conn-b", toDevice.Id);
        var transfer = await arena.TransferSessionAsync(session.Id, toDevice.Id, "Mouse issue", staff);
        transfer.ToDeviceId.Should().Be(toDevice.Id);
        (await db.GamingSessions.FindAsync(session.Id))!.DeviceId.Should().Be(toDevice.Id);

        var confirming = new ArenaActionsService(db, new NoopHubContext(), tracker, StationAnswers(db, "SUCCEEDED", null));
        var okMsg = await confirming.SendPlayerMessageAsync(toDevice.Id, "Enjoy PC B!", staff);
        okMsg.DeliveryStatus.Should().Be("DELIVERED");

        var refusing = new ArenaActionsService(db, new NoopHubContext(), tracker, StationAnswers(db, "REJECTED", "Station is in maintenance."));
        var refused = await refusing.SendPlayerMessageAsync(toDevice.Id, "Hello?", staff);
        refused.DeliveryStatus.Should().Be("FAILED");
        refused.FailureReason.Should().Be("Station is in maintenance.");
    }

    [Fact]
    public async Task ArenaActions_AMessageIsNotReportedDeliveredUntilTheStationConfirmsIt()
    {
        await using var db = CreateDb();
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-SLOW", DisplayName = "Slow", RegistrationStatus = "APPROVED" };
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        var tracker = new DeviceConnectionTracker();
        tracker.Add("conn-slow", device.Id);
        var arena = new ArenaActionsService(db, new NoopHubContext(), tracker, StationAnswers(db, "DISPATCHED", null));

        var message = await arena.SendPlayerMessageAsync(device.Id, "Are you there?", Guid.NewGuid());

        message.DeliveryStatus.Should().Be("FAILED");
        message.FailureReason.Should().Contain("not confirmed");

        // The confirmation arrives afterwards: the message list shows it.
        (await db.DeviceCommands.SingleAsync(c => c.Id == message.Id)).CommandStatus = "SUCCEEDED";
        await db.SaveChangesAsync();
        (await arena.ListMessagesAsync(device.Id)).Single().DeliveryStatus.Should().Be("DELIVERED");
    }

    private static IDeviceCommandService StationAnswers(GamingCafeDbContext db, string status, string? error)
    {
        var commands = new Moq.Mock<IDeviceCommandService>();
        commands.Setup(x => x.DispatchCommandAsync(Moq.It.IsAny<Guid>(), Moq.It.IsAny<Guid>(), "PLAYER_MESSAGE", null,
                Moq.It.IsAny<int>(), Moq.It.IsAny<CancellationToken>(), Moq.It.IsAny<string?>()))
            .Returns(async (Guid device, Guid by, string type, string? reason, int expiry, CancellationToken ct, string? payload) =>
            {
                var command = new DeviceCommand
                {
                    Id = Guid.NewGuid(), DeviceId = device, RequestedBy = by, CommandType = type, CommandStatus = status,
                    PayloadJson = payload, ErrorMessage = error, RequestedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddSeconds(expiry)
                };
                db.DeviceCommands.Add(command);
                await db.SaveChangesAsync(ct);
                return command;
            });
        return commands.Object;
    }

    [Fact]
    public async Task ArenaActions_TransferRejectsUnassignedOrReservedDestinationBeforeChangingSession()
    {
        await using var db = CreateDb();
        var staff = Guid.NewGuid();
        var source = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-SOURCE", DisplayName = "Source", RegistrationStatus = "APPROVED" };
        var target = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-TARGET", DisplayName = "Target", RegistrationStatus = "APPROVED" };
        var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = source.Id, CustomerName = "Gamer", SessionStatus = "ACTIVE", AllocatedDurationMinutes = 60, EndTimeUtc = DateTime.UtcNow.AddMinutes(45) };
        db.AddRange(source, target, session);
        await db.SaveChangesAsync();

        var tracker = new DeviceConnectionTracker();
        tracker.Add("target", target.Id);
        var arena = new ArenaActionsService(db, new NoopHubContext(), tracker);

        await FluentActions.Invoking(() => arena.TransferSessionAsync(session.Id, target.Id, "Move", staff))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*assigned to an active station*");
        (await db.GamingSessions.FindAsync(session.Id))!.DeviceId.Should().Be(source.Id);

        db.Stations.Add(new Station
        {
            Id = Guid.NewGuid(),
            BranchId = target.BranchId,
            Code = "PC-TARGET",
            DisplayName = "Target",
            IsActive = true,
            DeviceId = target.Id
        });
        db.GamingSessions.Add(new GamingSession
        {
            Id = Guid.NewGuid(),
            DeviceId = target.Id,
            CustomerName = "Reserved Player",
            SessionStatus = "CREATED"
        });
        await db.SaveChangesAsync();

        await FluentActions.Invoking(() => arena.TransferSessionAsync(session.Id, target.Id, "Move", staff))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*active, paused, or reserved*");
        (await db.GamingSessions.FindAsync(session.Id))!.DeviceId.Should().Be(source.Id);
    }

    // AF02: a transfer is decided from a read of the session. If a pause, resume, extension or end
    // lands between that read and the save, the optimistic tokens must reject the transfer: the session
    // does not move, no hint reaches either PC, and the caller gets a conflict (HTTP 409) rather than an
    // unhandled error.
    [Theory]
    [InlineData("PAUSED")]
    [InlineData("COMPLETED")]
    public async Task ArenaActions_TransferRacingAnotherSessionChange_IsRejectedAsAConflictAndMovesNothing(string concurrentStatus)
    {
        var store = new InMemoryDatabaseRoot();
        var name = Guid.NewGuid().ToString();
        var race = new RaceBeforeSaveInterceptor();
        var raceOptions = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(name, store).AddInterceptors(race).Options;
        var plainOptions = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(name, store).Options;

        var staff = Guid.NewGuid();
        var source = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-SRC", DisplayName = "Source", RegistrationStatus = "APPROVED" };
        var target = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-DST", DisplayName = "Target", RegistrationStatus = "APPROVED" };
        var session = new GamingSession
        {
            Id = Guid.NewGuid(), DeviceId = source.Id, CustomerName = "Gamer", SessionStatus = "ACTIVE",
            AllocatedDurationMinutes = 60, EndTimeUtc = DateTime.UtcNow.AddMinutes(45)
        };
        await using (var seed = new GamingCafeDbContext(plainOptions))
        {
            seed.Devices.AddRange(source, target);
            seed.Stations.Add(new Station { Id = Guid.NewGuid(), BranchId = target.BranchId, Code = "PC-DST", DisplayName = "Target", IsActive = true, DeviceId = target.Id });
            seed.GamingSessions.Add(session);
            await seed.SaveChangesAsync();
        }

        var hub = new RecordingHubContext();
        var tracker = new DeviceConnectionTracker();
        tracker.Add("dst", target.Id);
        await using var db = new GamingCafeDbContext(raceOptions);
        var arena = new ArenaActionsService(db, hub, tracker);

        // Another admin action wins the race: it is committed after the transfer has read the session
        // and before the transfer saves.
        race.Arm(async () =>
        {
            await using var other = new GamingCafeDbContext(plainOptions);
            var racing = await other.GamingSessions.SingleAsync(s => s.Id == session.Id);
            racing.SessionStatus = concurrentStatus;
            racing.PausedAtUtc = concurrentStatus == "PAUSED" ? DateTime.UtcNow : null;
            racing.UpdatedAt = DateTime.UtcNow;
            await other.SaveChangesAsync();
        });

        await FluentActions.Invoking(() => arena.TransferSessionAsync(session.Id, target.Id, "Move", staff))
            .Should().ThrowAsync<SessionConflictException>()
            .WithMessage("*changed while it was being transferred*");
        race.Fired.Should().BeTrue("the competing change must really have landed between the read and the save");

        await using var verify = new GamingCafeDbContext(plainOptions);
        var stored = await verify.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
        stored.DeviceId.Should().Be(source.Id, "the losing transfer must not move the session");
        stored.SessionStatus.Should().Be(concurrentStatus, "the winning change stays authoritative");
        hub.Sent.Should().BeEmpty("no SessionStarted/SessionEnded hint may be sent for a transfer that did not commit");
        // The in-memory provider has no transactions, so whether the transfer's side rows (transfer, event, audit,
        // desired kiosk state) were rolled back is proven against real PostgreSQL in
        // Backend/Tests/IntegrationTests/SessionTransferRaceTests.cs.
    }

    [Fact]
    public void SessionConflict_IsAnInvalidOperation_SoEveryControllerThatMapsConflictsReturns409()
    {
        // ArenaActionsController maps InvalidOperationException to 409 Conflict; the transfer conflict
        // relies on that inheritance rather than a separate catch.
        typeof(InvalidOperationException).IsAssignableFrom(typeof(SessionConflictException)).Should().BeTrue();
    }

    /// <summary>Runs an action once, just before the first SaveChanges of the context it is attached to.</summary>
    private sealed class RaceBeforeSaveInterceptor : SaveChangesInterceptor
    {
        private Func<Task>? _race;
        public bool Fired { get; private set; }
        public void Arm(Func<Task> race) => _race = race;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var race = Interlocked.Exchange(ref _race, null);
            if (race != null)
            {
                await race();
                Fired = true;
            }
            return result;
        }
    }

    private sealed class RecordingHubContext : IHubContext<AgentHub>
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Sent { get; } = new();
        public IHubClients Clients => new RecordingClients(Sent);
        public IGroupManager Groups => throw new NotImplementedException();
        private sealed class RecordingClients(System.Collections.Concurrent.ConcurrentQueue<string> sent) : IHubClients
        {
            private IClientProxy Proxy() => new RecordingProxy(sent);
            public IClientProxy Group(string groupName) => Proxy();
            public IClientProxy All => Proxy();
            public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => Proxy();
            public IClientProxy Client(string connectionId) => Proxy();
            public IClientProxy Clients(IReadOnlyList<string> connectionIds) => Proxy();
            public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => Proxy();
            public IClientProxy Groups(IReadOnlyList<string> groupNames) => Proxy();
            public IClientProxy User(string userId) => Proxy();
            public IClientProxy Users(IReadOnlyList<string> userIds) => Proxy();
        }
        private sealed class RecordingProxy(System.Collections.Concurrent.ConcurrentQueue<string> sent) : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
            {
                sent.Enqueue(method);
                return Task.CompletedTask;
            }
        }
    }

    // R03.06: an installer or technician lease is bounded. Once it has expired, the station must be usable again without
    // waiting for the expiry sweep: booking and the destination of a transfer used to read the raw IsMaintenance flag.
    [Theory]
    [InlineData(-5, true)]    // expired five minutes ago: not in maintenance
    [InlineData(30, false)]   // still running: in maintenance
    [InlineData(null, false)] // no end time recorded (administrator maintenance): in maintenance until cleared
    public async Task Maintenance_IsJudgedByItsExpiry_ForBookingsAndTransferDestinations(int? minutesUntilEnd, bool usable)
    {
        await using var db = CreateDb();
        var staff = Guid.NewGuid();
        var customer = new Customer { Id = Guid.NewGuid(), CustomerCode = "C-M", Name = "Player", IsActive = true };
        var fromDevice = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-FROM", DisplayName = "From", RegistrationStatus = "APPROVED" };
        var maintained = new Device
        {
            Id = Guid.NewGuid(), DeviceCode = "PC-MAINT", DisplayName = "Maintained", RegistrationStatus = "APPROVED",
            IsMaintenance = true, MaintenanceReason = "Installer lease",
            MaintenanceUntilUtc = minutesUntilEnd is int m ? DateTime.UtcNow.AddMinutes(m) : null,
        };
        var session = new GamingSession
        {
            Id = Guid.NewGuid(), DeviceId = fromDevice.Id, CustomerName = "Gamer", SessionStatus = "ACTIVE",
            AllocatedDurationMinutes = 60, EndTimeUtc = DateTime.UtcNow.AddMinutes(40),
        };
        db.Customers.Add(customer);
        db.Devices.AddRange(fromDevice, maintained);
        db.Stations.Add(new Station { Id = Guid.NewGuid(), BranchId = maintained.BranchId, Code = "PC-MAINT", DisplayName = "Maintained", IsActive = true, DeviceId = maintained.Id });
        db.GamingSessions.Add(session);
        await db.SaveChangesAsync();

        var bookings = new BookingService(db, new StubSessionService());
        var tracker = new DeviceConnectionTracker();
        tracker.Add("conn-maint", maintained.Id);
        var arena = new ArenaActionsService(db, new NoopHubContext(), tracker);

        var book = () => bookings.CreateBookingAsync(customer.Id, maintained.Id, DateTime.UtcNow.AddHours(3), 60, null, staff);
        var transfer = () => arena.TransferSessionAsync(session.Id, maintained.Id, "Move", staff);

        if (usable)
        {
            (await book()).DeviceId.Should().Be(maintained.Id);
            (await transfer()).ToDeviceId.Should().Be(maintained.Id);
        }
        else
        {
            (await FluentActions.Invoking(book).Should().ThrowAsync<InvalidOperationException>()).WithMessage("*maintenance*");
            (await FluentActions.Invoking(transfer).Should().ThrowAsync<InvalidOperationException>()).WithMessage("*maintenance*");
            (await db.GamingSessions.FindAsync(session.Id))!.DeviceId.Should().Be(fromDevice.Id, "a refused transfer leaves the session where it was");
        }
    }

    private sealed class StubSessionService : IGamingSessionService
    {
        public Task<GamingSessionDto> StartSessionAsync(StartSessionRequestDto request, Guid adminUserId, CancellationToken ct = default) =>
            Task.FromResult(new GamingSessionDto { Id = Guid.NewGuid(), DeviceId = request.DeviceId, CustomerName = request.CustomerName, SessionStatus = "ACTIVE" });
        public Task<GamingSessionDto?> GetSessionByIdAsync(Guid sessionId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GamingSessionDto?> GetActiveSessionForDeviceAsync(Guid deviceId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<GamingSessionDto>> GetAllSessionsAsync(string? status = null, int limit = 100, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<GamingSessionDto>> GetActiveSessionsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GamingSessionDto> PauseSessionAsync(Guid sessionId, Guid adminUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GamingSessionDto> ResumeSessionAsync(Guid sessionId, Guid adminUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GamingSessionDto> ExtendSessionAsync(Guid sessionId, ExtendSessionRequestDto request, Guid adminUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GamingSessionDto> EndSessionAsync(Guid sessionId, Guid adminUserId, string reason = "ADMIN_ENDED", CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GamingSessionDto> CancelSessionAsync(Guid sessionId, Guid adminUserId, string reason = "ADMIN_CANCELLED", CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GamingSessionDto> ApplyDiscountAsync(Guid sessionId, ApplyDiscountRequestDto request, Guid adminUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<SessionPackageDto>> GetPackagesAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<SessionRateDto>> GetRatesAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<SessionEventDto>> GetSessionEventsAsync(Guid sessionId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PriceCalculationResultDto> CalculatePriceAsync(string pricingType, int durationMinutes, Guid? packageId = null, decimal discount = 0, CancellationToken ct = default, Guid? rateId = null) => throw new NotImplementedException();
        public Task<PriceCalculationResultDto> CreateQuoteAsync(CreateQuoteRequestDto request, Guid adminUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PriceCalculationResultDto?> GetQuoteAsync(Guid quoteId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<SessionExtensionRequestDto> RequestExtensionAsync(Guid deviceId, int additionalMinutes, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<SessionExtensionRequestDto>> GetPendingExtensionRequestsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<SessionExtensionRequestDto> ReviewExtensionRequestAsync(Guid requestId, ReviewExtensionRequestDto request, Guid adminUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SyncSessionTimersAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class NoopHubContext : IHubContext<AgentHub>
    {
        public IHubClients Clients => new NoopClients();
        public IGroupManager Groups => throw new NotImplementedException();
        private sealed class NoopClients : IHubClients
        {
            public IClientProxy Group(string groupName) => new NoopProxy();
            public IClientProxy All => new NoopProxy();
            public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => new NoopProxy();
            public IClientProxy Client(string connectionId) => new NoopProxy();
            public IClientProxy Clients(IReadOnlyList<string> connectionIds) => new NoopProxy();
            public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => new NoopProxy();
            public IClientProxy Groups(IReadOnlyList<string> groupNames) => new NoopProxy();
            public IClientProxy User(string userId) => new NoopProxy();
            public IClientProxy Users(IReadOnlyList<string> userIds) => new NoopProxy();
        }
        private sealed class NoopProxy : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default) => Task.CompletedTask;
        }
    }
}
