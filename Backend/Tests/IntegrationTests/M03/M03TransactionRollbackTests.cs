using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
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
public sealed class M03TransactionRollbackTests
{
    private readonly M03Database _fx;
    private readonly ITestOutputHelper _out;
    public M03TransactionRollbackTests(M03Database fx, ITestOutputHelper output) { _fx = fx; _out = output; }

    private async Task ExecAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(_fx.ConnectionString);
        await conn.OpenAsync();
        await new NpgsqlCommand(sql, conn).ExecuteNonQueryAsync();
    }

    /// <summary>Installs a trigger (isolated test database only) that raises when <paramref name="condition"/> matches.</summary>
    private async Task<IAsyncDisposable> InjectFailureAsync(string table, string condition)
    {
        var name = $"m03_fail_{table}";
        await ExecAsync($@"CREATE OR REPLACE FUNCTION {name}() RETURNS trigger AS $$ BEGIN
                IF {condition} THEN RAISE EXCEPTION 'M03 controlled failure on {table}' USING ERRCODE = 'P0001'; END IF; RETURN NEW; END $$ LANGUAGE plpgsql;
            DROP TRIGGER IF EXISTS {name} ON {table};
            CREATE TRIGGER {name} BEFORE INSERT ON {table} FOR EACH ROW EXECUTE FUNCTION {name}();");
        _out.WriteLine($"[setup] injected failure trigger {name} on {table} WHEN {condition}");
        return new Cleanup(async () => { await ExecAsync($"DROP TRIGGER IF EXISTS {name} ON {table}; DROP FUNCTION IF EXISTS {name}();"); _out.WriteLine($"[cleanup] removed {name}"); });
    }

    private sealed class Cleanup(Func<Task> action) : IAsyncDisposable { public async ValueTask DisposeAsync() => await action(); }

    private void LogException(Exception ex)
    {
        foreach (var e in M03Database.Chain(ex))
            _out.WriteLine($"[exception] {e.GetType().FullName}: {e.Message.Split('\n')[0]}" + (e is PostgresException p ? $" (SqlState={p.SqlState}, Table={p.TableName}, Constraint={p.ConstraintName})" : ""));
    }

    [M03Fact]
    public async Task ExplicitTransaction_FailureAfterValidSessionAndPayment_RollsBackEverything()
    {
        var device = await _fx.CreateApprovedDeviceAsync("RB1");
        var sessionId = Guid.NewGuid(); var invoiceId = Guid.NewGuid(); var paymentId = Guid.NewGuid();
        var key = $"m03-rb-{Guid.NewGuid():N}";

        await using (var db = _fx.CreateContext(_out))
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            // Operation 1 (valid): session + invoice + event.
            var now = DateTime.UtcNow;
            db.GamingSessions.Add(new GamingSession
            {
                Id = sessionId, DeviceId = device, CustomerName = "Rollback", SessionStatus = "ACTIVE", PricingType = "HOURLY",
                AppliedRateName = "fixture", AppliedHourlyRate = 60m, AllocatedDurationMinutes = 60, StartTimeUtc = now, EndTimeUtc = now.AddHours(1),
                BaseAmount = 60m, GstPercentageSnapshot = 18m, TaxAmount = 9.15m, TotalAmount = 60m, TaxMethodSnapshot = "INCLUSIVE",
                PaymentStatus = "PENDING", PaymentMethod = "CASH", CreatedByUserId = M03Database.AdminUserId
            });
            db.SessionInvoices.Add(new SessionInvoice { Id = invoiceId, SessionId = sessionId, InvoiceNumber = $"INV-RB-{sessionId:N}", Subtotal = 60m, TaxAmount = 9.15m, TotalAmount = 60m, InvoiceStatus = "ISSUED" });
            db.SessionEvents.Add(new SessionEvent { SessionId = sessionId, DeviceId = device, EventType = "SESSION_STARTED", ActorType = "ADMIN", OccurredAt = now });
            await db.SaveChangesAsync();
            // Operation 2 (valid): payment.
            db.SessionPayments.Add(new SessionPayment { Id = paymentId, InvoiceId = invoiceId, SessionId = sessionId, PaymentType = "INITIAL_PAYMENT", Amount = 60m, PaymentMethod = "CASH", PaymentStatus = "PAID", IdempotencyKey = key });
            await db.SaveChangesAsync();
            (await db.SessionPayments.CountAsync(p => p.SessionId == sessionId)).Should().Be(1, "visible inside the transaction");

            // Operation 3 (controlled failure): duplicate idempotency key.
            db.SessionPayments.Add(new SessionPayment { InvoiceId = invoiceId, SessionId = sessionId, PaymentType = "INITIAL_PAYMENT", Amount = 1m, PaymentMethod = "CASH", PaymentStatus = "PAID", IdempotencyKey = key });
            var failure = await FluentActions.Invoking(() => db.SaveChangesAsync()).Should().ThrowAsync<DbUpdateException>();
            LogException(failure.Which);
            ((PostgresException)failure.Which.InnerException!).SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
            await tx.RollbackAsync();
        }

        await using var check = _fx.CreateContext();
        var counts = new
        {
            Sessions = await check.GamingSessions.CountAsync(s => s.Id == sessionId),
            Invoices = await check.SessionInvoices.CountAsync(i => i.Id == invoiceId),
            Payments = await check.SessionPayments.CountAsync(p => p.SessionId == sessionId || p.IdempotencyKey == key),
            Events = await check.SessionEvents.CountAsync(e => e.SessionId == sessionId),
        };
        _out.WriteLine($"after rollback (new connection): {counts}");
        counts.Should().Be(new { Sessions = 0, Invoices = 0, Payments = 0, Events = 0 });
        // The PC is not left locked by a phantom active session and the key is reusable.
        var (newSession, _, _) = await _fx.StartSessionAsync(device);
        _out.WriteLine($"new session on same PC after rollback: {newSession}");
        (await _fx.FindFinancialViolationsAsync()).Should().BeEmpty();
    }

    [M03Fact]
    public async Task StartSession_FailureWhileWritingLifecycleEvents_LeavesNoPartialSessionInvoiceOrAudit()
    {
        var device = await _fx.CreateApprovedDeviceAsync("RB2");
        int auditsBefore; await using (var pre = _fx.CreateContext()) auditsBefore = await pre.AuditLogs.CountAsync(a => a.Action == "SESSION_STARTED");
        await using (await InjectFailureAsync("session_events", $"NEW.device_id = '{device}' AND NEW.event_type = 'SESSION_STARTED'"))
        {
            await using var db = _fx.CreateContext(_out);
            var failure = await FluentActions.Invoking(() => M03Database.CreateSessionService(db).StartSessionAsync(new StartSessionRequestDto
                { DeviceId = device, CustomerName = "Rollback 2", PricingType = "HOURLY", DurationMinutes = 60 }, M03Database.AdminUserId))
                .Should().ThrowAsync<DbUpdateException>();
            LogException(failure.Which);
        }
        await using var check = _fx.CreateContext();
        var sessions = await check.GamingSessions.Where(s => s.DeviceId == device).Select(s => s.Id).ToListAsync();
        var state = new
        {
            Sessions = sessions.Count,
            Invoices = await check.SessionInvoices.CountAsync(i => sessions.Contains(i.SessionId)),
            Events = await check.SessionEvents.CountAsync(e => e.DeviceId == device),
            Audit = await check.AuditLogs.CountAsync(a => a.Action == "SESSION_STARTED") - auditsBefore,
            Commands = await check.DeviceCommands.CountAsync(c => c.DeviceId == device),
        };
        _out.WriteLine($"after failed StartSession: {state}");
        state.Should().Be(new { Sessions = 0, Invoices = 0, Events = 0, Audit = 0, Commands = 0 }, "the UNLOCK command is only dispatched after a successful save");
        var (retry, _, _) = await _fx.StartSessionAsync(device);
        _out.WriteLine($"retry after removing the fault succeeded: session {retry}");
    }

    [M03Fact]
    public async Task CashPayment_FailureWhileWritingNotification_LeavesNoPaymentAndInvoiceUnpaid_KeyReusable()
    {
        var device = await _fx.CreateApprovedDeviceAsync("RB3");
        var (sessionId, invoiceId, total) = await _fx.StartSessionAsync(device);
        var key = $"m03-rb3-{Guid.NewGuid():N}";
        await using (await InjectFailureAsync("notification_outbox", $"NEW.payload_json::text LIKE '%{invoiceId}%'"))
        {
            await using var db = _fx.CreateContext(_out);
            var failure = await FluentActions.Invoking(() => new BillingService(db).ConfirmCashAsync(invoiceId, total, key, M03Database.AdminUserId, default))
                .Should().ThrowAsync<Exception>();
            LogException(failure.Which);
        }
        await using (var check = _fx.CreateContext())
        {
            var invoice = await check.SessionInvoices.AsNoTracking().SingleAsync(i => i.Id == invoiceId);
            var session = await check.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == sessionId);
            var payments = await check.SessionPayments.CountAsync(p => p.InvoiceId == invoiceId);
            var audits = await check.AuditLogs.CountAsync(a => a.TargetId == invoiceId);
            _out.WriteLine($"after failed payment: invoice={invoice.InvoiceStatus} session.payment_status={session.PaymentStatus} payments={payments} audit={audits}");
            (invoice.InvoiceStatus, session.PaymentStatus, payments, audits).Should().Be(("ISSUED", "PENDING", 0, 0));
        }
        await using (var db = _fx.CreateContext())
        {
            var payment = await new BillingService(db).ConfirmCashAsync(invoiceId, total, key, M03Database.AdminUserId, default);
            _out.WriteLine($"retry with the same key after the fault was removed: payment {payment.Id} {payment.Amount} {payment.PaymentStatus}");
        }
        (await _fx.FindFinancialViolationsAsync()).Should().BeEmpty();
    }

    [M03Fact]
    public async Task HttpStartSession_DatabaseFailure_Returns500WithCorrelationId_LogsIt_AndPersistsNothing()
    {
        await using var factory = new M03ApiFactory(_fx);
        factory.AssertIsolatedDatabase();
        var device = await _fx.CreateApprovedDeviceAsync("RB4");
        string token;
        using (var scope = factory.Services.CreateScope())
            token = scope.ServiceProvider.GetRequiredService<IJwtTokenService>()
                .GenerateUserToken(scope.ServiceProvider.GetRequiredService<GamingCafe.Api.Data.GamingCafeDbContext>().Users.AsNoTracking()
                    .Single(u => u.Id == M03Database.AdminUserId), new[] { "SUPER_ADMIN" }, Array.Empty<string>());
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        HttpStatusCode status; string body;
        await using (await InjectFailureAsync("session_invoices", $"NEW.invoice_number LIKE 'INV-%' AND EXISTS (SELECT 1 FROM gaming_sessions s WHERE s.id = NEW.session_id AND s.device_id = '{device}')"))
        {
            var resp = await client.PostAsJsonAsync("/api/sessions/start", new StartSessionRequestDto { DeviceId = device, CustomerName = "Http rollback", PricingType = "HOURLY", DurationMinutes = 60 });
            status = resp.StatusCode; body = await resp.Content.ReadAsStringAsync();
        }
        _out.WriteLine($"HTTP {(int)status}: {body}");
        status.Should().Be(HttpStatusCode.InternalServerError);
        body.Should().NotContain("M03 controlled failure", "internal database errors are not leaked to clients");
        var correlationId = JsonDocument.Parse(body).RootElement.GetProperty("correlationId").GetString()!;

        // Application log (Serilog file sink configured by Program.cs).
        var logDir = new[] { Path.Combine(Directory.GetCurrentDirectory(), "logs"), Path.Combine(AppContext.BaseDirectory, "logs") }.FirstOrDefault(Directory.Exists);
        var logLines = logDir == null ? Array.Empty<string>() : Directory.GetFiles(logDir, "server-*.log").SelectMany(f =>
        {
            using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new StreamReader(fs).ReadToEnd().Split('\n');
        }).ToArray();
        var hit = Array.FindIndex(logLines, l => l.Contains(correlationId));
        _out.WriteLine($"application log dir: {logDir}");
        if (hit >= 0) foreach (var l in logLines.Skip(hit).Take(6)) _out.WriteLine("[app-log] " + l.TrimEnd());
        hit.Should().BeGreaterThanOrEqualTo(0, "the unhandled exception is logged with its correlation id");

        await using var check = _fx.CreateContext();
        (await check.GamingSessions.CountAsync(s => s.DeviceId == device)).Should().Be(0);
        (await check.SessionEvents.CountAsync(e => e.DeviceId == device)).Should().Be(0);
        (await _fx.FindFinancialViolationsAsync()).Should().BeEmpty();
    }
}
