using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace GamingCafe.IntegrationTests;

/// <summary>
/// M02 – one finalized invoice per eligible session, with immutable line items. Runs against the isolated
/// PostgreSQL test database named by GAMINGCAFE_TEST_TARGET_DATABASE (never the operational database).
/// The GST rate is a test fixture written to settings, exactly as the other lifecycle tests do.
/// </summary>
public sealed class M02FinalInvoiceTests : IAsyncLifetime
{
    private const string Immutable = "GCM02";
    private WebApplicationFactory<Program> _factory = null!;
    private User _admin = null!;
    private Device _device = null!;

    public async Task InitializeAsync()
    {
        _factory = CreateFactory();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var expected = Environment.GetEnvironmentVariable("GAMINGCAFE_TEST_TARGET_DATABASE");
        var target = new NpgsqlConnectionStringBuilder(DatabaseTargetGuard.ValidateIsolatedTestConnection(
            Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"), expected, hasExpectedDatabaseEnvVar: true));
        await DatabaseTargetGuard.AssertConnectedDatabaseAsync(db, expected!, target.Host, target.Port, target.Username);
        _admin = await IntegrationTestUser.CreateAsync(db);
        _device = new Device { DeviceCode = $"M02-{Guid.NewGuid():N}"[..18], DisplayName = "M02 invoice PC", RegistrationStatus = "APPROVED" };
        db.Devices.Add(_device);
        await db.SaveChangesAsync();
        await SetTaxFixtureAsync(scope.ServiceProvider.GetRequiredService<ISystemSettingsRepository>());
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task CompletedSession_GetsExactlyOneFinalInvoice_WithSnapshotLinesAndCorrectTotals()
    {
        var session = await StartAsync(60);
        await UseSessions(s => s.ExtendSessionAsync(session.Id, new ExtendSessionRequestDto { AdditionalMinutes = 30 }, _admin.Id));
        await UseSessions(s => s.EndSessionAsync(session.Id, _admin.Id));
        await UseSessions(s => s.EndSessionAsync(session.Id, _admin.Id)); // repeated completion request

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var invoices = await db.SessionInvoices.AsNoTracking().Where(i => i.SessionId == session.Id)
            .OrderBy(i => i.CreatedAtUtc).ThenBy(i => i.Id).ToListAsync();
        Assert.Equal(2, invoices.Count);
        var final = Assert.Single(await db.SessionFinalInvoices.AsNoTracking().Include(f => f.Lines)
            .Where(f => f.SessionId == session.Id).ToListAsync());
        var finalization = await db.Set<SessionInvoiceFinalization>().AsNoTracking().SingleAsync(f => f.SessionId == session.Id);

        Assert.Equal(finalization.Id, final.FinalizationId);
        Assert.Equal(SessionFinalInvoice.SourceSessionCompletion, final.FinalizationSource);
        Assert.Equal(_admin.Id, final.FinalizedByUserId);
        Assert.Equal(FinalInvoiceComposer.NumberFor(session.Id, final.SessionCompletedAtUtc), final.FinalInvoiceNumber);
        Assert.Equal(2, final.LineCount);
        var lines = final.Lines.OrderBy(l => l.LineNumber).ToList();
        Assert.Equal([SessionFinalInvoiceLine.TypeSession, SessionFinalInvoiceLine.TypeExtension], lines.Select(l => l.LineType));
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(invoices[i].Id, lines[i].SourceInvoiceId);
            Assert.Equal(invoices[i].Subtotal, lines[i].LineSubtotal);
            Assert.Equal(invoices[i].DiscountAmount, lines[i].DiscountAmount);
            Assert.Equal(invoices[i].TotalAmount, lines[i].LineTotal);
            Assert.Equal(invoices[i].TaxPercentageSnapshot, lines[i].TaxPercentage);
            Assert.Equal(TaxMethods.Inclusive, lines[i].TaxMethod);
            Assert.Equal(PricingCalculator.ApplyTax(lines[i].LineSubtotal - lines[i].DiscountAmount, lines[i].TaxPercentage, lines[i].TaxMethod).Tax, lines[i].TaxAmount);
            Assert.Equal(invoices[i].TaxAmount, lines[i].TaxAmount); // the issued invoice's own snapshot agrees
        }
        Assert.Equal(invoices.Sum(i => i.TotalAmount), final.TotalAmount);
        Assert.Equal(invoices.Sum(i => i.Subtotal), final.Subtotal);
        Assert.Equal(lines.Sum(l => l.TaxAmount), final.TaxAmount);

        // Database record check, independent of EF mapping.
        var row = await db.Database.SqlQuery<string>($"""
            SELECT f.final_invoice_number || '|' || f.total_amount::text || '|' || count(l.id)::text AS "Value"
            FROM session_final_invoices f JOIN session_final_invoice_lines l ON l.final_invoice_id = f.id
            WHERE f.session_id = {session.Id} GROUP BY f.id
            """).SingleAsync();
        Assert.Equal(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{final.FinalInvoiceNumber}|{final.TotalAmount:0.00}|2"), row);

        // Repeated API requests return the same invoice and never create another.
        using var client = Client("STAFF");
        using var first = await client.PostAsync($"/api/billing/sessions/{session.Id}/final-invoice", null);
        using var second = await client.PostAsync($"/api/billing/sessions/{session.Id}/final-invoice", null);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var body = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(final.Id, body.GetProperty("id").GetGuid());
        Assert.True(body.GetProperty("alreadyFinalized").GetBoolean());
        Assert.Equal(2, body.GetProperty("lines").GetArrayLength());
        using var read = await client.GetAsync($"/api/billing/sessions/{session.Id}/final-invoice");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(1, await db.SessionFinalInvoices.CountAsync(f => f.SessionId == session.Id));
    }

    /// <summary>
    /// An invoice issued under the EXCLUSIVE tax method carries tax on top of its net amount. Its snapshot is
    /// written directly here because the shared test settings stay INCLUSIVE for the other test classes.
    /// </summary>
    [Fact]
    public async Task ExclusiveTaxSnapshot_IsFinalizedWithTaxAddedOnTop_AndPassesTheDatabaseChecks()
    {
        var session = await StartAsync(60);
        await using (var setup = _factory.Services.CreateAsyncScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var issued = await db.SessionInvoices.AsNoTracking().SingleAsync(i => i.SessionId == session.Id);
            var (tax, total) = PricingCalculator.ApplyTax(issued.Subtotal - issued.DiscountAmount, issued.TaxPercentageSnapshot!.Value, TaxMethods.Exclusive);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE session_invoices SET tax_method_snapshot = 'EXCLUSIVE', tax_amount = {tax}, total_amount = {total} WHERE id = {issued.Id}");
        }
        await UseSessions(s => s.EndSessionAsync(session.Id, _admin.Id));

        await using var scope = _factory.Services.CreateAsyncScope();
        var check = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var invoice = await check.SessionInvoices.AsNoTracking().SingleAsync(i => i.SessionId == session.Id);
        var final = Assert.Single(await check.SessionFinalInvoices.AsNoTracking().Include(f => f.Lines)
            .Where(f => f.SessionId == session.Id).ToListAsync());
        var line = Assert.Single(final.Lines);
        Assert.True(invoice.TaxAmount > 0);
        Assert.Equal((TaxMethods.Exclusive, invoice.TaxAmount, invoice.TotalAmount), (line.TaxMethod, line.TaxAmount, line.LineTotal));
        Assert.Equal(line.LineSubtotal - line.DiscountAmount + line.TaxAmount, line.LineTotal);
        Assert.Equal((TaxMethods.Exclusive, invoice.Subtotal, invoice.TaxAmount, invoice.TotalAmount),
            (final.TaxMethod, final.Subtotal, final.TaxAmount, final.TotalAmount));

        // The method snapshot of a finalized source invoice is frozen like its amounts.
        var frozen = await Assert.ThrowsAsync<PostgresException>(() => check.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE session_invoices SET tax_method_snapshot = 'INCLUSIVE' WHERE id = {invoice.Id}"));
        Assert.Equal(Immutable, frozen.SqlState);
    }

    [Fact]
    public async Task DeferredSession_ConcurrentFinalizationRequests_CreateExactlyOneInvoice()
    {
        var session = await CompleteWithDeferredFinalizationAsync();

        var attempts = Enumerable.Range(0, 12).Select(async _ =>
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<InvoiceFinalizationService>().FinalizeAsync(session, _admin.Id, default);
        }).ToList();
        var results = await Task.WhenAll(attempts);

        Assert.Single(results, r => r.Created);
        Assert.Single(results.Select(r => r.Invoice.Id).Distinct());
        await using var verify = _factory.Services.CreateAsyncScope();
        var db = verify.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var final = await db.SessionFinalInvoices.AsNoTracking().SingleAsync(f => f.SessionId == session);
        Assert.Equal(SessionFinalInvoice.SourceApi, final.FinalizationSource);
        Assert.Equal(1, await db.SessionFinalInvoiceLines.CountAsync(l => l.FinalInvoiceId == final.Id));
        Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == "FINAL_INVOICE_CREATED" && a.TargetId == final.Id));
    }

    [Fact]
    public async Task FinalizedInvoiceAndLines_AreImmutable_ForSqlEfAndSourceInvoiceAmounts()
    {
        var session = await StartAsync(60);
        await UseSessions(s => s.EndSessionAsync(session.Id, _admin.Id));
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var final = await db.SessionFinalInvoices.AsNoTracking().Include(f => f.Lines).SingleAsync(f => f.SessionId == session.Id);
        var line = Assert.Single(final.Lines);
        string snapshot() => db.Database.SqlQuery<string>($"""
            SELECT (SELECT to_jsonb(f)::text FROM session_final_invoices f WHERE f.id = {final.Id})
                || (SELECT jsonb_agg(to_jsonb(l) ORDER BY l.line_number)::text FROM session_final_invoice_lines l WHERE l.final_invoice_id = {final.Id}) AS "Value"
            """).Single();
        var before = snapshot();

        async Task AssertRejected(FormattableString sql)
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(sql));
            Assert.Equal(Immutable, ex.SqlState);
        }
        await AssertRejected($"UPDATE session_final_invoice_lines SET description = 'changed' WHERE id = {line.Id}");
        await AssertRejected($"UPDATE session_final_invoice_lines SET quantity = 2, unit_price = unit_price WHERE id = {line.Id}");
        await AssertRejected($"UPDATE session_final_invoice_lines SET unit_price = 1, line_subtotal = 1, line_total = 1 - discount_amount WHERE id = {line.Id}");
        await AssertRejected($"UPDATE session_final_invoice_lines SET line_total = line_total WHERE id = {line.Id}");
        await AssertRejected($"UPDATE session_final_invoices SET total_amount = 0, subtotal = discount_amount WHERE id = {final.Id}");
        await AssertRejected($"DELETE FROM session_final_invoice_lines WHERE id = {line.Id}");
        await AssertRejected($"DELETE FROM session_final_invoices WHERE id = {final.Id}");
        var truncate = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("TRUNCATE session_final_invoice_lines"));
        Assert.Equal(Immutable, truncate.SqlState);

        // The source invoice keeps its pricing and tax snapshot.
        await AssertRejected($"UPDATE session_invoices SET total_amount = total_amount - 1, discount_amount = discount_amount + 1 WHERE id = {line.SourceInvoiceId}");
        await AssertRejected($"UPDATE session_invoices SET tax_percentage_snapshot = 0 WHERE id = {line.SourceInvoiceId}");

        // The application cannot change it silently either.
        var tracked = await db.SessionFinalInvoiceLines.SingleAsync(l => l.Id == line.Id);
        db.Entry(tracked).Property(l => l.UnitPrice).CurrentValue = 1m;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        db.SessionFinalInvoices.Remove(await db.SessionFinalInvoices.SingleAsync(f => f.Id == final.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        // Existing billing still works: the source invoice can be paid, and offers are refused.
        var invoice = await db.SessionInvoices.AsNoTracking().SingleAsync(i => i.Id == line.SourceInvoiceId);
        var payment = await new BillingService(db).ConfirmCashAsync(invoice.Id, invoice.TotalAmount, $"m02-{Guid.NewGuid():N}", _admin.Id, default);
        Assert.Equal("PAID", payment.PaymentStatus);
        Assert.Equal("PAID", (await db.SessionInvoices.AsNoTracking().SingleAsync(i => i.Id == invoice.Id)).InvoiceStatus);
        Assert.Equal(before, snapshot());
    }

    [Fact]
    public async Task UnknownActiveAndCancelledSessions_AreRejectedWithoutCreatingInvoices()
    {
        using var client = Client("ADMIN");
        using var unknown = await client.PostAsync($"/api/billing/sessions/{Guid.NewGuid()}/final-invoice", null);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        var active = await StartAsync(60);
        using var activeResponse = await client.PostAsync($"/api/billing/sessions/{active.Id}/final-invoice", null);
        Assert.Equal(HttpStatusCode.Conflict, activeResponse.StatusCode);
        var reasons = (await activeResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reasons");
        Assert.Contains(reasons.EnumerateArray(), r => r.GetString()!.Contains("only a completed session", StringComparison.Ordinal));
        using var missing = await client.GetAsync($"/api/billing/sessions/{active.Id}/final-invoice");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        await UseSessions(s => s.CancelSessionAsync(active.Id, _admin.Id));
        using var cancelled = await client.PostAsync($"/api/billing/sessions/{active.Id}/final-invoice", null);
        Assert.Equal(HttpStatusCode.Conflict, cancelled.StatusCode);

        using var anonymous = _factory.CreateClient();
        using var unauthorized = await anonymous.PostAsync($"/api/billing/sessions/{active.Id}/final-invoice", null);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        Assert.False(await db.SessionFinalInvoices.AnyAsync(f => f.SessionId == active.Id));
    }

    [Fact]
    public async Task FailedApiFinalization_RollsBackHeaderAndLines_AndCanBeRetried()
    {
        var session = await CompleteWithDeferredFinalizationAsync();
        var failLines = new FailLineInsertInterceptor();
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"))
            .AddInterceptors(failLines).Options;
        await using (var failing = new GamingCafeDbContext(options))
        {
            var service = new InvoiceFinalizationService(failing, NullLogger<InvoiceFinalizationService>.Instance);
            await Assert.ThrowsAnyAsync<Exception>(() => service.FinalizeAsync(session, _admin.Id, default));
            Assert.True(failLines.Triggered);
        }

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        Assert.False(await db.SessionFinalInvoices.AnyAsync(f => f.SessionId == session));
        var created = await db.AuditLogs.AsNoTracking().Where(a => a.Action == "FINAL_INVOICE_CREATED").Select(a => a.Details).ToListAsync();
        Assert.DoesNotContain(created, d => d != null && d.Contains(session.ToString(), StringComparison.OrdinalIgnoreCase));

        var retried = await scope.ServiceProvider.GetRequiredService<InvoiceFinalizationService>().FinalizeAsync(session, _admin.Id, default);
        Assert.True(retried.Created);
        Assert.Equal(1, await db.SessionFinalInvoices.CountAsync(f => f.SessionId == session));
    }

    [Fact]
    public async Task FailedFinalInvoiceInsert_RollsBackTheWholeSessionCompletion()
    {
        var session = await StartAsync(60);
        var failLines = new FailLineInsertInterceptor();
        await using var failingFactory = CreateFactory(failLines);
        using (var failingScope = failingFactory.Services.CreateScope())
        {
            var sessions = failingScope.ServiceProvider.GetRequiredService<IGamingSessionService>();
            await Assert.ThrowsAnyAsync<Exception>(() => sessions.EndSessionAsync(session.Id, _admin.Id));
        }
        Assert.True(failLines.Triggered);

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        Assert.Equal(SessionStatuses.Active, (await db.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id)).SessionStatus);
        Assert.False(await db.Set<SessionInvoiceFinalization>().AnyAsync(f => f.SessionId == session.Id));
        Assert.False(await db.SessionFinalInvoices.AnyAsync(f => f.SessionId == session.Id));

        await UseSessions(s => s.EndSessionAsync(session.Id, _admin.Id));
        Assert.Equal(1, await db.SessionFinalInvoices.CountAsync(f => f.SessionId == session.Id));
    }

    [Fact]
    public async Task Database_RejectsAHeaderThatDoesNotMatchItsLines_AtCommit()
    {
        var session = await CompleteWithDeferredFinalizationAsync();
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var finalization = await db.Set<SessionInvoiceFinalization>().AsNoTracking().SingleAsync(f => f.SessionId == session);
        var invoice = await db.SessionInvoices.AsNoTracking().SingleAsync(i => i.SessionId == session);
        var header = Guid.NewGuid();

        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO session_final_invoices (id, session_id, finalization_id, final_invoice_number, currency, billing_policy, tax_method,
                subtotal, discount_amount, tax_amount, total_amount, line_count, session_completed_at_utc, finalized_at_utc, finalization_source)
            VALUES ({header}, {session}, {finalization.Id}, {"M02-BAD-" + header.ToString("N")[..8]}, 'INR', 'purchased-duration-v1', 'INCLUSIVE',
                {invoice.Subtotal + 1}, {invoice.DiscountAmount}, 0, {invoice.TotalAmount + 1}, 1, now(), now(), 'API');
            INSERT INTO session_final_invoice_lines (id, final_invoice_id, line_number, source_invoice_id, source_invoice_number, line_type,
                description, quantity, unit_price, line_subtotal, discount_amount, line_total, tax_method, tax_percentage, tax_amount)
            VALUES ({Guid.NewGuid()}, {header}, 1, {invoice.Id}, {invoice.InvoiceNumber}, 'SESSION', 'Tampered header test', 1,
                {invoice.Subtotal}, {invoice.Subtotal}, {invoice.DiscountAmount}, {invoice.TotalAmount}, 'INCLUSIVE', {invoice.TaxPercentageSnapshot}, 0);
            """);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => tx.CommitAsync());
        Assert.Equal(Immutable, ex.SqlState);
        Assert.Contains("does not match its line items", ex.MessageText);
        await tx.DisposeAsync();
        await using var verify = _factory.Services.CreateAsyncScope();
        Assert.False(await verify.ServiceProvider.GetRequiredService<GamingCafeDbContext>().SessionFinalInvoices.AnyAsync(f => f.SessionId == session));
    }

    /// <summary>
    /// Completes a session whose automatic finalization is deferred (its invoice's tax snapshot is
    /// missing at completion), then restores the snapshot, leaving an eligible session without a final invoice.
    /// </summary>
    private async Task<Guid> CompleteWithDeferredFinalizationAsync()
    {
        var session = await StartAsync(60);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var rate = await db.SessionInvoices.Where(i => i.SessionId == session.Id).Select(i => i.TaxPercentageSnapshot).SingleAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE session_invoices SET tax_percentage_snapshot = NULL WHERE session_id = {session.Id}");
        await UseSessions(s => s.EndSessionAsync(session.Id, _admin.Id));
        Assert.False(await db.SessionFinalInvoices.AnyAsync(f => f.SessionId == session.Id));
        var deferred = await db.AuditLogs.AsNoTracking().SingleAsync(a => a.Action == "FINAL_INVOICE_DEFERRED" && a.TargetId == session.Id);
        Assert.Contains("no tax rate snapshot", deferred.Details);
        Assert.Equal(SessionStatuses.Completed, (await db.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id)).SessionStatus);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE session_invoices SET tax_percentage_snapshot = {rate} WHERE session_id = {session.Id}");
        return session.Id;
    }

    private WebApplicationFactory<Program> CreateFactory(IInterceptor? interceptor = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Development");
            host.ConfigureServices(services =>
            {
                services.RemoveAll<IHostedService>();
                if (interceptor is not null)
                    services.ConfigureDbContext<GamingCafeDbContext>(options => options.AddInterceptors(interceptor));
            });
        });

    private HttpClient Client(string role)
    {
        var client = _factory.CreateClient();
        var tokens = _factory.Services.GetRequiredService<IJwtTokenService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GenerateUserToken(_admin, [role], []));
        return client;
    }

    private Task<GamingSessionDto> StartAsync(int minutes) => UseSessions(s => s.StartSessionAsync(
        new StartSessionRequestDto { DeviceId = _device.Id, CustomerName = "M02 invoice fixture", DurationMinutes = minutes }, _admin.Id));

    private async Task<T> UseSessions<T>(Func<IGamingSessionService, Task<T>> action)
    {
        using var scope = _factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<IGamingSessionService>());
    }

    private static async Task SetTaxFixtureAsync(ISystemSettingsRepository settings)
    {
        // Shared test fixture (not an approved business value): the original GST-inclusive rule.
        await settings.SetSettingValueAsync("billing.tax_percent", "18");
        await settings.SetSettingValueAsync("billing.tax_method", "\"INCLUSIVE\"");
    }

    /// <summary>Fails the first INSERT into session_final_invoice_lines, after the header was written.</summary>
    private sealed class FailLineInsertInterceptor : DbCommandInterceptor
    {
        public bool Triggered { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Check(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Check(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void Check(DbCommand command)
        {
            if (Triggered || !command.CommandText.Contains("INSERT INTO session_final_invoice_lines", StringComparison.Ordinal)) return;
            Triggered = true;
            throw new InvalidOperationException("Injected failure while writing final invoice lines.");
        }
    }
}
