using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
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

public sealed class M02PaymentDatabaseFixture : IAsyncLifetime
{
    public IsolatedPaymentDatabase Database { get; private set; } = null!;
    public async Task InitializeAsync() => Database = await IsolatedPaymentDatabase.CreateAsync();
    public async Task DisposeAsync() => await Database.DisposeAsync();
}

/// <summary>
/// M02 – payment recording, idempotency, partial payments, refunds / voids / corrections, receipts, rollback and
/// concurrency, exercised over HTTP against a freshly migrated database of this class's own on the isolated test
/// server (never the operational database), so its cash payments cannot reach another suite's open cash-drawer shift.
/// Amounts come from the invoices the session service issues; the GST rate is the shared test fixture.
/// </summary>
public sealed class M02PaymentRecordingTests(M02PaymentDatabaseFixture database) : IAsyncLifetime, IClassFixture<M02PaymentDatabaseFixture>
{
    private WebApplicationFactory<Program> _factory = null!;
    private User _admin = null!;

    public async Task InitializeAsync()
    {
        _factory = PaymentTestHost.Create(database.Database.ConnectionString);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var target = database.Database;
        await DatabaseTargetGuard.AssertConnectedDatabaseAsync(db, target.Name, target.Host, target.Port, target.Username);
        _admin = await IntegrationTestUser.CreateAsync(db);
        await PaymentTestHost.SetTaxFixtureAsync(scope.ServiceProvider);
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task CashUpiAndCard_AreRecordedAsSeparatePaymentRows_EachWithItsOwnReceipt()
    {
        var staff = await PaymentTestHost.ClientAsync(_factory, _admin, "STAFF");
        var results = new List<JsonElement>();
        foreach (var (method, reference) in new[] { ("CASH", (string?)null), ("UPI", "UPI-REF-8812"), ("CARD", "CARD-AUTH-4471") })
        {
            var invoice = await PaymentTestHost.NewInvoiceAsync(_factory, _admin);
            var response = await staff.PostAsJsonAsync($"/api/billing/invoices/{invoice.Id}/payments",
                new { amount = invoice.TotalAmount, paymentMethod = method, idempotencyKey = Key(), reference });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            results.Add(body);
            Assert.False(body.GetProperty("replayed").GetBoolean());
            Assert.Equal(method, body.GetProperty("payment").GetProperty("paymentMethod").GetString());
            Assert.Equal("PAID", body.GetProperty("invoice").GetProperty("invoiceStatus").GetString());
            Assert.Equal(0m, body.GetProperty("invoice").GetProperty("outstanding").GetDecimal());
            Assert.Equal(invoice.TotalAmount, body.GetProperty("receipt").GetProperty("amount").GetDecimal());
            Assert.Equal(0m, body.GetProperty("receipt").GetProperty("outstandingAfter").GetDecimal());
            Assert.Matches("^RCPT-[0-9]{8}-[0-9]{6,}$", body.GetProperty("receipt").GetProperty("receiptNumber").GetString());

            await using var scope = _factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var row = await db.SessionPayments.AsNoTracking().SingleAsync(p => p.InvoiceId == invoice.Id);
            Assert.Equal(PaymentLedgerTypes.InitialPayment, row.PaymentType);
            Assert.Equal(method, row.PaymentMethod);
            Assert.Equal(reference, row.PaymentReference);
            Assert.Equal("PAID", row.PaymentStatus);
            Assert.Equal(PaymentTestHost.UserIdOf(staff), row.RecordedByUserId);
            Assert.NotNull(row.RequestFingerprint);
            var receipt = await db.PaymentReceipts.AsNoTracking().SingleAsync(r => r.PaymentId == row.Id);
            Assert.Equal((invoice.Id, row.Amount, method, reference, row.PaidAt), (receipt.InvoiceId, receipt.Amount, receipt.PaymentMethod, receipt.PaymentReference, receipt.PaidAtUtc));
            Assert.Equal("PAID", (await db.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == invoice.SessionId)).PaymentStatus);
            Assert.Contains(await AuditDetailsAsync(db, invoice.Id), a => a.UserId == PaymentTestHost.UserIdOf(staff) && a.Details!.Contains(row.Id.ToString()));
        }
        Assert.Equal(3, results.Select(r => r.GetProperty("receipt").GetProperty("receiptNumber").GetString()).Distinct().Count());

        // UPI / card without the transaction reference, and the WALLET method (needs the M01 wallet), are refused.
        var other = await PaymentTestHost.NewInvoiceAsync(_factory, _admin);
        foreach (var method in new[] { "UPI", "CARD", "WALLET", "CHEQUE" })
            Assert.Equal(HttpStatusCode.BadRequest, (await staff.PostAsJsonAsync($"/api/billing/invoices/{other.Id}/payments",
                new { amount = other.TotalAmount, paymentMethod = method, idempotencyKey = Key() })).StatusCode);
    }

    [Fact]
    public async Task RetryWithSameKeyAndPayload_ReturnsTheOriginalPayment_AndWritesNothingNew()
    {
        var staff = await PaymentTestHost.ClientAsync(_factory, _admin, "STAFF");
        var invoice = await PaymentTestHost.NewInvoiceAsync(_factory, _admin);
        var key = Key();
        var request = new { amount = invoice.TotalAmount, paymentMethod = "UPI", idempotencyKey = key, reference = "UPI-RETRY-1" };

        var first = await staff.PostAsJsonAsync($"/api/billing/invoices/{invoice.Id}/payments", request);
        var firstBody = await first.Content.ReadFromJsonAsync<JsonElement>();
        var retries = new List<JsonElement>();
        for (var i = 0; i < 3; i++)
        {
            var retry = await staff.PostAsJsonAsync($"/api/billing/invoices/{invoice.Id}/payments", request);
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
            Assert.Equal("true", retry.Headers.GetValues("Idempotent-Replayed").Single());
            retries.Add(await retry.Content.ReadFromJsonAsync<JsonElement>());
        }

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.False(firstBody.GetProperty("replayed").GetBoolean());
        foreach (var retry in retries)
        {
            Assert.True(retry.GetProperty("replayed").GetBoolean());
            Assert.Equal(Id(firstBody, "payment"), Id(retry, "payment"));
            Assert.Equal(Text(firstBody, "receipt", "receiptNumber"), Text(retry, "receipt", "receiptNumber"));
            Assert.Equal(firstBody.GetProperty("payment").GetProperty("paidAt").GetDateTime(), retry.GetProperty("payment").GetProperty("paidAt").GetDateTime());
        }

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        Assert.Equal(1, await db.SessionPayments.CountAsync(p => p.IdempotencyKey == key));
        Assert.Equal(1, await db.SessionPayments.CountAsync(p => p.InvoiceId == invoice.Id));
        Assert.Equal(1, await db.PaymentReceipts.CountAsync(r => r.InvoiceId == invoice.Id));
        Assert.Single(await AuditDetailsAsync(db, invoice.Id), a => a.Details!.Contains(key));
        Assert.Equal(invoice.TotalAmount, await db.SessionPayments.Where(p => p.InvoiceId == invoice.Id).SumAsync(p => p.Amount));
    }

    [Fact]
    public async Task SameKeyWithADifferentPayload_IsRejected_AndTheOriginalPaymentStands()
    {
        var staff = await PaymentTestHost.ClientAsync(_factory, _admin, "STAFF");
        var invoice = await PaymentTestHost.NewInvoiceAsync(_factory, _admin);
        var other = await PaymentTestHost.NewInvoiceAsync(_factory, _admin);
        var key = Key();
        var part = decimal.Round(invoice.TotalAmount / 2, 2);
        var original = new { amount = part, paymentMethod = "CARD", idempotencyKey = key, reference = "CARD-1", allowPartial = true };
        Assert.Equal(HttpStatusCode.OK, (await staff.PostAsJsonAsync($"/api/billing/invoices/{invoice.Id}/payments", original)).StatusCode);

        object[] changed =
        [
            original with { amount = part - 1 },
            original with { paymentMethod = "UPI" },
            original with { reference = "CARD-2" },
            original with { allowPartial = false }
        ];
        foreach (var body in changed)
        {
            var response = await staff.PostAsJsonAsync($"/api/billing/invoices/{invoice.Id}/payments", body);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("IDEMPOTENCY_KEY_REUSED", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        var otherInvoice = await staff.PostAsJsonAsync($"/api/billing/invoices/{other.Id}/payments", original);
        Assert.Equal(HttpStatusCode.Conflict, otherInvoice.StatusCode);

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var row = await db.SessionPayments.AsNoTracking().SingleAsync(p => p.IdempotencyKey == key);
        Assert.Equal((invoice.Id, part, "CARD", "CARD-1"), (row.InvoiceId, row.Amount, row.PaymentMethod, row.PaymentReference));
        Assert.False(await db.SessionPayments.AnyAsync(p => p.InvoiceId == other.Id));
    }

    [Fact]
    public async Task PartialPayments_TrackTheOutstandingBalance_AndOverpaymentIsRejected()
    {
        var staff = await PaymentTestHost.ClientAsync(_factory, _admin, "STAFF");
        var invoice = await PaymentTestHost.NewInvoiceAsync(_factory, _admin);
        var total = invoice.TotalAmount;
        var first = decimal.Round(total / 3, 2);
        var second = decimal.Round(total / 4, 2);
        var rest = total - first - second;
        string Url() => $"/api/billing/invoices/{invoice.Id}/payments";

        // A partial amount must be flagged as an approved partial payment.
        Assert.Equal(HttpStatusCode.Conflict, (await staff.PostAsJsonAsync(Url(), new { amount = first, paymentMethod = "CASH", idempotencyKey = Key() })).StatusCode);

        var p1 = await (await staff.PostAsJsonAsync(Url(), new { amount = first, paymentMethod = "CASH", idempotencyKey = Key(), allowPartial = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("PARTIALLY_PAID", Text(p1, "invoice", "invoiceStatus"));
        Assert.Equal(total - first, p1.GetProperty("invoice").GetProperty("outstanding").GetDecimal());
        Assert.Equal(total - first, p1.GetProperty("receipt").GetProperty("outstandingAfter").GetDecimal());

        var p2 = await (await staff.PostAsJsonAsync(Url(), new { amount = second, paymentMethod = "UPI", reference = "UPI-PART-2", idempotencyKey = Key(), allowPartial = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(rest, p2.GetProperty("invoice").GetProperty("outstanding").GetDecimal());

        // More than is owed is refused, with or without allowPartial.
        foreach (var allowPartial in new[] { false, true })
            Assert.Equal(HttpStatusCode.Conflict, (await staff.PostAsJsonAsync(Url(), new { amount = rest + 0.01m, paymentMethod = "CASH", idempotencyKey = Key(), allowPartial })).StatusCode);

        var balance = await (await staff.GetAsync($"/api/billing/invoices/{invoice.Id}/balance")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(first + second, balance.GetProperty("settled").GetDecimal());
        Assert.Equal(rest, balance.GetProperty("outstanding").GetDecimal());

        var p3 = await (await staff.PostAsJsonAsync(Url(), new { amount = rest, paymentMethod = "CARD", reference = "CARD-PART-3", idempotencyKey = Key() })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("PAID", Text(p3, "invoice", "invoiceStatus"));
        Assert.Equal(0m, p3.GetProperty("invoice").GetProperty("outstanding").GetDecimal());
        Assert.Equal(HttpStatusCode.Conflict, (await staff.PostAsJsonAsync(Url(), new { amount = 0.01m, paymentMethod = "CASH", idempotencyKey = Key(), allowPartial = true })).StatusCode);

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var rows = await db.SessionPayments.AsNoTracking().Where(p => p.InvoiceId == invoice.Id).OrderBy(p => p.PaidAt).ToListAsync();
        Assert.Equal(new[] { first, second, rest }, rows.Select(r => r.Amount));
        Assert.Equal(total, rows.Sum(r => r.Amount));
        var receipts = await db.PaymentReceipts.AsNoTracking().Where(r => r.InvoiceId == invoice.Id).OrderBy(r => r.PaidAtUtc).ToListAsync();
        Assert.Equal(new[] { total - first, rest, 0m }, receipts.Select(r => r.OutstandingAfter));
        Assert.Equal("PAID", (await db.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == invoice.SessionId)).PaymentStatus);

        // The database refuses an M02 (fingerprinted) payment that would overpay, even if the service were bypassed.
        var overpay = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO session_payments (id, invoice_id, session_id, payment_type, amount, payment_method, payment_status, idempotency_key, request_fingerprint)
            VALUES ({Guid.NewGuid()}, {invoice.Id}, {invoice.SessionId}, 'INITIAL_PAYMENT', 1.00, 'CASH', 'PAID', {Key()}, {new string('a', 64)})
            """));
        Assert.Contains("GCM02P", overpay.MessageText);
    }

    [Fact]
    public async Task RefundsVoidsAndCorrections_AppendLinkedRows_KeepHistory_AndNeedAnAdministrator()
    {
        var staff = await PaymentTestHost.ClientAsync(_factory, _admin, "STAFF");
        var admin = await PaymentTestHost.ClientAsync(_factory, _admin, "ADMIN");

        // Refund part of a card payment: money goes back on the card, the invoice stays settled.
        var cardInvoice = await PaymentTestHost.NewInvoiceAsync(_factory, _admin);
        var card = await Pay(staff, cardInvoice.Id, cardInvoice.TotalAmount, "CARD", "CARD-RF-1");
        var cardPaymentId = Id(card, "payment");
        var refundAmount = decimal.Round(cardInvoice.TotalAmount / 4, 2);
        var refundBody = new { amount = refundAmount, idempotencyKey = Key(), reason = "Station fault after 45 minutes" };
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync($"/api/billing/payments/{cardPaymentId}/refunds", refundBody)).StatusCode);
        var refundResponse = await admin.PostAsJsonAsync($"/api/billing/payments/{cardPaymentId}/refunds", refundBody);
        Assert.Equal(HttpStatusCode.OK, refundResponse.StatusCode);
        var refund = await refundResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(-refundAmount, refund.GetProperty("payment").GetProperty("amount").GetDecimal());
        Assert.Equal("CARD", Text(refund, "payment", "paymentMethod"));
        Assert.Equal(cardPaymentId, refund.GetProperty("payment").GetProperty("relatedPaymentId").GetGuid());
        Assert.Equal("REFUND", Text(refund, "receipt", "receiptType"));
        Assert.Equal("PAID", Text(refund, "invoice", "invoiceStatus"));
        Assert.Equal(0m, refund.GetProperty("invoice").GetProperty("outstanding").GetDecimal());
        Assert.Equal(cardInvoice.TotalAmount - refundAmount, refund.GetProperty("invoice").GetProperty("netReceived").GetDecimal());
        // Retrying the refund replays it; refunding more than is left is refused; a refunded payment cannot be voided.
        Assert.Equal(Id(refund, "payment"), Id(await (await admin.PostAsJsonAsync($"/api/billing/payments/{cardPaymentId}/refunds", refundBody)).Content.ReadFromJsonAsync<JsonElement>(), "payment"));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/billing/payments/{cardPaymentId}/refunds",
            new { amount = cardInvoice.TotalAmount - refundAmount + 0.01m, idempotencyKey = Key(), reason = "too much" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/billing/payments/{cardPaymentId}/void", new { idempotencyKey = Key(), reason = "wrong" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/billing/payments/{cardPaymentId}/refunds", new { amount = 1m, idempotencyKey = Key(), reason = " " })).StatusCode);

        // Void a cash payment recorded in error: the invoice is owed again in full.
        var voidInvoice = await PaymentTestHost.NewInvoiceAsync(_factory, _admin);
        var cash = await Pay(staff, voidInvoice.Id, voidInvoice.TotalAmount, "CASH", null);
        var voidBody = new { idempotencyKey = Key(), reason = "Recorded against the wrong station" };
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync($"/api/billing/payments/{Id(cash, "payment")}/void", voidBody)).StatusCode);
        var voided = await (await admin.PostAsJsonAsync($"/api/billing/payments/{Id(cash, "payment")}/void", voidBody)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("VOID", Text(voided, "payment", "paymentType"));
        Assert.Equal(-voidInvoice.TotalAmount, voided.GetProperty("payment").GetProperty("amount").GetDecimal());
        Assert.Equal("ISSUED", Text(voided, "invoice", "invoiceStatus"));
        Assert.Equal(voidInvoice.TotalAmount, voided.GetProperty("invoice").GetProperty("outstanding").GetDecimal());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/billing/payments/{Id(cash, "payment")}/void", new { idempotencyKey = Key(), reason = "again" })).StatusCode);
        // The invoice can then be paid correctly.
        Assert.Equal("PAID", Text(await Pay(staff, voidInvoice.Id, voidInvoice.TotalAmount, "UPI", "UPI-AFTER-VOID"), "invoice", "invoiceStatus"));

        // Correct an amount that was keyed in wrongly: up to what is owed, never below zero.
        var adjInvoice = await PaymentTestHost.NewInvoiceAsync(_factory, _admin);
        var half = decimal.Round(adjInvoice.TotalAmount / 2, 2);
        var partial = await Pay(staff, adjInvoice.Id, half, "CASH", null, allowPartial: true);
        var up = await (await admin.PostAsJsonAsync($"/api/billing/payments/{Id(partial, "payment")}/adjustments",
            new { amount = 1.50m, idempotencyKey = Key(), reason = "Customer handed over 1.50 more" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ADJUSTMENT", Text(up, "receipt", "receiptType"));
        Assert.Equal(adjInvoice.TotalAmount - half - 1.50m, up.GetProperty("invoice").GetProperty("outstanding").GetDecimal());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/billing/payments/{Id(partial, "payment")}/adjustments",
            new { amount = -(half + 1.51m), idempotencyKey = Key(), reason = "below zero" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/billing/payments/{Id(partial, "payment")}/adjustments",
            new { amount = adjInvoice.TotalAmount, idempotencyKey = Key(), reason = "overpay" })).StatusCode);

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        // Originals are untouched; every operation is its own row with actor, reason and time; audit entries exist.
        var original = await db.SessionPayments.AsNoTracking().SingleAsync(p => p.Id == cardPaymentId);
        Assert.Equal((cardInvoice.TotalAmount, "PAID", (Guid?)null), (original.Amount, original.PaymentStatus, original.RelatedPaymentId));
        var linked = await db.SessionPayments.AsNoTracking().Where(p => p.RelatedPaymentId != null &&
            (p.InvoiceId == cardInvoice.Id || p.InvoiceId == voidInvoice.Id || p.InvoiceId == adjInvoice.Id)).ToListAsync();
        Assert.Equal(new[] { "ADJUSTMENT", "REFUND", "VOID" }, linked.Select(p => p.PaymentType).Order());
        Assert.All(linked, p => Assert.True(p.RecordedByUserId == _admin.Id && !string.IsNullOrWhiteSpace(p.Reason) && p.PaidAt > DateTime.UtcNow.AddMinutes(-10)));
        foreach (var action in new[] { "PAYMENT_REFUNDED", "PAYMENT_VOIDED", "PAYMENT_ADJUSTED" })
            Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == action && a.UserId == _admin.Id), action);
        Assert.Equal(linked.Count, await db.PaymentReceipts.CountAsync(r => linked.Select(p => p.Id).Contains(r.PaymentId)));

        // The ledger and receipts cannot be edited or deleted.
        await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE session_payments SET amount = 1 WHERE id = {cardPaymentId}"));
        await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM session_payments WHERE id = {cardPaymentId}"));
        await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE payment_receipts SET amount = 1 WHERE payment_id = {cardPaymentId}"));
        await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM payment_receipts WHERE payment_id = {cardPaymentId}"));
    }

    [Fact]
    public async Task ReceiptsAreUniquePerPayment_AndCanBeLookedUpByNumber()
    {
        var staff = await PaymentTestHost.ClientAsync(_factory, _admin, "STAFF");
        var invoice = await PaymentTestHost.NewInvoiceAsync(_factory, _admin);
        var half = decimal.Round(invoice.TotalAmount / 2, 2);
        var a = await Pay(staff, invoice.Id, half, "CASH", null, allowPartial: true);
        var b = await Pay(staff, invoice.Id, invoice.TotalAmount - half, "UPI", "UPI-RC-2");
        var numbers = new[] { Text(a, "receipt", "receiptNumber"), Text(b, "receipt", "receiptNumber") };
        Assert.Equal(2, numbers.Distinct().Count());

        var byNumber = await (await staff.GetAsync($"/api/billing/receipts/{numbers[1]}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(Id(b, "payment"), byNumber.GetProperty("paymentId").GetGuid());
        Assert.Equal("UPI-RC-2", byNumber.GetProperty("paymentReference").GetString());
        Assert.Equal(PaymentTestHost.UserIdOf(staff), byNumber.GetProperty("issuedByUserId").GetGuid());
        var listed = await (await staff.GetAsync($"/api/billing/invoices/{invoice.Id}/receipts")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(numbers, listed.EnumerateArray().Select(r => r.GetProperty("receiptNumber").GetString()));

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        // One receipt per payment and a matching receipt only: the database enforces both.
        var paymentId = Id(a, "payment");
        var duplicate = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payment_receipts (id, receipt_number, payment_id, invoice_id, receipt_type, amount, currency, payment_method, paid_at_utc,
                invoice_total, amount_settled_after, amount_refunded_after, outstanding_after, issued_at_utc)
            SELECT {Guid.NewGuid()}, 'RCPT-20260101-999999', id, invoice_id, 'PAYMENT', amount, currency, payment_method, paid_at, 0, 0, 0, 0, now()
            FROM session_payments WHERE id = {paymentId}
            """));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicate.SqlState);
        var mismatch = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payment_receipts (id, receipt_number, payment_id, invoice_id, receipt_type, amount, currency, payment_method, paid_at_utc,
                invoice_total, amount_settled_after, amount_refunded_after, outstanding_after, issued_at_utc)
            SELECT {Guid.NewGuid()}, 'RCPT-20260101-999998', id, invoice_id, 'PAYMENT', amount + 1, currency, payment_method, paid_at, 0, 0, 0, 0, now()
            FROM session_payments WHERE id = {paymentId}
            """));
        Assert.Contains("GCM02R", mismatch.MessageText);
    }

    [Fact]
    public async Task AFailureInsideTheTransaction_RollsBackThePaymentReceiptAuditAndStatus()
    {
        var staff = await PaymentTestHost.ClientAsync(_factory, _admin, "STAFF");
        var invoice = await PaymentTestHost.NewInvoiceAsync(_factory, _admin);
        var probe = $"ROLLBACK-PROBE-{Guid.NewGuid():N}"[..40];
        var key = Key();
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        // A test-only trigger fails the receipt insert, after the payment row was written in the same transaction.
        var function = $"m02_test_fail_receipt_{Guid.NewGuid():N}";
        await db.Database.ExecuteSqlRawAsync($"""
            CREATE FUNCTION {function}() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.payment_reference = '{probe}' THEN RAISE EXCEPTION 'injected receipt failure'; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER {function} BEFORE INSERT ON payment_receipts FOR EACH ROW EXECUTE FUNCTION {function}();
            """);
        HttpResponseMessage failed;
        try
        {
            failed = await staff.PostAsJsonAsync($"/api/billing/invoices/{invoice.Id}/payments",
                new { amount = invoice.TotalAmount, paymentMethod = "UPI", idempotencyKey = key, reference = probe });
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync($"DROP TRIGGER {function} ON payment_receipts; DROP FUNCTION {function}();");
        }
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);

        Assert.False(await db.SessionPayments.AnyAsync(p => p.IdempotencyKey == key || p.InvoiceId == invoice.Id));
        Assert.False(await db.PaymentReceipts.AnyAsync(r => r.InvoiceId == invoice.Id));
        Assert.DoesNotContain(await AuditDetailsAsync(db, invoice.Id), a => a.Details!.Contains(key));
        Assert.Equal("ISSUED", (await db.SessionInvoices.AsNoTracking().SingleAsync(i => i.Id == invoice.Id)).InvoiceStatus);
        Assert.Equal("PENDING", (await db.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == invoice.SessionId)).PaymentStatus);

        // Nothing was burned: the same key now records the payment once.
        var retry = await staff.PostAsJsonAsync($"/api/billing/invoices/{invoice.Id}/payments",
            new { amount = invoice.TotalAmount, paymentMethod = "UPI", idempotencyKey = key, reference = probe });
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.False((await retry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("replayed").GetBoolean());
        Assert.Equal(1, await db.SessionPayments.CountAsync(p => p.InvoiceId == invoice.Id));
    }

    [Fact]
    public async Task ConcurrentRequests_NeverDuplicateOrOverpay()
    {
        var staff = await PaymentTestHost.ClientAsync(_factory, _admin, "STAFF");

        // The same request sent eight times at once: one payment, every caller gets it.
        var invoice = await PaymentTestHost.NewInvoiceAsync(_factory, _admin);
        var key = Key();
        var sameKey = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => staff.PostAsJsonAsync($"/api/billing/invoices/{invoice.Id}/payments",
            new { amount = invoice.TotalAmount, paymentMethod = "CASH", idempotencyKey = key })));
        Assert.All(sameKey, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var bodies = await Task.WhenAll(sameKey.Select(r => r.Content.ReadFromJsonAsync<JsonElement>()));
        Assert.Single(bodies.Select(b => Id(b, "payment")).Distinct());
        Assert.Single(bodies.Select(b => Text(b, "receipt", "receiptNumber")).Distinct());
        Assert.Equal(1, bodies.Count(b => !b.GetProperty("replayed").GetBoolean()));

        // Six different requests each trying to settle the same invoice: exactly one wins.
        var contested = await PaymentTestHost.NewInvoiceAsync(_factory, _admin);
        var racing = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => staff.PostAsJsonAsync($"/api/billing/invoices/{contested.Id}/payments",
            new { amount = contested.TotalAmount, paymentMethod = "CARD", reference = $"CARD-RACE-{i}", idempotencyKey = Key() })));
        Assert.Equal(1, racing.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(5, racing.Count(r => r.StatusCode == HttpStatusCode.Conflict));

        // Partial payments racing on one invoice never take it past its total.
        var shared = await PaymentTestHost.NewInvoiceAsync(_factory, _admin);
        var slice = Math.Floor(shared.TotalAmount * 100 / 3) / 100;
        var slices = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => staff.PostAsJsonAsync($"/api/billing/invoices/{shared.Id}/payments",
            new { amount = slice, paymentMethod = "CASH", idempotencyKey = Key(), allowPartial = true })));
        Assert.Equal(3, slices.Count(r => r.StatusCode == HttpStatusCode.OK));

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        Assert.Equal(1, await db.SessionPayments.CountAsync(p => p.InvoiceId == invoice.Id));
        Assert.Equal(1, await db.PaymentReceipts.CountAsync(r => r.InvoiceId == invoice.Id));
        Assert.Equal(contested.TotalAmount, await db.SessionPayments.Where(p => p.InvoiceId == contested.Id).SumAsync(p => p.Amount));
        Assert.Equal(1, await db.SessionPayments.CountAsync(p => p.InvoiceId == contested.Id));
        Assert.True(await db.SessionPayments.Where(p => p.InvoiceId == shared.Id).SumAsync(p => p.Amount) <= shared.TotalAmount);
        Assert.Equal(3, await db.SessionPayments.CountAsync(p => p.InvoiceId == shared.Id));
    }

    private static string Key() => $"m02-pay-{Guid.NewGuid():N}";
    private static Task<List<AuditLog>> AuditDetailsAsync(GamingCafeDbContext db, Guid invoiceId) =>
        db.AuditLogs.AsNoTracking().Where(a => a.TargetId == invoiceId).ToListAsync();
    private static Guid Id(JsonElement body, string section) => body.GetProperty(section).GetProperty("id").GetGuid();
    private static string? Text(JsonElement body, string section, string field) => body.GetProperty(section).GetProperty(field).GetString();

    private static async Task<JsonElement> Pay(HttpClient client, Guid invoiceId, decimal amount, string method, string? reference, bool allowPartial = false)
    {
        var response = await client.PostAsJsonAsync($"/api/billing/invoices/{invoiceId}/payments",
            new { amount, paymentMethod = method, idempotencyKey = Key(), reference, allowPartial });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}

/// <summary>
/// M02 day-end reconciliation, on a freshly migrated database of its own so the day's totals contain only this
/// test's payments. Created from template0 on the isolated test server and dropped afterwards.
/// </summary>
public sealed class M02PaymentReconciliationTests
{
    [Fact]
    public async Task DayEnd_ReconcilesInvoicesPaymentsReceiptsAndCash_AndIsRecordedOnce()
    {
        await using var database = await IsolatedPaymentDatabase.CreateAsync();
        await using var factory = PaymentTestHost.Create(database.ConnectionString);
        User admin;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            await DatabaseTargetGuard.AssertConnectedDatabaseAsync(db, database.Name, database.Host, database.Port, database.Username);
            admin = await IntegrationTestUser.CreateAsync(db);
            await PaymentTestHost.SetTaxFixtureAsync(scope.ServiceProvider);
        }
        var staff = await PaymentTestHost.ClientAsync(factory, admin, "STAFF");
        var manager = await PaymentTestHost.ClientAsync(factory, admin, "ADMIN");
        var today = CafeClock.Today(DateTime.UtcNow).ToString("yyyy-MM-dd");

        // Opening cash and a drawer shift (A03 cash drawer).
        var shift = await (await manager.PostAsJsonAsync("/api/cash-drawer/shifts/open", new { openingBalance = 500m, notes = "M02 day-end" })).Content.ReadFromJsonAsync<JsonElement>();
        var shiftId = shift.GetProperty("id").GetGuid();

        var a = await PaymentTestHost.NewInvoiceAsync(factory, admin);   // cash, then part refunded
        var b = await PaymentTestHost.NewInvoiceAsync(factory, admin);   // UPI
        var c = await PaymentTestHost.NewInvoiceAsync(factory, admin);   // card, partial: leaves an outstanding balance
        var d = await PaymentTestHost.NewInvoiceAsync(factory, admin);   // cash recorded in error, voided
        var aPay = await PayAsync(staff, a.Id, a.TotalAmount, "CASH", null);
        await PayAsync(staff, b.Id, b.TotalAmount, "UPI", "UPI-DAY-1");
        var cPart = decimal.Round(c.TotalAmount / 2, 2);
        await PayAsync(staff, c.Id, cPart, "CARD", "CARD-DAY-1", allowPartial: true);
        var dPay = await PayAsync(staff, d.Id, d.TotalAmount, "CASH", null);
        var refund = decimal.Round(a.TotalAmount / 5, 2);
        Assert.Equal(HttpStatusCode.OK, (await manager.PostAsJsonAsync($"/api/billing/payments/{aPay}/refunds", new { amount = refund, idempotencyKey = Guid.NewGuid().ToString(), reason = "Left early" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.PostAsJsonAsync($"/api/billing/payments/{dPay}/void", new { idempotencyKey = Guid.NewGuid().ToString(), reason = "Duplicate entry" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.PostAsJsonAsync($"/api/cash-drawer/shifts/{shiftId}/movements", new { movementType = "WITHDRAWAL", amount = 50m, reason = "Bank drop" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.PostAsJsonAsync($"/api/cash-drawer/shifts/{shiftId}/movements", new { movementType = "ADDITION", amount = 20m, reason = "Change float" })).StatusCode);

        var cashNet = a.TotalAmount - refund + d.TotalAmount - d.TotalAmount;
        var net = cashNet + b.TotalAmount + cPart;
        var expectedCash = 500m + cashNet + 20m - 50m;

        // While the shift is open the day cannot be recorded; staff cannot see or record reconciliation.
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync($"/api/billing/reconciliation/daily?date={today}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await manager.PostAsJsonAsync("/api/billing/reconciliation/daily", new { businessDate = today })).StatusCode);

        // Count the drawer and close the shift (A03), then reconcile.
        var closed = await (await manager.PostAsJsonAsync($"/api/cash-drawer/shifts/{shiftId}/close", new { actualClosingCash = expectedCash, notes = "Counted" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(expectedCash, closed.GetProperty("expectedClosingCash").GetDecimal());
        Assert.Equal(0m, closed.GetProperty("discrepancy").GetDecimal());

        var preview = (await (await manager.GetAsync($"/api/billing/reconciliation/daily?date={today}")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reconciliation");
        var recordResponse = await manager.PostAsJsonAsync("/api/billing/reconciliation/daily", new { businessDate = today, notes = "M02 acceptance day" });
        Assert.Equal(HttpStatusCode.OK, recordResponse.StatusCode);
        var recorded = await recordResponse.Content.ReadFromJsonAsync<JsonElement>();
        foreach (var r in new[] { preview, recorded })
        {
            Assert.Equal("BALANCED", r.GetProperty("status").GetString());
            Assert.Equal(4, r.GetProperty("invoiceCount").GetInt32());
            Assert.Equal(a.TotalAmount + b.TotalAmount + c.TotalAmount + d.TotalAmount, r.GetProperty("invoiceTotal").GetDecimal());
            Assert.Equal(c.TotalAmount - cPart + d.TotalAmount, r.GetProperty("invoiceOutstandingTotal").GetDecimal());
            Assert.Equal(r.GetProperty("invoiceTotal").GetDecimal(),
                r.GetProperty("invoiceSettledTotal").GetDecimal() + r.GetProperty("invoiceOutstandingTotal").GetDecimal());
            Assert.Equal(a.TotalAmount + b.TotalAmount + cPart + d.TotalAmount, r.GetProperty("paymentsTotal").GetDecimal());
            Assert.Equal(refund, r.GetProperty("refundsTotal").GetDecimal());
            Assert.Equal(d.TotalAmount, r.GetProperty("voidsTotal").GetDecimal());
            Assert.Equal(net, r.GetProperty("netCollected").GetDecimal());
            Assert.Equal(net, r.GetProperty("receiptsTotal").GetDecimal());
            Assert.Equal(6, r.GetProperty("receiptCount").GetInt32());
            Assert.Equal(0, r.GetProperty("paymentsWithoutReceipt").GetInt32());
            Assert.Equal(cashNet, r.GetProperty("cashNet").GetDecimal());
            Assert.Equal(b.TotalAmount, r.GetProperty("upiNet").GetDecimal());
            Assert.Equal(cPart, r.GetProperty("cardNet").GetDecimal());
            Assert.Equal(500m, r.GetProperty("openingCash").GetDecimal());
            Assert.Equal(expectedCash, r.GetProperty("expectedClosingCash").GetDecimal());
            Assert.Equal(expectedCash, r.GetProperty("countedCash").GetDecimal());
            Assert.Equal(0m, r.GetProperty("cashDifference").GetDecimal());
        }
        Assert.Equal(admin.Id, recorded.GetProperty("reconciledByUserId").GetGuid());

        // Recorded once; immutable.
        Assert.Equal(HttpStatusCode.Conflict, (await manager.PostAsJsonAsync("/api/billing/reconciliation/daily", new { businessDate = today })).StatusCode);
        Assert.True((await (await manager.GetAsync($"/api/billing/reconciliation/daily?date={today}")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("recorded").GetBoolean());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            Assert.Equal(1, await db.PaymentReconciliations.CountAsync());
            await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("UPDATE payment_reconciliations SET counted_cash = 0"));
            Assert.True(await db.AuditLogs.AnyAsync(l => l.Action == "DAY_END_RECONCILED" && l.UserId == admin.Id));
            // Cross-check with the A03 drawer summary for the same shift.
            var drawer = await scope.ServiceProvider.GetRequiredService<CashDrawerService>().GetReconciliationSummaryAsync(shiftId);
            Assert.Equal(expectedCash, drawer.ActiveShift!.ExpectedClosingCash);
        }
    }

    [Fact]
    public async Task DayEnd_ReportsADiscrepancy_WhenCountedCashDiffers()
    {
        await using var database = await IsolatedPaymentDatabase.CreateAsync();
        await using var factory = PaymentTestHost.Create(database.ConnectionString);
        User admin;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            await DatabaseTargetGuard.AssertConnectedDatabaseAsync(db, database.Name, database.Host, database.Port, database.Username);
            admin = await IntegrationTestUser.CreateAsync(db);
            await PaymentTestHost.SetTaxFixtureAsync(scope.ServiceProvider);
        }
        var staff = await PaymentTestHost.ClientAsync(factory, admin, "STAFF");
        var manager = await PaymentTestHost.ClientAsync(factory, admin, "ADMIN");
        var today = CafeClock.Today(DateTime.UtcNow).ToString("yyyy-MM-dd");
        var shiftId = (await (await manager.PostAsJsonAsync("/api/cash-drawer/shifts/open", new { openingBalance = 100m })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var invoice = await PaymentTestHost.NewInvoiceAsync(factory, admin);
        await PayAsync(staff, invoice.Id, invoice.TotalAmount, "CASH", null);
        var counted = 100m + invoice.TotalAmount - 10m; // ten short
        Assert.Equal(HttpStatusCode.OK, (await manager.PostAsJsonAsync($"/api/cash-drawer/shifts/{shiftId}/close", new { actualClosingCash = counted })).StatusCode);

        var recorded = await (await manager.PostAsJsonAsync("/api/billing/reconciliation/daily", new { businessDate = today, notes = "Short by ten" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("DISCREPANCY", recorded.GetProperty("status").GetString());
        Assert.Equal(-10m, recorded.GetProperty("cashDifference").GetDecimal());
        Assert.Equal(invoice.TotalAmount, recorded.GetProperty("receiptsTotal").GetDecimal());
        Assert.Equal(recorded.GetProperty("netCollected").GetDecimal(), recorded.GetProperty("receiptsTotal").GetDecimal());
    }

    private static async Task<Guid> PayAsync(HttpClient client, Guid invoiceId, decimal amount, string method, string? reference, bool allowPartial = false)
    {
        var response = await client.PostAsJsonAsync($"/api/billing/invoices/{invoiceId}/payments",
            new { amount, paymentMethod = method, idempotencyKey = Guid.NewGuid().ToString(), reference, allowPartial });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("payment").GetProperty("id").GetGuid();
    }
}

internal static class PaymentTestHost
{
    public static WebApplicationFactory<Program> Create(string? connectionString) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Development");
            if (connectionString != null) host.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
            host.ConfigureServices(services => services.RemoveAll<IHostedService>());
        });

    /// <summary>
    /// A client signed in with <paramref name="role"/>. Roles are resolved from the database on every request, so a
    /// role other than <paramref name="admin"/>'s ADMIN gets its own user holding exactly that role.
    /// </summary>
    public static async Task<HttpClient> ClientAsync(WebApplicationFactory<Program> factory, User admin, string role)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var userId = role == "ADMIN" ? admin.Id : (await IntegrationTestUser.CreateAsync(db, role)).Id;
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId); // current security revision
        var client = factory.CreateClient();
        var tokens = factory.Services.GetRequiredService<IJwtTokenService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GenerateUserToken(user, [role], []));
        SignedInUsers.AddOrUpdate(client, user.Id);
        return client;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<HttpClient, object> SignedInUsers = new();

    /// <summary>The user a client from <see cref="ClientAsync"/> is signed in as.</summary>
    public static Guid UserIdOf(HttpClient client) =>
        SignedInUsers.TryGetValue(client, out var id) ? (Guid)id : throw new InvalidOperationException("Client was not created by ClientAsync.");

    public static async Task SetTaxFixtureAsync(IServiceProvider services)
    {
        // Shared test fixture (not an approved business value), as in the other lifecycle tests.
        var settings = services.GetRequiredService<ISystemSettingsRepository>();
        await settings.SetSettingValueAsync("billing.tax_percent", "18");
        await settings.SetSettingValueAsync("billing.tax_method", "\"INCLUSIVE\"");
    }

    /// <summary>Starts a session on a new device; the session service issues its invoice with the configured pricing.</summary>
    public static async Task<SessionInvoice> NewInvoiceAsync(WebApplicationFactory<Program> factory, User admin)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var device = new Device { DeviceCode = $"PAY-{Guid.NewGuid():N}"[..18], DisplayName = "M02 payment PC", RegistrationStatus = "APPROVED" };
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        var session = await scope.ServiceProvider.GetRequiredService<IGamingSessionService>().StartSessionAsync(
            new StartSessionRequestDto { DeviceId = device.Id, CustomerName = "M02 payment fixture", DurationMinutes = 60 }, admin.Id);
        var invoice = await db.SessionInvoices.AsNoTracking().SingleAsync(i => i.SessionId == session.Id);
        Assert.True(invoice.TotalAmount > 1m, "the fixture invoice must have a payable total");
        return invoice;
    }
}

public sealed class IsolatedPaymentDatabase : IAsyncDisposable
{
    private readonly NpgsqlConnectionStringBuilder _admin;
    public string Name { get; }
    public string ConnectionString { get; }
    public string Host => _admin.Host!;
    public int Port => _admin.Port;
    public string Username => _admin.Username!;

    private IsolatedPaymentDatabase(NpgsqlConnectionStringBuilder admin, string name)
    {
        _admin = admin;
        Name = name;
        ConnectionString = new NpgsqlConnectionStringBuilder(admin.ConnectionString) { Database = name, Pooling = false }.ConnectionString;
    }

    public static async Task<IsolatedPaymentDatabase> CreateAsync()
    {
        var expected = Environment.GetEnvironmentVariable("GAMINGCAFE_TEST_TARGET_DATABASE");
        var settings = new NpgsqlConnectionStringBuilder(DatabaseTargetGuard.ValidateIsolatedTestConnection(
            Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"), expected, hasExpectedDatabaseEnvVar: true));
        Assert.True(settings.Host is "localhost" or "127.0.0.1" or "::1");
        var name = DatabaseTargetGuard.ValidateTargetDatabaseName($"gcms_payment_test_{Guid.NewGuid():N}");
        await using (var provisioning = new NpgsqlConnection(settings.ConnectionString))
        {
            await provisioning.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {name} TEMPLATE template0", provisioning) { CommandTimeout = 120 };
            await create.ExecuteNonQueryAsync();
        }
        var database = new IsolatedPaymentDatabase(settings, name);
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(database.ConnectionString).Options;
        await using var migrationDb = new GamingCafeDbContext(options);
        migrationDb.Database.SetCommandTimeout(120);
        await DatabaseTargetGuard.AssertConnectedDatabaseAsync(migrationDb, name, settings.Host, settings.Port, settings.Username);
        await migrationDb.Database.MigrateAsync();
        return database;
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var provisioning = new NpgsqlConnection(_admin.ConnectionString);
        await provisioning.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {Name} WITH (FORCE)", provisioning) { CommandTimeout = 120 };
        await drop.ExecuteNonQueryAsync();
    }
}
