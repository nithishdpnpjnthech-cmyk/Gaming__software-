using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using Xunit.Abstractions;

namespace GamingCafe.IntegrationTests.M03;

[Collection(M03Collection.Name)]
public sealed class M03ConcurrencyTests
{
    private const int SessionRequests = 25;
    private const int PaymentRequests = 20;
    private readonly M03Database _fx;
    private readonly ITestOutputHelper _out;
    public M03ConcurrencyTests(M03Database fx, ITestOutputHelper output) { _fx = fx; _out = output; }

    private void Report<T>(string title, List<(int Index, T? Result, Exception? Error)> results)
    {
        _out.WriteLine($"== {title}: requests={results.Count} succeeded={results.Count(r => r.Error == null)} rejected={results.Count(r => r.Error != null)}");
        foreach (var g in results.Where(r => r.Error != null).GroupBy(r => $"{r.Error!.GetType().Name}: {r.Error.Message}"))
            _out.WriteLine($"   rejected x{g.Count()} -> {g.Key}");
    }

    private async Task<string> IsolationLevelAsync()
    {
        await using var conn = new NpgsqlConnection(_fx.ConnectionString);
        await conn.OpenAsync();
        return (string)(await new NpgsqlCommand("SHOW default_transaction_isolation", conn).ExecuteScalarAsync())!;
    }

    private async Task AssertSingleOpenSessionAsync(Guid deviceId)
    {
        await using var db = _fx.CreateContext();
        var sessions = await db.GamingSessions.AsNoTracking().Where(s => s.DeviceId == deviceId).ToListAsync();
        var ids = sessions.Select(s => s.Id).ToList();
        var invoices = await db.SessionInvoices.AsNoTracking().CountAsync(i => ids.Contains(i.SessionId));
        var events = await db.SessionEvents.AsNoTracking().CountAsync(e => e.DeviceId == deviceId);
        var audits = await db.AuditLogs.AsNoTracking().CountAsync(a => a.Action == "SESSION_STARTED" && a.TargetId.HasValue && ids.Contains(a.TargetId.Value));
        _out.WriteLine($"   final DB state: sessions={sessions.Count} open={sessions.Count(s => s.SessionStatus is "CREATED" or "ACTIVE" or "PAUSED")} invoices={invoices} session_events={events} audit SESSION_STARTED={audits}");
        sessions.Should().ContainSingle().Which.SessionStatus.Should().Be("ACTIVE");
        invoices.Should().Be(1, "rejected attempts must not leave orphan invoices");
        events.Should().Be(2, "exactly SESSION_CREATED + SESSION_STARTED of the winning request");
        audits.Should().Be(1);
    }

    // ---------------- Session concurrency ----------------

    [M03Fact]
    public async Task ConcurrentStartSession_SamePc_ServiceLayer_ExactlyOneActiveSession()
    {
        _out.WriteLine($"default_transaction_isolation = {await IsolationLevelAsync()}");
        var device = await _fx.CreateApprovedDeviceAsync("CS");
        var results = await M03Database.RunSimultaneouslyAsync(SessionRequests, async i =>
        {
            await using var db = _fx.CreateContext();
            return await M03Database.CreateSessionService(db).StartSessionAsync(new StartSessionRequestDto
            {
                DeviceId = device, CustomerName = $"Racer {i}", PricingType = "HOURLY", DurationMinutes = 60, PaymentMethod = "CASH"
            }, M03Database.AdminUserId);
        });
        Report("StartSessionAsync x" + SessionRequests + " on one PC", results);
        results.Count(r => r.Error == null).Should().Be(1);
        results.Where(r => r.Error != null).Should().OnlyContain(r => r.Error is InvalidOperationException && r.Error.Message.Contains("active"));
        await AssertSingleOpenSessionAsync(device);
    }

    [M03Fact]
    public async Task ConcurrentStartSession_SamePc_HttpApi_ExactlyOneActiveSession()
    {
        await using var factory = new M03ApiFactory(_fx);
        factory.AssertIsolatedDatabase();
        var device = await _fx.CreateApprovedDeviceAsync("HTTP");
        var token = CreateToken(factory, "SUPER_ADMIN");

        var results = await M03Database.RunSimultaneouslyAsync(SessionRequests, async i =>
        {
            using var client = factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var resp = await client.PostAsJsonAsync("/api/sessions/start", new StartSessionRequestDto
            {
                DeviceId = device, CustomerName = $"Http Racer {i}", PricingType = "HOURLY", DurationMinutes = 60, PaymentMethod = "CASH"
            });
            return (resp.StatusCode, Body: await resp.Content.ReadAsStringAsync());
        });
        var byStatus = results.GroupBy(r => r.Result.StatusCode).ToDictionary(g => g.Key, g => g.Count());
        _out.WriteLine($"== POST /api/sessions/start x{SessionRequests}: " + string.Join(", ", byStatus.Select(kv => $"{(int)kv.Key} {kv.Key} x{kv.Value}")));
        foreach (var g in results.Where(r => r.Result.StatusCode != HttpStatusCode.OK).GroupBy(r => r.Result.Body)) _out.WriteLine($"   x{g.Count()} {g.Key}");
        results.Should().OnlyContain(r => r.Error == null);
        byStatus.GetValueOrDefault(HttpStatusCode.OK).Should().Be(1);
        byStatus.GetValueOrDefault(HttpStatusCode.Conflict).Should().Be(SessionRequests - 1, "duplicates are business conflicts (409), never 500");
        await AssertSingleOpenSessionAsync(device);
    }

    // ---------------- Payment concurrency ----------------

    private async Task<(List<SessionPayment> Payments, SessionInvoice Invoice, GamingSession Session)> LoadBillingAsync(Guid invoiceId)
    {
        await using var db = _fx.CreateContext();
        var invoice = await db.SessionInvoices.AsNoTracking().SingleAsync(i => i.Id == invoiceId);
        var session = await db.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == invoice.SessionId);
        var payments = await db.SessionPayments.AsNoTracking().Where(p => p.InvoiceId == invoiceId).ToListAsync();
        var audits = await db.AuditLogs.AsNoTracking().CountAsync(a => a.TargetId == invoiceId);
        var outbox = await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM notification_outbox WHERE payload_json->>'invoiceId' = {invoiceId.ToString()}").SingleAsync();
        _out.WriteLine($"   final DB state: invoice={invoice.InvoiceStatus} total={invoice.TotalAmount} payments={payments.Count} sum={payments.Sum(p => p.Amount)} session.payment_status={session.PaymentStatus} audit_rows={audits} outbox_rows={outbox}");
        audits.Should().Be(payments.Count, "every recorded payment has exactly one audit row and rejected attempts leave none");
        outbox.Should().Be(payments.Count, "every recorded payment has exactly one notification and rejected attempts leave none");
        return (payments, invoice, session);
    }

    [M03Fact]
    public async Task ConcurrentFullCashPayments_DifferentKeys_OnlyOnePaymentRecorded()
    {
        var device = await _fx.CreateApprovedDeviceAsync("PAY");
        var (_, invoiceId, total) = await _fx.StartSessionAsync(device);
        var results = await M03Database.RunSimultaneouslyAsync(PaymentRequests, async i =>
        {
            await using var db = _fx.CreateContext();
            return await new BillingService(db).ConfirmCashAsync(invoiceId, total, $"m03-full-{i}-{Guid.NewGuid():N}", M03Database.AdminUserId, default);
        });
        Report($"ConfirmCashAsync(full {total}) x{PaymentRequests}, distinct idempotency keys", results);
        results.Count(r => r.Error == null).Should().Be(1);
        results.Where(r => r.Error != null).Should().OnlyContain(r => r.Error is InvalidOperationException);
        var (payments, invoice, session) = await LoadBillingAsync(invoiceId);
        payments.Should().ContainSingle().Which.Amount.Should().Be(total);
        invoice.InvoiceStatus.Should().Be("PAID");
        session.PaymentStatus.Should().Be("PAID");
    }

    [M03Fact]
    public async Task ConcurrentCashPayments_SameIdempotencyKey_OneLedgerRow_AndEveryCallerGetsThatPayment()
    {
        var device = await _fx.CreateApprovedDeviceAsync("IDEM");
        var (_, invoiceId, total) = await _fx.StartSessionAsync(device);
        var key = $"m03-same-key-{Guid.NewGuid():N}";
        var results = await M03Database.RunSimultaneouslyAsync(PaymentRequests, async _ =>
        {
            await using var db = _fx.CreateContext();
            return await new BillingService(db).ConfirmCashAsync(invoiceId, total, key, M03Database.AdminUserId, default);
        });
        Report($"ConfirmCashAsync x{PaymentRequests} with ONE idempotency key", results);
        var (payments, invoice, _) = await LoadBillingAsync(invoiceId);
        payments.Should().ContainSingle();
        invoice.InvoiceStatus.Should().Be("PAID");
        // Approved idempotency rule: a replay of the same key returns the original payment instead of failing.
        results.Should().OnlyContain(r => r.Error == null, "a concurrent replay of the same key must return the recorded payment");
        results.Select(r => r.Result!.Id).Distinct().Should().ContainSingle().Which.Should().Be(payments[0].Id);
    }

    [M03Fact]
    public async Task ConcurrentPartialCashPayments_CannotOverpayInvoice()
    {
        var device = await _fx.CreateApprovedDeviceAsync("PART");
        var (_, invoiceId, total) = await _fx.StartSessionAsync(device);
        var part = Math.Round(total * 0.4m, 2, MidpointRounding.ToZero); // three parts exceed the total
        var results = await M03Database.RunSimultaneouslyAsync(PaymentRequests, async i =>
        {
            await using var db = _fx.CreateContext();
            return await new BillingService(db).ConfirmCashAsync(invoiceId, part, $"m03-part-{i}-{Guid.NewGuid():N}", M03Database.AdminUserId, default, allowPartial: true);
        });
        Report($"ConfirmCashAsync(partial {part} of {total}) x{PaymentRequests}", results);
        var (payments, invoice, session) = await LoadBillingAsync(invoiceId);
        payments.Sum(p => p.Amount).Should().BeLessThanOrEqualTo(total, "the ledger must never exceed the invoice");
        payments.Count.Should().Be(results.Count(r => r.Error == null));
        invoice.InvoiceStatus.Should().Be("PARTIALLY_PAID");
        session.PaymentStatus.Should().Be("PARTIALLY_PAID");

        // Second wave against an already PARTIALLY_PAID invoice: same status before and after each write.
        var remaining = total - payments.Sum(p => p.Amount);
        var wave2Part = Math.Round(remaining * 0.6m, 2, MidpointRounding.ToZero);
        var wave2 = await M03Database.RunSimultaneouslyAsync(PaymentRequests, async i =>
        {
            await using var db = _fx.CreateContext();
            return await new BillingService(db).ConfirmCashAsync(invoiceId, wave2Part, $"m03-part2-{i}-{Guid.NewGuid():N}", M03Database.AdminUserId, default, allowPartial: true);
        });
        Report($"wave 2: ConfirmCashAsync(partial {wave2Part}, remaining {remaining}) x{PaymentRequests}", wave2);
        (payments, invoice, _) = await LoadBillingAsync(invoiceId);
        payments.Sum(p => p.Amount).Should().BeLessThanOrEqualTo(total, "concurrent partial payments must not overpay");
        wave2.Count(r => r.Error == null).Should().Be(1);
    }

    [M03Fact]
    public async Task ConcurrentRefunds_DifferentKeys_OnlyOneRefundRecorded()
    {
        var device = await _fx.CreateApprovedDeviceAsync("REF");
        var (_, invoiceId, total) = await _fx.StartSessionAsync(device);
        await using (var db0 = _fx.CreateContext())
            await new BillingService(db0).ConfirmCashAsync(invoiceId, total, $"m03-refpay-{Guid.NewGuid():N}", M03Database.AdminUserId, default);
        var results = await M03Database.RunSimultaneouslyAsync(PaymentRequests, async i =>
        {
            await using var db = _fx.CreateContext();
            return await new BillingService(db).ConfirmCashRefundAsync(invoiceId, total, $"m03-refund-{i}-{Guid.NewGuid():N}", M03Database.AdminUserId, default);
        });
        Report($"ConfirmCashRefundAsync({total}) x{PaymentRequests}", results);
        results.Count(r => r.Error == null).Should().Be(1);
        var (payments, invoice, session) = await LoadBillingAsync(invoiceId);
        payments.Count(p => p.PaymentType == "REFUND").Should().Be(1);
        payments.Sum(p => p.Amount).Should().Be(0m);
        invoice.InvoiceStatus.Should().Be("REFUNDED");
        session.PaymentStatus.Should().Be("REFUNDED");
    }

    [M03Fact]
    public async Task ConcurrentCashPayments_HttpApi_DistinctAndReplayedKeys()
    {
        await using var factory = new M03ApiFactory(_fx);
        factory.AssertIsolatedDatabase();
        var token = CreateToken(factory, "STAFF");
        var device = await _fx.CreateApprovedDeviceAsync("HPAY");
        var (_, invoiceId, total) = await _fx.StartSessionAsync(device);
        var replayKey = $"m03-http-replay-{Guid.NewGuid():N}";

        // The API's error response and log carry no exception message. Record what the server throws, to print if a request fails.
        var thrown = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        void Record(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e) =>
            thrown.AddOrUpdate($"{e.Exception.GetType().Name}: {e.Exception.Message} >> {e.Exception.InnerException?.Message}", 1, (_, n) => n + 1);

        // Half the callers reuse one key (client retries), half use their own key (double submission by different staff).
        AppDomain.CurrentDomain.FirstChanceException += Record;
        var results = await M03Database.RunSimultaneouslyAsync(PaymentRequests, async i =>
        {
            using var client = factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var key = i % 2 == 0 ? replayKey : $"m03-http-{i}-{Guid.NewGuid():N}";
            var resp = await client.PostAsJsonAsync($"/api/billing/invoices/{invoiceId}/cash-confirmations", new { amount = total, idempotencyKey = key });
            return (resp.StatusCode, Key: key, Body: await resp.Content.ReadAsStringAsync());
        });
        AppDomain.CurrentDomain.FirstChanceException -= Record;
        var byStatus = results.GroupBy(r => r.Result.StatusCode).ToDictionary(g => g.Key, g => g.Count());
        if (byStatus.ContainsKey(HttpStatusCode.InternalServerError))
            foreach (var (what, count) in thrown.OrderByDescending(t => t.Value)) _out.WriteLine($"   thrown x{count} {what}");
        _out.WriteLine($"== POST cash-confirmations x{PaymentRequests} (10 replay one key, 10 distinct keys): " + string.Join(", ", byStatus.Select(kv => $"{(int)kv.Key} {kv.Key} x{kv.Value}")));
        foreach (var g in results.Where(r => r.Result.StatusCode != HttpStatusCode.OK).GroupBy(r => r.Result.Body)) _out.WriteLine($"   x{g.Count()} {g.Key}");
        results.Should().OnlyContain(r => r.Error == null);
        byStatus.Keys.Should().NotContain(HttpStatusCode.InternalServerError);
        var (payments, invoice, _) = await LoadBillingAsync(invoiceId);
        payments.Should().ContainSingle("only one payment may settle the invoice");
        invoice.InvoiceStatus.Should().Be("PAID");
        var okKeys = results.Where(r => r.Result.StatusCode == HttpStatusCode.OK).Select(r => r.Result.Key).Distinct().ToList();
        okKeys.Should().ContainSingle().Which.Should().Be(payments[0].IdempotencyKey, "every 200 response refers to the one recorded payment");
    }

    [M03Fact]
    public async Task ConcurrentRefunds_SameIdempotencyKey_OneRefund_AndEveryCallerGetsThatRefund()
    {
        var device = await _fx.CreateApprovedDeviceAsync("REFK");
        var (_, invoiceId, total) = await _fx.StartSessionAsync(device);
        await using (var db0 = _fx.CreateContext())
            await new BillingService(db0).ConfirmCashAsync(invoiceId, total, $"m03-refkpay-{Guid.NewGuid():N}", M03Database.AdminUserId, default);
        var key = $"m03-refund-same-{Guid.NewGuid():N}";
        var results = await M03Database.RunSimultaneouslyAsync(PaymentRequests, async _ =>
        {
            await using var db = _fx.CreateContext();
            return await new BillingService(db).ConfirmCashRefundAsync(invoiceId, total, key, M03Database.AdminUserId, default);
        });
        Report($"ConfirmCashRefundAsync x{PaymentRequests} with ONE idempotency key", results);
        var (payments, invoice, _) = await LoadBillingAsync(invoiceId);
        payments.Count(p => p.PaymentType == "REFUND").Should().Be(1);
        invoice.InvoiceStatus.Should().Be("REFUNDED");
        results.Should().OnlyContain(r => r.Error == null, "a concurrent replay of the same refund key must return the recorded refund");
        results.Select(r => r.Result!.Id).Distinct().Should().ContainSingle();
    }

    [M03Fact]
    public async Task ConcurrentPaymentFailureRecords_SameIdempotencyKey_HttpApi_NoServerError_OneRow()
    {
        await using var factory = new M03ApiFactory(_fx);
        factory.AssertIsolatedDatabase();
        var token = CreateToken(factory, "STAFF");
        var device = await _fx.CreateApprovedDeviceAsync("FAILK");
        var (_, invoiceId, total) = await _fx.StartSessionAsync(device);
        var key = $"m03-failure-same-{Guid.NewGuid():N}";
        var results = await M03Database.RunSimultaneouslyAsync(PaymentRequests, async _ =>
        {
            using var client = factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var resp = await client.PostAsJsonAsync($"/api/billing/invoices/{invoiceId}/payment-failures", new { amount = total, idempotencyKey = key, reason = "card declined (M03 test)" });
            return (resp.StatusCode, Body: await resp.Content.ReadAsStringAsync());
        });
        var byStatus = results.GroupBy(r => r.Result.StatusCode).ToDictionary(g => g.Key, g => g.Count());
        _out.WriteLine($"== POST payment-failures x{PaymentRequests} with ONE idempotency key: " + string.Join(", ", byStatus.Select(kv => $"{(int)kv.Key} {kv.Key} x{kv.Value}")));
        foreach (var g in results.Where(r => r.Result.StatusCode != HttpStatusCode.OK).GroupBy(r => r.Result.Body)) _out.WriteLine($"   x{g.Count()} {g.Key}");
        await using var db = _fx.CreateContext();
        var rows = await db.SessionPayments.AsNoTracking().Where(p => p.IdempotencyKey == key).ToListAsync();
        _out.WriteLine($"   final DB state: payment rows for key={rows.Count} status={string.Join(",", rows.Select(r => r.PaymentStatus))}; invoice={(await db.SessionInvoices.AsNoTracking().SingleAsync(i => i.Id == invoiceId)).InvoiceStatus}");
        rows.Should().ContainSingle().Which.PaymentStatus.Should().Be("FAILED");
        byStatus.Keys.Should().NotContain(HttpStatusCode.InternalServerError, "a duplicate idempotency key is a client retry, not a server fault");
        byStatus.GetValueOrDefault(HttpStatusCode.OK).Should().Be(PaymentRequests, "every replay returns the one recorded failure");
    }

    private static string CreateToken(M03ApiFactory factory, string role)
    {
        using var scope = factory.Services.CreateScope();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var admin = scope.ServiceProvider.GetRequiredService<GamingCafe.Api.Data.GamingCafeDbContext>().Users.AsNoTracking().Single(u => u.Id == M03Database.AdminUserId); // carries the stored security revision
        return jwt.GenerateUserToken(admin, new[] { role }, Array.Empty<string>());
    }
}
