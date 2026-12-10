using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GamingCafe.IntegrationTests;

[Collection("Global billing settings")]
public class Tasks11To14PostgreSqlTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    public Tasks11To14PostgreSqlTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private static HttpClient ClientFor(WebApplicationFactory<Program> factory, IJwtTokenService jwt, User user, params string[] roles)
    {
        var client = factory.CreateClient();
        var token = jwt.GenerateUserToken(user, roles, Array.Empty<string>());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task Pos_PostgreSql_QuotesReplaysAndConcurrentSalesPreserveStock()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        db.Database.IsNpgsql().Should().BeTrue();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var staff = await IntegrationTestUser.CreateAsync(db);
        var admin = await IntegrationTestUser.CreateAsync(db);
        var customer = new Customer { CustomerCode = $"P-{Guid.NewGuid():N}"[..18], Name = "POS verification customer", IsActive = true };
        db.Customers.Add(customer);
        foreach (var (user, code) in new[] { (staff, "STAFF"), (admin, "ADMIN") })
        {
            var role = await db.Roles.SingleAsync(r => r.Code == code);
            db.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = role.Id });
        }
        await db.SaveChangesAsync();

        using var staffClient = ClientFor(_factory, jwt, staff, "STAFF");
        using var adminClient = ClientFor(_factory, jwt, admin, "ADMIN");
        using var anonymous = _factory.CreateClient();
        var pos = scope.ServiceProvider.GetRequiredService<PosService>();
        var category = await pos.CreateCategoryAsync($"POS verification {Guid.NewGuid():N}", admin.Id);
        var product = await pos.CreateProductAsync(category.Id, "Tea", 12.50m, 2, true, admin.Id);
        var second = await pos.CreateProductAsync(category.Id, "Water", 5m, 3, true, admin.Id);
        const string orders = "/api/pos/orders";
        var items = new[] { new { productId = product.Id, quantity = 2 } };
        var request = new { items, paymentMethod = "CASH", customerId = customer.Id, requestId = Guid.NewGuid(), expectedTotal = 25m };

        (await anonymous.PostAsJsonAsync(orders, request)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await staffClient.PostAsJsonAsync("/api/pos/categories", new { name = "Forbidden" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.PutAsJsonAsync($"/api/pos/products/{product.Id}", new { restockDelta = 1 }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.PostAsJsonAsync(orders, request with { paymentMethod = "INVALID" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await staffClient.PostAsJsonAsync(orders, request with { expectedTotal = 1m })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await staffClient.PostAsJsonAsync(orders, new { items, request.paymentMethod, customerId = Guid.NewGuid() }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        var quote = await staffClient.PostAsJsonAsync(orders + "/quote", new { items });
        quote.StatusCode.Should().Be(HttpStatusCode.OK);
        (await quote.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totalAmount").GetDecimal().Should().Be(25m);

        var failed = await staffClient.PostAsJsonAsync(orders, new
        {
            items = new[] { new { productId = second.Id, quantity = 1 }, new { productId = product.Id, quantity = 3 } },
            request.paymentMethod
        });
        failed.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var conflict = await failed.Content.ReadFromJsonAsync<JsonElement>();
        conflict.GetProperty("code").GetString().Should().Be("INSUFFICIENT_STOCK");
        conflict.GetProperty("availableQuantity").GetInt32().Should().Be(2);
        (await db.PosProducts.AsNoTracking().SingleAsync(p => p.Id == second.Id)).StockQuantity.Should().Be(3);

        var concurrent = await Task.WhenAll(
            staffClient.PostAsJsonAsync(orders, request),
            staffClient.PostAsJsonAsync(orders, request),
            staffClient.PostAsJsonAsync(orders, request with { requestId = Guid.NewGuid() }));
        // A distinct request may win the race. Exactly one row and one stock movement survive either way.
        var accepted = concurrent.Where(response => response.StatusCode == HttpStatusCode.OK).ToArray();
        accepted.Length.Should().BeInRange(1, 2);
        concurrent.Count(response => response.StatusCode == HttpStatusCode.Conflict).Should().Be(3 - accepted.Length);
        var order = await accepted[0].Content.ReadFromJsonAsync<JsonElement>();
        var orderId = order.GetProperty("id").GetGuid();
        foreach (var response in accepted.Skip(1))
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid().Should().Be(orderId);
        var replay = await staffClient.PostAsJsonAsync(orders, request with { requestId = orderId });
        replay.StatusCode.Should().Be(HttpStatusCode.OK);
        (await adminClient.PostAsJsonAsync(orders, request with { requestId = orderId })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await staffClient.PostAsJsonAsync(orders, request with { requestId = orderId, paymentMethod = "CARD" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        order.GetProperty("totalAmount").GetDecimal().Should().Be(25m);
        using var reloadedFactory = new WebApplicationFactory<Program>();
        using var reloadedClient = ClientFor(reloadedFactory, jwt, staff, "STAFF");
        var persisted = await reloadedClient.GetFromJsonAsync<JsonElement>(orders);
        var reloadedOrder = persisted.EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == orderId);
        reloadedOrder.GetProperty("items")[0].GetProperty("lineTotal").GetDecimal().Should().Be(25m);
        reloadedOrder.GetProperty("customerId").GetGuid().Should().Be(customer.Id);
        reloadedOrder.GetProperty("customer").GetProperty("name").GetString().Should().Be(customer.Name);
        (await db.PosProducts.AsNoTracking().SingleAsync(p => p.Id == product.Id)).StockQuantity.Should().Be(0);
        (await db.PosStockMovements.CountAsync(m => m.ProductId == product.Id && m.MovementType == "SALE")).Should().Be(1);
        (await db.PosOrderItems.CountAsync(item => item.ProductId == product.Id)).Should().Be(1);

        var cancelPath = $"{orders}/{orderId}/cancel";
        var cancellation = new { reason = "Verification reversal" };
        (await staffClient.PostAsJsonAsync(cancelPath, cancellation)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var reversals = await Task.WhenAll(adminClient.PostAsJsonAsync(cancelPath, cancellation), adminClient.PostAsJsonAsync(cancelPath, cancellation));
        reversals.Select(response => response.StatusCode).Should().BeEquivalentTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
        (await adminClient.PostAsJsonAsync(cancelPath, cancellation)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await db.PosProducts.AsNoTracking().SingleAsync(p => p.Id == product.Id)).StockQuantity.Should().Be(2);
        (await db.PosStockMovements.CountAsync(m => m.ReferenceId == orderId && m.MovementType == "REVERSAL")).Should().Be(1);

        var saleAndRestock = await Task.WhenAll(
            staffClient.PostAsJsonAsync(orders, request with { requestId = Guid.NewGuid() }),
            adminClient.PutAsJsonAsync($"/api/pos/products/{product.Id}", new
            {
                restockDelta = 3, reason = "Verification restock"
            }));
        saleAndRestock.Should().OnlyContain(response => response.StatusCode == HttpStatusCode.OK);
        var restocked = await db.PosProducts.AsNoTracking().SingleAsync(p => p.Id == product.Id);
        restocked.StockQuantity.Should().Be(3);
        restocked.Name.Should().Be(product.Name);
        restocked.SellingPrice.Should().Be(product.SellingPrice);
        restocked.IsAvailable.Should().BeTrue();

        var refreshedProducts = await reloadedClient.GetFromJsonAsync<JsonElement>("/api/pos/products");
        refreshedProducts.EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == product.Id)
            .GetProperty("stockQuantity").GetInt32().Should().Be(3);
        var refreshedMovements = await reloadedClient.GetFromJsonAsync<JsonElement>($"/api/pos/stock-movements?productId={product.Id}");
        var orderMovements = refreshedMovements.EnumerateArray()
            .Where(row => row.GetProperty("referenceId").ValueKind == JsonValueKind.String &&
                row.GetProperty("referenceId").GetGuid() == orderId).ToArray();
        orderMovements.Should().HaveCount(2);
        var reversal = orderMovements.Single(row => row.GetProperty("movementType").GetString() == "REVERSAL");
        reversal.GetProperty("quantityDelta").GetInt32().Should().Be(2);
        reversal.GetProperty("reason").GetString().Should().Be(cancellation.reason);
        refreshedMovements.EnumerateArray().Should().ContainSingle(row =>
            row.GetProperty("movementType").GetString() == "RESTOCK" && row.GetProperty("quantityDelta").GetInt32() == 3);
    }

    [Fact]
    public async Task BookingConversion_PostgreSql_PersistsOneSessionWithInvoiceAcrossRetries()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var staffRole = await db.Roles.SingleAsync(r => r.Code == "STAFF");
        var staff = await IntegrationTestUser.CreateAsync(db);
        var password = $"Fixture-{Guid.NewGuid():N}!";
        staff.PasswordHash = BCrypt.Net.BCrypt.HashPassword(password);
        db.UserRoles.Add(new UserRole { UserId = staff.Id, RoleId = staffRole.Id });
        var device = new Device { DeviceCode = $"CV-{Guid.NewGuid():N}"[..12], DisplayName = "Conversion fixture", RegistrationStatus = "APPROVED" };
        var customer = new Customer { CustomerCode = $"CV-{Guid.NewGuid():N}"[..12], Name = "Conversion customer", IsActive = true };
        db.AddRange(device, customer);
        var rate = new SessionRate { Name = $"Conversion {Guid.NewGuid():N}"[..22], HourlyRate = 60m, IsActive = true, IsDefault = true };
        if (!await db.SessionRates.AnyAsync(r => r.IsActive && r.IsDefault)) db.SessionRates.Add(rate);
        await db.SaveChangesAsync();

        var keys = new[] { BillingSettingKeys.TaxPercent, BillingSettingKeys.TaxMethod };
        var savedSettings = await db.SystemSettings.AsNoTracking().Where(s => keys.Contains(s.SettingKey)).ToListAsync();
        var settings = new SystemSettingsRepository(db);
        try
        {
            await settings.SetSettingValueAsync(BillingSettingKeys.TaxPercent, "18");
            await settings.SetSettingValueAsync(BillingSettingKeys.TaxMethod, "\"EXCLUSIVE\"");

            using var client = _factory.CreateClient();
            var login = await client.PostAsJsonAsync("/api/auth/login", new { staff.Username, password });
            login.StatusCode.Should().Be(HttpStatusCode.OK);
            var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var requestedBooking = new
            {
                customerId = customer.Id, deviceId = device.Id, startTimeUtc = DateTime.UtcNow.AddMinutes(1), durationMinutes = 721
            };
            var create = await client.PostAsJsonAsync("/api/bookings", requestedBooking);
            create.StatusCode.Should().Be(HttpStatusCode.OK);
            var bookingId = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            var bookingPath = $"/api/bookings/{bookingId}";
            var conversionPath = bookingPath + "/convert-session";
            (await client.PostAsync(conversionPath, null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await client.PostAsync(bookingPath + "/confirm", null)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await client.PostAsync(conversionPath, null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await db.GamingSessions.AsNoTracking().AnyAsync(s => s.DeviceId == device.Id)).Should().BeFalse();
            (await db.StationBookings.AsNoTracking().SingleAsync(b => b.Id == bookingId)).Status.Should().Be("CONFIRMED");
            (await client.PutAsJsonAsync(bookingPath, requestedBooking with { durationMinutes = 60 }))
                .StatusCode.Should().Be(HttpStatusCode.OK);

            var responses = await Task.WhenAll(client.PostAsync(conversionPath, null), client.PostAsync(conversionPath, null));
            responses.Select(r => r.StatusCode).Should().BeEquivalentTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
            var conversion = await responses.Single(r => r.IsSuccessStatusCode).Content.ReadFromJsonAsync<JsonElement>();
            var sessionId = conversion.GetProperty("session").GetProperty("id").GetGuid();
            conversion.GetProperty("booking").GetProperty("convertedSessionId").GetGuid().Should().Be(sessionId);
            (await client.PostAsync(conversionPath, null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await client.PostAsJsonAsync(bookingPath + "/cancel", new { reason = "Already converted" }))
                .StatusCode.Should().Be(HttpStatusCode.Conflict);

            var booking = await db.StationBookings.AsNoTracking().SingleAsync(b => b.Id == bookingId);
            booking.Status.Should().Be("CONVERTED");
            booking.ConvertedSessionId.Should().Be(sessionId);
            var session = await db.GamingSessions.AsNoTracking().SingleAsync(s => s.DeviceId == device.Id);
            session.Id.Should().Be(sessionId);
            session.CustomerId.Should().Be(customer.Id);
            var invoice = await db.SessionInvoices.AsNoTracking().SingleAsync(i => i.SessionId == sessionId);
            invoice.TaxPercentageSnapshot.Should().Be(18m);
            invoice.TotalAmount.Should().Be(session.TotalAmount);
            var refreshed = await client.GetFromJsonAsync<JsonElement>($"/api/bookings?deviceId={device.Id}&status=CONVERTED");
            refreshed.EnumerateArray().Single().GetProperty("convertedSessionId").GetGuid().Should().Be(sessionId);
        }
        finally
        {
            db.ChangeTracker.Clear();
            db.SystemSettings.RemoveRange(await db.SystemSettings.Where(s => keys.Contains(s.SettingKey)).ToListAsync());
            await db.SaveChangesAsync();
            db.SystemSettings.AddRange(savedSettings);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Task11_PostgreSql_NotificationsPersistPerUser_WithStrictIsolation()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        db.Database.IsNpgsql().Should().BeTrue();

        var adminRole = await db.Roles.FirstAsync(r => r.Code == "ADMIN");
        var userA = await IntegrationTestUser.CreateAsync(db);
        var userB = await IntegrationTestUser.CreateAsync(db);
        db.UserRoles.AddRange(
            new UserRole { UserId = userA.Id, RoleId = adminRole.Id },
            new UserRole { UserId = userB.Id, RoleId = adminRole.Id });

        var outbox = new NotificationOutbox
        {
            Id = Guid.NewGuid(),
            EventType = "PAYMENT_CONFIRMED",
            TargetGroup = "AdminDashboard",
            MethodName = "PaymentConfirmed",
            PayloadJson = "{\"amount\":225.00}",
            Status = "DELIVERED",
            CreatedAtUtc = DateTime.UtcNow,
            DeliveredAtUtc = DateTime.UtcNow
        };
        db.NotificationOutbox.Add(outbox);
        await db.SaveChangesAsync();

        var clientA = ClientFor(_factory, jwt, userA, "ADMIN");
        var clientB = ClientFor(_factory, jwt, userB, "ADMIN");

        var listA = await clientA.GetFromJsonAsync<JsonElement>("/api/notifications?status=UNREAD");
        listA.GetProperty("unreadCount").GetInt32().Should().BeGreaterThanOrEqualTo(1);
        var notifA = listA.GetProperty("items").EnumerateArray().First(i => i.GetProperty("sourceOutboxId").GetGuid() == outbox.Id);
        var notifAId = notifA.GetProperty("id").GetGuid();

        // User B cannot mark User A's notification read
        var crossRead = await clientB.PostAsync($"/api/notifications/{notifAId}/read", null);
        crossRead.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // User A marks own item read -> persists across fresh requests while User B retains their unread copy
        var markA = await clientA.PostAsync($"/api/notifications/{notifAId}/read", null);
        markA.StatusCode.Should().Be(HttpStatusCode.OK);
        var markedBody = await markA.Content.ReadFromJsonAsync<JsonElement>();
        markedBody.GetProperty("isRead").GetBoolean().Should().BeTrue();
        markedBody.GetProperty("status").GetString().Should().Be("READ");

        var listB = await clientB.GetFromJsonAsync<JsonElement>("/api/notifications?status=UNREAD");
        listB.GetProperty("items").EnumerateArray().Any(i => i.GetProperty("sourceOutboxId").GetGuid() == outbox.Id).Should().BeTrue();
    }

    [Fact]
    public async Task Task12And13_PostgreSql_ReportsReconcileBranchesAndInventory_AndRbacMatrixEnforced()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();

        var adminRole = await db.Roles.FirstAsync(r => r.Code == "ADMIN");
        var staffRole = await db.Roles.FirstAsync(r => r.Code == "STAFF");
        var adminUser = await IntegrationTestUser.CreateAsync(db);
        var staffUser = await IntegrationTestUser.CreateAsync(db);
        db.UserRoles.AddRange(
            new UserRole { UserId = adminUser.Id, RoleId = adminRole.Id },
            new UserRole { UserId = staffUser.Id, RoleId = staffRole.Id });

        var cat = new PosCategory { Id = Guid.NewGuid(), Name = $"Cat-{Guid.NewGuid():N}"[..16], IsActive = true };
        var prod = new PosProduct { Id = Guid.NewGuid(), CategoryId = cat.Id, Name = "Water Bottle", SellingPrice = 30m, StockQuantity = 10, IsAvailable = true };
        db.PosCategories.Add(cat);
        db.PosProducts.Add(prod);
        db.PosStockMovements.Add(new PosStockMovement { Id = Guid.NewGuid(), ProductId = prod.Id, MovementType = "RESTOCK", QuantityDelta = 10, Reason = "PG integration seed", RecordedByUserId = adminUser.Id });
        await db.SaveChangesAsync();

        var unauth = _factory.CreateClient();
        (await unauth.GetAsync("/api/notifications")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await unauth.GetAsync("/api/reports/inventory")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var staffClient = ClientFor(_factory, jwt, staffUser, "STAFF");
        (await staffClient.GetAsync("/api/reports/summary")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.GetAsync("/api/reports/branches")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.GetAsync("/api/reports/inventory")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.GetAsync("/api/reports/notifications")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.GetAsync("/api/roles/matrix")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.GetAsync("/api/devices/logs/audit")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.PostAsJsonAsync($"/api/customers/{Guid.NewGuid()}/wallet/top-ups", new { amount = 100m, idempotencyKey = "k" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.PostAsJsonAsync($"/api/billing/invoices/{Guid.NewGuid()}/wallet-refunds", new { amount = 10m, idempotencyKey = "k", reason = "test" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var adminClient = ClientFor(_factory, jwt, adminUser, "ADMIN");
        var branches = await adminClient.GetFromJsonAsync<JsonElement>("/api/reports/branches");
        branches.GetArrayLength().Should().BeGreaterThanOrEqualTo(1);

        var invRes = await adminClient.GetFromJsonAsync<JsonElement>("/api/reports/inventory");
        invRes.GetProperty("summary").GetProperty("costValuationAvailable").GetBoolean().Should().BeFalse();
        invRes.GetProperty("summary").GetProperty("stockRetailValue").GetDecimal().Should().BeGreaterThanOrEqualTo(300m);
        invRes.GetProperty("movements").EnumerateArray().Any(m => m.GetProperty("productName").GetString() == "Water Bottle").Should().BeTrue();

        var invCsv = await adminClient.GetAsync("/api/reports/export/inventory.csv");
        invCsv.StatusCode.Should().Be(HttpStatusCode.OK);
        (await invCsv.Content.ReadAsStringAsync()).Should().Contain("Water Bottle");

        var matrix = await adminClient.GetFromJsonAsync<JsonElement>("/api/roles/matrix");
        matrix.GetArrayLength().Should().BeGreaterThanOrEqualTo(11);
    }

    [Fact]
    public async Task Task14_PostgreSql_WalletTopUp_ConcurrentDebitSerializable_AndRefundLifecycle()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();

        var adminRole = await db.Roles.FirstAsync(r => r.Code == "ADMIN");
        var staffRole = await db.Roles.FirstAsync(r => r.Code == "STAFF");
        var adminUser = await IntegrationTestUser.CreateAsync(db);
        var staffUser = await IntegrationTestUser.CreateAsync(db);
        db.UserRoles.AddRange(
            new UserRole { UserId = adminUser.Id, RoleId = adminRole.Id },
            new UserRole { UserId = staffUser.Id, RoleId = staffRole.Id });

        var customer = new Customer
        {
            Id = Guid.NewGuid(),
            CustomerCode = $"PGW-{Guid.NewGuid():N}"[..12],
            Name = "PG Wallet Player",
            IsActive = true
        };
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = $"PCW-{Guid.NewGuid():N}"[..10], DisplayName = "Wallet Rig", RegistrationStatus = "APPROVED" };
        db.Customers.Add(customer);
        db.Devices.Add(device);

        var session = new GamingSession
        {
            Id = Guid.NewGuid(),
            DeviceId = device.Id,
            CustomerId = customer.Id,
            CustomerName = customer.Name,
            SessionStatus = "ACTIVE",
            PricingType = "HOURLY",
            AppliedRateName = "Standard",
            AppliedHourlyRate = 180m,
            AllocatedDurationMinutes = 60,
            StartTimeUtc = DateTime.UtcNow,
            EndTimeUtc = DateTime.UtcNow.AddMinutes(60),
            TotalAmount = 180m,
            PaymentStatus = "PENDING"
        };
        var invoice = new SessionInvoice
        {
            Id = Guid.NewGuid(),
            SessionId = session.Id,
            InvoiceNumber = $"INV-PGW-{Guid.NewGuid():N}"[..16],
            Subtotal = 180m,
            TotalAmount = 180m,
            Currency = "INR",
            InvoiceStatus = "ISSUED"
        };
        db.GamingSessions.Add(session);
        db.SessionInvoices.Add(invoice);
        await db.SaveChangesAsync();

        var adminClient = ClientFor(_factory, jwt, adminUser, "ADMIN");
        var staffClient = ClientFor(_factory, jwt, staffUser, "STAFF");

        // 1. Provision & Cash top-up INR 200
        (await adminClient.PostAsJsonAsync($"/api/customers/{customer.Id}/wallet", new { currency = "INR" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var topUpPath = $"/api/customers/{customer.Id}/wallet/top-ups";
        var topUpRequest = new
        {
            amount = 200m,
            idempotencyKey = $"pg-topup-{Guid.NewGuid():N}",
            reference = "PG-RCPT-1",
            reason = "PG wallet test top-up"
        };
        var topUpRes = await adminClient.PostAsJsonAsync(topUpPath, topUpRequest);
        topUpRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var topUp = await topUpRes.Content.ReadFromJsonAsync<JsonElement>();
        topUp.GetProperty("wallet").GetProperty("balance").GetDecimal().Should().Be(200m);
        var topUpReplay = await adminClient.PostAsJsonAsync(topUpPath, topUpRequest);
        topUpReplay.StatusCode.Should().Be(HttpStatusCode.OK);
        var replayed = await topUpReplay.Content.ReadFromJsonAsync<JsonElement>();
        replayed.GetProperty("idempotentReplay").GetBoolean().Should().BeTrue();
        replayed.GetProperty("transaction").GetProperty("id").GetGuid()
            .Should().Be(topUp.GetProperty("transaction").GetProperty("id").GetGuid());

        // 2. Two concurrent HTTP wallet debits of 180m with DISTINCT keys: exactly ONE succeeds, ONE fails (no overspend / double pay)
        var t1 = staffClient.PostAsJsonAsync($"/api/billing/invoices/{invoice.Id}/wallet-debits", new { amount = 180m, idempotencyKey = $"pg-d1-{Guid.NewGuid():N}", allowPartial = false });
        var t2 = staffClient.PostAsJsonAsync($"/api/billing/invoices/{invoice.Id}/wallet-debits", new { amount = 180m, idempotencyKey = $"pg-d2-{Guid.NewGuid():N}", allowPartial = false });
        var responses = await Task.WhenAll(t1, t2);
        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).Should().Be(1);

        var afterDebitWallet = await staffClient.GetFromJsonAsync<JsonElement>($"/api/customers/{customer.Id}/wallet");
        afterDebitWallet.GetProperty("balance").GetDecimal().Should().Be(20m);

        // 3. Refund 180m back to wallet (ADMIN+) -> balance becomes 200m
        var refundRes = await adminClient.PostAsJsonAsync($"/api/billing/invoices/{invoice.Id}/wallet-refunds", new
        {
            amount = 180m,
            idempotencyKey = $"pg-ref-{Guid.NewGuid():N}",
            reason = "PG wallet refund verification"
        });
        refundRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var refundJson = await refundRes.Content.ReadFromJsonAsync<JsonElement>();
        refundJson.GetProperty("wallet").GetProperty("balance").GetDecimal().Should().Be(200m);
        refundJson.GetProperty("invoiceStatus").GetString().Should().Be("REFUNDED");
        (await db.CustomerWallets.AsNoTracking().SingleAsync(w => w.CustomerId == customer.Id)).Balance.Should().Be(200m);
        (await db.WalletTransactions.AsNoTracking().CountAsync(t => t.CustomerId == customer.Id)).Should().Be(3);

        var ledger = await staffClient.GetFromJsonAsync<JsonElement>($"/api/customers/{customer.Id}/wallet/transactions");
        ledger.GetProperty("totalCount").GetInt32().Should().Be(3); // TOP_UP, DEBIT, REFUND

        var filteredDebit = await staffClient.GetFromJsonAsync<JsonElement>($"/api/customers/{customer.Id}/wallet/transactions?type=DEBIT&offset=0&limit=1");
        filteredDebit.GetProperty("totalCount").GetInt32().Should().Be(1);
        filteredDebit.GetProperty("items").EnumerateArray().Single().GetProperty("transactionType").GetString().Should().Be("DEBIT");

        var pagedLedger = await staffClient.GetFromJsonAsync<JsonElement>($"/api/customers/{customer.Id}/wallet/transactions?offset=1&limit=2");
        pagedLedger.GetProperty("totalCount").GetInt32().Should().Be(3);
        pagedLedger.GetProperty("items").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task Task15And16_PostgreSql_RestrictedUserBypass_AndPersistenceAcrossRequests()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();

        var keys = new[] { BillingSettingKeys.TaxPercent, BillingSettingKeys.TaxMethod, BillingSettingKeys.ZeroTaxApproved, "cafe_name" };
        var savedSettings = await db.SystemSettings.AsNoTracking().Where(s => keys.Contains(s.SettingKey)).ToListAsync();

        var superRole = await db.Roles.FirstAsync(r => r.Code == "SUPER_ADMIN");
        var adminRole = await db.Roles.FirstAsync(r => r.Code == "ADMIN");
        var staffRole = await db.Roles.FirstAsync(r => r.Code == "STAFF");

        var super1 = await IntegrationTestUser.CreateAsync(db);
        var super2 = await IntegrationTestUser.CreateAsync(db);
        var adminUser = await IntegrationTestUser.CreateAsync(db);
        var staffUser = await IntegrationTestUser.CreateAsync(db);
        db.UserRoles.AddRange(
            new UserRole { UserId = super1.Id, RoleId = superRole.Id },
            new UserRole { UserId = super2.Id, RoleId = superRole.Id },
            new UserRole { UserId = adminUser.Id, RoleId = adminRole.Id },
            new UserRole { UserId = staffUser.Id, RoleId = staffRole.Id });
        await db.SaveChangesAsync();

        var superClient = ClientFor(_factory, jwt, super1, "SUPER_ADMIN");
        var adminClient = ClientFor(_factory, jwt, adminUser, "ADMIN");
        var staffClient = ClientFor(_factory, jwt, staffUser, "STAFF");
        var unauthClient = _factory.CreateClient();

        try
        {
            // Task 15: Unauthenticated -> 401; STAFF -> 403 on all privileged APIs; ADMIN -> 403 on SUPER_ADMIN endpoints; self-demotion -> 409
            (await unauthClient.GetAsync("/api/customers")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await staffClient.PostAsJsonAsync("/api/customers", new { name = "Blocked", phone = "1234567", isActive = true })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await staffClient.PutAsJsonAsync($"/api/customers/{Guid.NewGuid()}", new { name = "Blocked", phone = "1234567", isActive = true })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await staffClient.GetAsync("/api/users")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await staffClient.PostAsJsonAsync("/api/users", new { username = "x1", email = "x1@t.com", password = "Password123!", roles = new[] { "STAFF" } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await staffClient.PutAsJsonAsync($"/api/users/{staffUser.Id}/roles", new { roles = new[] { "ADMIN" } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await staffClient.PostAsJsonAsync("/api/pricing/rates", new { name = "X", hourlyRate = 100m, minimumCharge = 20m, isActive = true })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await staffClient.PutAsJsonAsync($"/api/settings/{BillingSettingKeys.TaxPercent}", "12")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await staffClient.GetAsync("/api/devices/logs/audit")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await staffClient.GetAsync("/api/reports/export/sessions.csv")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await staffClient.GetAsync("/api/reports/export/inventory.csv")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await staffClient.PostAsJsonAsync($"/api/customers/{Guid.NewGuid()}/wallet", new { currency = "INR" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await staffClient.PostAsJsonAsync($"/api/billing/invoices/{Guid.NewGuid()}/cash-refunds", new { amount = 10m, idempotencyKey = "k", allowPartial = false })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await staffClient.PostAsJsonAsync($"/api/billing/invoices/{Guid.NewGuid()}/void", new { reason = "nope" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await staffClient.PostAsync($"/api/devices/approvals/{Guid.NewGuid()}/approve", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await staffClient.PostAsync($"/api/devices/approvals/{Guid.NewGuid()}/reject", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            (await adminClient.PutAsJsonAsync($"/api/settings/{BillingSettingKeys.TaxPercent}", "12")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await adminClient.PutAsJsonAsync("/api/settings/max_pending_devices", "42")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await adminClient.PostAsJsonAsync("/api/users", new { username = $"adm-{Guid.NewGuid():N}"[..10], email = "adm@t.com", password = "Password123!", roles = new[] { "ADMIN" } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await adminClient.PutAsJsonAsync($"/api/users/{staffUser.Id}/roles", new { roles = new[] { "SUPER_ADMIN" } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await adminClient.PutAsJsonAsync($"/api/users/{super1.Id}/status", false)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await superClient.PutAsJsonAsync($"/api/users/{super1.Id}/roles", new { roles = new[] { "ADMIN" } })).StatusCode.Should().Be(HttpStatusCode.Conflict);

            // Task 16: Real PostgreSQL persistence across fresh requests for customer, staff, settings, pricing, quote, wallet
            var custRes = await adminClient.PostAsJsonAsync("/api/customers", new { name = "Persist Player", phone = $"+91{Random.Shared.Next(700000000, 999999999)}", email = $"persist-{Guid.NewGuid():N}@t.com", isActive = true });
            custRes.StatusCode.Should().Be(HttpStatusCode.Created);
            var createdCust = await custRes.Content.ReadFromJsonAsync<JsonElement>();
            var custId = createdCust.GetProperty("id").GetGuid();

            var updCust = await adminClient.PutAsJsonAsync($"/api/customers/{custId}", new { name = "Persist Player Edited", phone = createdCust.GetProperty("phone").GetString(), email = createdCust.GetProperty("email").GetString(), isActive = true });
            updCust.StatusCode.Should().Be(HttpStatusCode.OK);
            var searchRes = await staffClient.GetFromJsonAsync<JsonElement>("/api/customers?search=Persist%20Player%20Edited");
            searchRes.GetArrayLength().Should().BeGreaterThanOrEqualTo(1);

            var newStaffUsername = $"staff-{Guid.NewGuid():N}"[..12];
            var createStaffRes = await adminClient.PostAsJsonAsync("/api/users", new { username = newStaffUsername, email = $"{newStaffUsername}@t.com", password = "Password123!", roles = new[] { "STAFF" } });
            createStaffRes.StatusCode.Should().Be(HttpStatusCode.Created);
            var listUsers = await adminClient.GetFromJsonAsync<JsonElement>($"/api/users?search={newStaffUsername}");
            listUsers.EnumerateArray().Any(u => u.GetProperty("username").GetString() == newStaffUsername).Should().BeTrue();

            (await superClient.PutAsJsonAsync($"/api/settings/{BillingSettingKeys.TaxPercent}", "10")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await superClient.PutAsJsonAsync($"/api/settings/{BillingSettingKeys.TaxMethod}", "\"EXCLUSIVE\"")).StatusCode.Should().Be(HttpStatusCode.OK);
            var rateRes = await adminClient.PostAsJsonAsync("/api/pricing/rates", new { name = $"PG-Rate-{Guid.NewGuid():N}"[..16], hourlyRate = 200m, minimumCharge = 0m, isActive = true, isDefault = false });
            rateRes.StatusCode.Should().Be(HttpStatusCode.OK);
            var rateId = (await rateRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

            var persistedSettings = await staffClient.GetFromJsonAsync<JsonElement>("/api/settings");
            persistedSettings.GetProperty(BillingSettingKeys.TaxPercent).GetString().Should().Be("10");

            var quoteRes = await staffClient.GetFromJsonAsync<JsonElement>($"/api/sessions/calculate-price?pricingType=HOURLY&durationMinutes=60&rateId={rateId}");
            quoteRes.GetProperty("baseAmount").GetDecimal().Should().Be(200m);
            quoteRes.GetProperty("taxAmount").GetDecimal().Should().Be(20m);
            quoteRes.GetProperty("totalAmount").GetDecimal().Should().Be(220m);
        }
        finally
        {
            db.ChangeTracker.Clear();
            db.SystemSettings.RemoveRange(await db.SystemSettings.Where(s => keys.Contains(s.SettingKey)).ToListAsync());
            db.SystemSettings.AddRange(savedSettings);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task A04_CustomerAndUserServerPaginationFilteringSorting_AndHistory_PersistAndVerifyOverHttp()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();

        var superRole = await db.Roles.FirstAsync(r => r.Code == "SUPER_ADMIN");
        var adminRole = await db.Roles.FirstAsync(r => r.Code == "ADMIN");
        var staffRole = await db.Roles.FirstAsync(r => r.Code == "STAFF");

        var owner = await IntegrationTestUser.CreateAsync(db);
        var manager = await IntegrationTestUser.CreateAsync(db);
        var staffA = await IntegrationTestUser.CreateAsync(db);
        var staffB = await IntegrationTestUser.CreateAsync(db);
        db.UserRoles.AddRange(
            new UserRole { UserId = owner.Id, RoleId = superRole.Id },
            new UserRole { UserId = manager.Id, RoleId = adminRole.Id },
            new UserRole { UserId = staffA.Id, RoleId = staffRole.Id },
            new UserRole { UserId = staffB.Id, RoleId = staffRole.Id });

        var device = new Device { Id = Guid.NewGuid(), DeviceCode = $"PCA04-{Guid.NewGuid():N}"[..12], DisplayName = "A04 Rig", RegistrationStatus = "APPROVED" };
        db.Devices.Add(device);
        await db.SaveChangesAsync();

        var ownerClient = ClientFor(_factory, jwt, owner, "SUPER_ADMIN");
        var managerClient = ClientFor(_factory, jwt, manager, "ADMIN");
        var staffClient = ClientFor(_factory, jwt, staffA, "STAFF");

        var tag = Guid.NewGuid().ToString("N")[..8];
        // Validation check: bad phone/email -> 400
        (await managerClient.PostAsJsonAsync("/api/customers", new { name = $"Bad-{tag}", phone = "12", isActive = true })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await managerClient.PostAsJsonAsync("/api/customers", new { name = $"Bad-{tag}", email = "invalid-email", isActive = true })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Create 3 customers (2 active, 1 inactive) with same tag
        var createdIds = new List<Guid>();
        foreach (var (suffix, active) in new[] { ("Zulu", true), ("Alpha", true), ("Inactive", false) })
        {
            var resp = await managerClient.PostAsJsonAsync("/api/customers", new
            {
                name = $"A04-{tag}-{suffix}",
                phone = $"+91 9{Random.Shared.Next(100000000, 999999999)}",
                email = $"a04-{tag}-{suffix.ToLowerInvariant()}@gcms.test",
                isActive = active
            });
            resp.StatusCode.Should().Be(HttpStatusCode.Created);
            createdIds.Add((await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        }

        // Duplicate email -> 409 Conflict
        (await managerClient.PostAsJsonAsync("/api/customers", new
        {
            name = $"A04-{tag}-Dup",
            phone = $"+91 9{Random.Shared.Next(100000000, 999999999)}",
            email = $"a04-{tag}-alpha@gcms.test",
            isActive = true
        })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Multi-page server pagination + filtering + descending sort (STAFF can read)
        var page1Res = await staffClient.GetAsync($"/api/customers?search={Uri.EscapeDataString($"A04-{tag}")}&isActive=true&sortBy=name&sortDir=desc&offset=0&limit=1");
        page1Res.StatusCode.Should().Be(HttpStatusCode.OK);
        page1Res.Headers.GetValues("X-Total-Count").Single().Should().Be("2");
        var page1Rows = await page1Res.Content.ReadFromJsonAsync<List<JsonElement>>();
        page1Rows.Should().ContainSingle(c => c.GetProperty("name").GetString() == $"A04-{tag}-Zulu");

        var page2Res = await staffClient.GetAsync($"/api/customers?search={Uri.EscapeDataString($"A04-{tag}")}&isActive=true&sortBy=name&sortDir=desc&offset=1&limit=1");
        page2Res.StatusCode.Should().Be(HttpStatusCode.OK);
        page2Res.Headers.GetValues("X-Total-Count").Single().Should().Be("2");
        var page2Rows = await page2Res.Content.ReadFromJsonAsync<List<JsonElement>>();
        page2Rows.Should().ContainSingle(c => c.GetProperty("name").GetString() == $"A04-{tag}-Alpha");

        // Linked session, invoice, and payment history return persisted records & X-Total-Count
        var alphaId = createdIds[1];
        var sess = new GamingSession
        {
            Id = Guid.NewGuid(),
            DeviceId = device.Id,
            CustomerId = alphaId,
            CustomerName = $"A04-{tag}-Alpha",
            SessionStatus = "COMPLETED",
            PricingType = "HOURLY",
            AppliedRateName = "Standard",
            AppliedHourlyRate = 120m,
            AllocatedDurationMinutes = 60,
            StartTimeUtc = DateTime.UtcNow.AddHours(-1),
            EndTimeUtc = DateTime.UtcNow,
            TotalAmount = 120m,
            PaymentStatus = "PENDING"
        };
        var inv = new SessionInvoice
        {
            Id = Guid.NewGuid(),
            SessionId = sess.Id,
            InvoiceNumber = $"INV-A04-{tag}",
            Subtotal = 120m,
            TotalAmount = 120m,
            Currency = "INR",
            InvoiceStatus = "ISSUED"
        };
        db.GamingSessions.Add(sess);
        db.SessionInvoices.Add(inv);
        await db.SaveChangesAsync();

        var cashRes = await staffClient.PostAsJsonAsync($"/api/billing/invoices/{inv.Id}/cash-confirmations", new
        {
            amount = 120m,
            idempotencyKey = $"a04-pay-{tag}",
            allowPartial = false,
            reference = $"CASH-{tag}"
        });
        cashRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var custSessionsRes = await staffClient.GetAsync($"/api/customers/{alphaId}/sessions?offset=0&limit=10");
        custSessionsRes.StatusCode.Should().Be(HttpStatusCode.OK);
        custSessionsRes.Headers.GetValues("X-Total-Count").Single().Should().Be("1");
        (await custSessionsRes.Content.ReadFromJsonAsync<List<JsonElement>>()).Should().ContainSingle(s => s.GetProperty("id").GetGuid() == sess.Id);

        var custInvRes = await staffClient.GetAsync($"/api/billing/invoices?customerId={alphaId}&offset=0&limit=10");
        custInvRes.StatusCode.Should().Be(HttpStatusCode.OK);
        custInvRes.Headers.GetValues("X-Total-Count").Single().Should().Be("1");

        var custPayRes = await staffClient.GetAsync($"/api/billing/invoices/payments?customerId={alphaId}&offset=0&limit=10");
        custPayRes.StatusCode.Should().Be(HttpStatusCode.OK);
        custPayRes.Headers.GetValues("X-Total-Count").Single().Should().Be("1");
        (await custPayRes.Content.ReadFromJsonAsync<List<JsonElement>>()).Should().ContainSingle(p => p.GetProperty("paymentReference").GetString() == $"CASH-{tag}");

        // Users server-side pagination, filtering, and X-Total-Count
        var usersPageRes = await ownerClient.GetAsync("/api/users?role=STAFF&isActive=true&offset=0&limit=1&sortBy=username&sortDir=asc");
        usersPageRes.StatusCode.Should().Be(HttpStatusCode.OK);
        int.Parse(usersPageRes.Headers.GetValues("X-Total-Count").Single()).Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task Tasks21To25_DualSessionSync_RbacDeniedActions_Rates_And_PrivilegedRoleGuards()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();

        var superRole = await db.Roles.FirstAsync(r => r.Code == "SUPER_ADMIN");
        var adminRole = await db.Roles.FirstAsync(r => r.Code == "ADMIN");
        var staffRole = await db.Roles.FirstAsync(r => r.Code == "STAFF");

        var owner = await IntegrationTestUser.CreateAsync(db);
        var manager = await IntegrationTestUser.CreateAsync(db);
        var cashier = await IntegrationTestUser.CreateAsync(db);
        db.UserRoles.AddRange(
            new UserRole { UserId = owner.Id, RoleId = superRole.Id },
            new UserRole { UserId = manager.Id, RoleId = adminRole.Id },
            new UserRole { UserId = cashier.Id, RoleId = staffRole.Id });

        var pendingDevice = new Device
        {
            Id = Guid.NewGuid(),
            DeviceCode = $"P25-{Guid.NewGuid():N}"[..12],
            DisplayName = "Pending Test Rig",
            RegistrationStatus = "PENDING",
            EnrollmentRevision = 1
        };
        var protectedRate = new SessionRate
        {
            Id = Guid.NewGuid(),
            Name = $"ProtectedRate-{Guid.NewGuid():N}"[..20],
            HourlyRate = 180m,
            IsActive = true,
            IsDefault = false
        };
        db.Devices.Add(pendingDevice);
        db.SessionRates.Add(protectedRate);
        await db.SaveChangesAsync();

        var unauthClient = _factory.CreateClient();
        var ownerClient = ClientFor(_factory, jwt, owner, "SUPER_ADMIN");
        var managerClient = ClientFor(_factory, jwt, manager, "ADMIN");
        var staffClient = ClientFor(_factory, jwt, cashier, "STAFF");

        // Task 21 & 22: Independent sessions synchronize creates & updates with zero stale state
        var syncTag = Guid.NewGuid().ToString("N")[..8];
        var createCust = await managerClient.PostAsJsonAsync("/api/customers", new
        {
            name = $"SyncPlayer-{syncTag}",
            phone = $"+91 9{Random.Shared.Next(100000000, 999999999)}",
            email = $"sync-{syncTag}@gcms.test",
            isActive = true
        });
        createCust.StatusCode.Should().Be(HttpStatusCode.Created);
        var custId = (await createCust.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var seenByStaff = await staffClient.GetFromJsonAsync<List<JsonElement>>($"/api/customers?search={Uri.EscapeDataString($"SyncPlayer-{syncTag}")}");
        seenByStaff.Should().ContainSingle(c => c.GetProperty("id").GetGuid() == custId);

        (await ownerClient.PutAsJsonAsync($"/api/customers/{custId}", new
        {
            name = $"SyncPlayerEdited-{syncTag}",
            phone = $"+91 8{Random.Shared.Next(100000000, 999999999)}",
            email = $"sync-{syncTag}@gcms.test",
            isActive = true
        })).StatusCode.Should().Be(HttpStatusCode.OK);

        var refreshedByStaff = await staffClient.GetFromJsonAsync<List<JsonElement>>($"/api/customers?search={Uri.EscapeDataString($"SyncPlayerEdited-{syncTag}")}");
        refreshedByStaff.Should().ContainSingle(c => c.GetProperty("id").GetGuid() == custId);

        // Snapshot DB counts/values prior to denied calls
        db.ChangeTracker.Clear();
        var customerCountBefore = await db.Customers.CountAsync();
        var userCountBefore = await db.Users.CountAsync();
        var rateCountBefore = await db.SessionRates.CountAsync();
        var userRolesCountBefore = await db.UserRoles.CountAsync();

        // Task 23: Unauthenticated -> 401; STAFF -> 403 across privileged endpoints
        (await unauthClient.GetAsync("/api/customers")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await unauthClient.GetAsync("/api/users")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await unauthClient.GetAsync("/api/pricing/rates")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await unauthClient.GetAsync("/api/settings")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await unauthClient.GetAsync("/api/devices/approvals/pending")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        (await staffClient.PostAsJsonAsync("/api/customers", new { name = "Blocked", isActive = true })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.PutAsJsonAsync($"/api/customers/{custId}", new { name = "Blocked", isActive = true })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.PutAsJsonAsync("/api/settings/billing.tax_percent", "5")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.PutAsJsonAsync("/api/settings/heartbeat_timeout_seconds", "25")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.PostAsync($"/api/devices/approvals/{pendingDevice.Id}/approve", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.PostAsync($"/api/devices/approvals/{pendingDevice.Id}/reject", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.PostAsJsonAsync("/api/sessions/quotes", new { pricingType = "HOURLY", durationMinutes = 60 })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Task 24: Restricted users cannot create, update, or deactivate pricing rates/packages
        (await staffClient.PostAsJsonAsync("/api/pricing/rates", new { name = "RogueRate", hourlyRate = 1m, isActive = true, isDefault = false })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.PutAsJsonAsync($"/api/pricing/rates/{protectedRate.Id}", new { name = protectedRate.Name, hourlyRate = 1m, isActive = false, isDefault = false })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.PostAsJsonAsync("/api/pricing/packages", new { name = "RoguePkg", durationMinutes = 60, price = 1m, isActive = true })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Task 25: Restricted users cannot create privileged accounts, self-promote, or demote SUPER_ADMIN
        (await staffClient.PutAsJsonAsync($"/api/users/{cashier.Id}/roles", new { roles = new[] { "SUPER_ADMIN" } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staffClient.PutAsJsonAsync($"/api/users/{cashier.Id}/roles", new { roles = new[] { "ADMIN" } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await managerClient.PostAsJsonAsync("/api/users", new { username = $"rogueadm-{syncTag}", email = $"ra-{syncTag}@t.com", password = "Password123!", roles = new[] { "SUPER_ADMIN" } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await managerClient.PutAsJsonAsync($"/api/users/{manager.Id}/roles", new { roles = new[] { "SUPER_ADMIN" } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await managerClient.PutAsJsonAsync($"/api/users/{owner.Id}/roles", new { roles = new[] { "STAFF" } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await managerClient.PutAsJsonAsync($"/api/users/{cashier.Id}/roles", new { roles = new[] { "ADMIN" } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ownerClient.PutAsJsonAsync($"/api/users/{owner.Id}/roles", new { roles = new[] { "ADMIN" } })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ownerClient.PutAsJsonAsync($"/api/users/{owner.Id}/status", false)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Assert zero unauthorized database mutations occurred
        db.ChangeTracker.Clear();
        (await db.Customers.CountAsync()).Should().Be(customerCountBefore);
        (await db.Users.CountAsync()).Should().Be(userCountBefore);
        (await db.SessionRates.CountAsync()).Should().Be(rateCountBefore);
        (await db.UserRoles.CountAsync()).Should().Be(userRolesCountBefore);
        var rateAfter = await db.SessionRates.AsNoTracking().SingleAsync(r => r.Id == protectedRate.Id);
        rateAfter.HourlyRate.Should().Be(180m);
        rateAfter.IsActive.Should().BeTrue();
        var pendingAfter = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == pendingDevice.Id);
        pendingAfter.RegistrationStatus.Should().Be("PENDING");
        var cashierRolesAfter = await db.UserRoles.AsNoTracking().Where(ur => ur.UserId == cashier.Id).Select(ur => ur.RoleId).ToListAsync();
        cashierRolesAfter.Should().Equal(staffRole.Id);
    }

    [Fact]
    public async Task Tasks4And5_PostgreSql_BookingCrudAvailability_AndConcurrentConflictLock_EnforcedOverHttp()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();

        var staffRole = await db.Roles.FirstAsync(r => r.Code == "STAFF");
        var staffUser = await IntegrationTestUser.CreateAsync(db);
        db.UserRoles.Add(new UserRole { UserId = staffUser.Id, RoleId = staffRole.Id });

        var customer = new Customer
        {
            Id = Guid.NewGuid(),
            CustomerCode = $"BK-{Guid.NewGuid():N}"[..12],
            Name = "Booking Player",
            IsActive = true,
        };
        var devA = new Device { Id = Guid.NewGuid(), DeviceCode = $"BKA-{Guid.NewGuid():N}"[..10], DisplayName = "Booking Rig A", RegistrationStatus = "APPROVED" };
        var devB = new Device { Id = Guid.NewGuid(), DeviceCode = $"BKB-{Guid.NewGuid():N}"[..10], DisplayName = "Booking Rig B", RegistrationStatus = "APPROVED" };
        db.Customers.Add(customer);
        db.Devices.AddRange(devA, devB);
        await db.SaveChangesAsync();

        var client = ClientFor(_factory, jwt, staffUser, "STAFF");
        var startUtc = DateTime.UtcNow.AddHours(4);

        // Concurrent booking requests for the same station & overlapping slot -> 1 succeeds (200), 1 gets 409 Conflict with structured conflicts
        var req1 = client.PostAsJsonAsync("/api/bookings", new
        {
            customerId = customer.Id,
            deviceId = devA.Id,
            startTimeUtc = startUtc,
            durationMinutes = 60,
            notes = "Slot race 1"
        });
        var req2 = client.PostAsJsonAsync("/api/bookings", new
        {
            customerId = customer.Id,
            deviceId = devA.Id,
            startTimeUtc = startUtc.AddMinutes(30),
            durationMinutes = 60,
            notes = "Slot race 2"
        });
        var raceResults = await Task.WhenAll(req1, req2);
        raceResults.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        raceResults.Count(r => r.StatusCode == HttpStatusCode.Conflict).Should().Be(1);

        var okResponse = raceResults.Single(r => r.StatusCode == HttpStatusCode.OK);
        var conflictResponse = raceResults.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        var createdBooking = await okResponse.Content.ReadFromJsonAsync<JsonElement>();
        var bookingId = createdBooking.GetProperty("id").GetGuid();
        (await db.StationBookings.AsNoTracking().CountAsync(b => b.DeviceId == devA.Id)).Should().Be(1);
        var conflictBody = await conflictResponse.Content.ReadFromJsonAsync<JsonElement>();
        conflictBody.GetProperty("conflicts").GetArrayLength().Should().BeGreaterThanOrEqualTo(1);

        // Availability endpoint reflects busy devA and free devB
        var availUrl = $"/api/bookings/availability?startTimeUtc={Uri.EscapeDataString(startUtc.ToString("O"))}&durationMinutes=60";
        var availJson = await client.GetFromJsonAsync<JsonElement>(availUrl);
        var stations = availJson.GetProperty("stations").EnumerateArray().ToList();
        stations.Single(s => s.GetProperty("deviceId").GetGuid() == devA.Id).GetProperty("available").GetBoolean().Should().BeFalse();
        stations.Single(s => s.GetProperty("deviceId").GetGuid() == devB.Id).GetProperty("available").GetBoolean().Should().BeTrue();

        // Modify booking to devB & confirm persistence via fresh GET
        var updateRes = await client.PutAsJsonAsync($"/api/bookings/{bookingId}", new
        {
            customerId = customer.Id,
            deviceId = devB.Id,
            startTimeUtc = startUtc.AddHours(1),
            durationMinutes = 90,
            notes = "Moved to B"
        });
        updateRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var confirmRes = await client.PostAsync($"/api/bookings/{bookingId}/confirm", null);
        confirmRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var confirmed = await db.StationBookings.AsNoTracking().SingleAsync(b => b.Id == bookingId);
        confirmed.Status.Should().Be("CONFIRMED");
        confirmed.DeviceId.Should().Be(devB.Id);
        confirmed.DurationMinutes.Should().Be(90);

        var listRes = await client.GetFromJsonAsync<List<JsonElement>>($"/api/bookings?deviceId={devB.Id}&customerId={customer.Id}&status=CONFIRMED");
        listRes.Should().ContainSingle(b => b.GetProperty("id").GetGuid() == bookingId && b.GetProperty("durationMinutes").GetInt32() == 90);

        // Concurrent confirm / overlap check ensures conflicting second booking cannot be created or confirmed on same slot
        var duplicateOverlap = await client.PostAsJsonAsync("/api/bookings", new
        {
            customerId = customer.Id,
            deviceId = devB.Id,
            startTimeUtc = startUtc.AddHours(1).AddMinutes(15),
            durationMinutes = 30,
            notes = "Should conflict with confirmed booking"
        });
        duplicateOverlap.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Old slot on devA is now available again
        var availAfterMove = await client.GetFromJsonAsync<JsonElement>(availUrl);
        availAfterMove.GetProperty("stations").EnumerateArray()
            .Single(s => s.GetProperty("deviceId").GetGuid() == devA.Id)
            .GetProperty("available").GetBoolean().Should().BeTrue();

        // Cancel releases slot
        var cancelRes = await client.PostAsJsonAsync($"/api/bookings/{bookingId}/cancel", new { reason = "No show" });
        cancelRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await db.StationBookings.AsNoTracking().SingleAsync(b => b.Id == bookingId)).Status.Should().Be("CANCELLED");
        var availAfterCancel = await client.GetFromJsonAsync<JsonElement>(
            $"/api/bookings/availability?startTimeUtc={Uri.EscapeDataString(startUtc.AddHours(1).ToString("O"))}&durationMinutes=90&deviceId={devB.Id}");
        availAfterCancel.GetProperty("stations").EnumerateArray().Single().GetProperty("available").GetBoolean().Should().BeTrue();

        devB.IsMaintenance = true;
        await db.SaveChangesAsync();
        var maintenanceRequest = new { customerId = customer.Id, deviceId = devB.Id, startTimeUtc = startUtc, durationMinutes = 60 };
        var maintenanceConflict = await client.PostAsJsonAsync("/api/bookings", maintenanceRequest);
        maintenanceConflict.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await maintenanceConflict.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString()
            .Should().Contain("maintenance");
        (await db.StationBookings.AsNoTracking().CountAsync(b => b.DeviceId == devB.Id)).Should().Be(1);

        devB.IsMaintenance = false;
        var session = new GamingSession
        {
            DeviceId = devB.Id,
            CustomerId = customer.Id,
            CustomerName = customer.Name,
            PricingType = "HOURLY",
            SessionStatus = "ACTIVE",
            AllocatedDurationMinutes = 60,
            StartTimeUtc = startUtc,
            EndTimeUtc = startUtc.AddHours(1)
        };
        db.GamingSessions.Add(session);
        foreach (var status in new[] { "ACTIVE", "PAUSED" })
        {
            session.SessionStatus = status;
            await db.SaveChangesAsync();
            var conflict = await client.PostAsJsonAsync("/api/bookings", maintenanceRequest);
            conflict.StatusCode.Should().Be(HttpStatusCode.Conflict);
            var slot = (await conflict.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("conflicts")[0];
            slot.GetProperty("source").GetString().Should().Be("ACTIVE_SESSION");
            slot.GetProperty("status").GetString().Should().Be(status);
            slot.GetProperty("referenceId").GetGuid().Should().Be(session.Id);
        }
        (await db.StationBookings.AsNoTracking().CountAsync(b => b.DeviceId == devB.Id)).Should().Be(1);
    }
}

