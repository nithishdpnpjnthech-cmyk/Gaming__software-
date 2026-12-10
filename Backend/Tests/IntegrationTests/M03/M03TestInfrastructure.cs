using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;
using Xunit.Abstractions;

namespace GamingCafe.IntegrationTests.M03;

/// <summary>
/// M03 database validation tests run ONLY against a disposable PostgreSQL server named by
/// GCMS_M03_ADMIN_CONNECTION (a role allowed to CREATE/DROP DATABASE). Each run creates its own
/// gcms_m03_it_* database, applies the real EF Core migrations and drops it afterwards.
/// Without the variable every M03 test is reported as Skipped, never as passed.
/// </summary>
public sealed class M03FactAttribute : FactAttribute
{
    public M03FactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(M03Database.AdminConnectionVariable)))
            Skip = $"Set {M03Database.AdminConnectionVariable} to a disposable PostgreSQL server to run M03 database tests.";
    }
}

[CollectionDefinition(Name)]
public sealed class M03Collection : ICollectionFixture<M03Database>
{
    public const string Name = "M03 isolated PostgreSQL";
}

public sealed class M03Database : IAsyncLifetime
{
    public const string AdminConnectionVariable = "GCMS_M03_ADMIN_CONNECTION";
    public const string DatabasePrefix = "gcms_m03_it_";
    public static readonly Guid AdminUserId = Guid.Parse("a0300000-0000-0000-0000-000000000001");

    private string? _adminConnection;
    public string DatabaseName { get; private set; } = "";
    public string ConnectionString { get; private set; } = "";
    public IReadOnlyList<string> AppliedMigrations { get; private set; } = Array.Empty<string>();

    public async Task InitializeAsync()
    {
        _adminConnection = Environment.GetEnvironmentVariable(AdminConnectionVariable);
        if (string.IsNullOrWhiteSpace(_adminConnection)) return;

        DatabaseName = $"{DatabasePrefix}{DateTime.UtcNow:yyyyMMddHHmmss}_{Guid.NewGuid().ToString("N")[..6]}";
        var admin = new NpgsqlConnectionStringBuilder(_adminConnection) { Database = "postgres", Pooling = false };
        await using (var conn = new NpgsqlConnection(admin.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{DatabaseName}\"", conn);
            await cmd.ExecuteNonQueryAsync();
        }
        ConnectionString = new NpgsqlConnectionStringBuilder(_adminConnection)
        {
            Database = DatabaseName,
            MaxPoolSize = 200,
            ApplicationName = "gcms-m03-tests"
        }.ConnectionString;

        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        AppliedMigrations = (await db.Database.GetAppliedMigrationsAsync()).ToList();

        // Baseline test data: an administrator (FK target for created_by/recorded_by) and billing configuration.
        // These values are test fixtures for an isolated database, not application fallbacks.
        db.Users.Add(new User { Id = AdminUserId, Username = "m03_admin", PasswordHash = "m03-not-a-real-hash", IsActive = true });
        db.UserRoles.Add(new UserRole { UserId = AdminUserId, RoleId = Guid.Parse("00000000-0000-0000-0000-000000000001") });
        await db.SaveChangesAsync();
        var settings = new SystemSettingsRepository(db);
        await settings.SetSettingValueAsync(BillingSettingKeys.TaxPercent, "18", AdminUserId);
        await settings.SetSettingValueAsync(BillingSettingKeys.TaxMethod, "\"INCLUSIVE\"", AdminUserId);
        await settings.SetSettingValueAsync(BillingSettingKeys.QuoteValidityMinutes, "10", AdminUserId);
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(_adminConnection) || string.IsNullOrEmpty(DatabaseName)) return;
        if (Environment.GetEnvironmentVariable("GCMS_M03_KEEP_DB") == "1") return;
        NpgsqlConnection.ClearAllPools();
        var admin = new NpgsqlConnectionStringBuilder(_adminConnection) { Database = "postgres", Pooling = false };
        await using var conn = new NpgsqlConnection(admin.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{DatabaseName}\" WITH (FORCE)", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    public GamingCafeDbContext CreateContext(ITestOutputHelper? log = null, string? connectionString = null)
    {
        var builder = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(connectionString ?? ConnectionString);
        if (log != null)
        {
            builder.LogTo(m => SafeWrite(log, m), new[]
            {
                RelationalEventId.TransactionStarted, RelationalEventId.TransactionCommitted,
                RelationalEventId.TransactionRolledBack, RelationalEventId.CommandError, CoreEventId.SaveChangesFailed
            }, LogLevel.Debug);
        }
        return new GamingCafeDbContext(builder.Options);
    }

    public static void SafeWrite(ITestOutputHelper log, string message)
    {
        try { log.WriteLine(message.TrimEnd()); } catch (InvalidOperationException) { /* test already finished */ }
    }

    public static GamingSessionService CreateSessionService(GamingCafeDbContext db)
    {
        var sessions = new SessionRepository(db);
        var devices = new DeviceRepository(db);
        var logs = new LogRepository(db);
        var tax = new TaxConfigurationProvider(new SystemSettingsRepository(db));
        return new GamingSessionService(sessions, devices, new PricingEngine(sessions, tax), logs,
            new DeviceCommandService(new CommandRepository(db), devices, logs), null, null, tax);
    }

    public async Task<Guid> CreateApprovedDeviceAsync(string label)
    {
        await using var db = CreateContext();
        var device = new Device
        {
            Id = Guid.NewGuid(),
            DeviceCode = $"M03-{label}-{Guid.NewGuid().ToString("N")[..6]}".ToUpperInvariant(),
            DisplayName = $"M03 {label}",
            RegistrationStatus = "APPROVED",
            ApprovedBy = AdminUserId,
            ApprovedAt = DateTime.UtcNow
        };
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        return device.Id;
    }

    /// <summary>Starts a real session through GamingSessionService and returns it with its single issued invoice.</summary>
    public async Task<(Guid SessionId, Guid InvoiceId, decimal Total)> StartSessionAsync(Guid deviceId, int minutes = 60)
    {
        await using var db = CreateContext();
        var dto = await CreateSessionService(db).StartSessionAsync(new GamingCafe.Shared.DTOs.StartSessionRequestDto
        {
            DeviceId = deviceId, CustomerName = "M03 Walk-in", PricingType = "HOURLY", DurationMinutes = minutes, PaymentMethod = "CASH"
        }, AdminUserId);
        var invoice = await db.SessionInvoices.AsNoTracking().SingleAsync(i => i.SessionId == dto.Id);
        return (dto.Id, invoice.Id, invoice.TotalAmount);
    }

    public static IEnumerable<Exception> Chain(Exception? e) { for (; e != null; e = e.InnerException) yield return e; }

    /// <summary>Cross-table financial invariants; returns one line per violation (empty = consistent).</summary>
    public async Task<List<string>> FindFinancialViolationsAsync()
    {
        const string sql = @"
            SELECT 'invoice overpaid: '||i.invoice_number FROM session_invoices i
              WHERE (SELECT coalesce(sum(p.amount),0) FROM session_payments p WHERE p.invoice_id=i.id AND p.payment_status IN ('PAID','REFUNDED')) > i.total_amount
            UNION ALL SELECT 'PAID invoice not fully paid: '||i.invoice_number FROM session_invoices i
              WHERE i.invoice_status='PAID' AND (SELECT coalesce(sum(p.amount),0) FROM session_payments p WHERE p.invoice_id=i.id AND p.payment_status='PAID') <> i.total_amount
            UNION ALL SELECT 'PARTIALLY_PAID invoice not partially paid: '||i.invoice_number FROM session_invoices i
              WHERE i.invoice_status='PARTIALLY_PAID' AND (SELECT coalesce(sum(p.amount),0) FROM session_payments p WHERE p.invoice_id=i.id AND p.payment_status='PAID') NOT BETWEEN 0.01 AND i.total_amount - 0.01
            UNION ALL SELECT 'payment/invoice session mismatch: '||p.id FROM session_payments p JOIN session_invoices i ON i.id=p.invoice_id WHERE i.session_id<>p.session_id
            UNION ALL SELECT 'session total <> sum(invoices): '||s.id FROM gaming_sessions s
              WHERE EXISTS (SELECT 1 FROM session_invoices i WHERE i.session_id=s.id) AND s.total_amount <> (SELECT sum(total_amount) FROM session_invoices i WHERE i.session_id=s.id AND i.invoice_status<>'CANCELLED')
            UNION ALL SELECT 'inclusive invoice arithmetic: '||invoice_number FROM session_invoices i JOIN gaming_sessions s ON s.id=i.session_id
              WHERE s.tax_method_snapshot='INCLUSIVE' AND i.total_amount <> i.subtotal - i.discount_amount
            UNION ALL SELECT 'session PAID with unpaid invoice: '||s.id FROM gaming_sessions s
              WHERE s.payment_status='PAID' AND EXISTS (SELECT 1 FROM session_invoices i WHERE i.session_id=s.id AND i.invoice_status IN ('ISSUED','PARTIALLY_PAID'))
            UNION ALL SELECT 'invoice without session events: '||i.invoice_number FROM session_invoices i
              WHERE NOT EXISTS (SELECT 1 FROM session_events e WHERE e.session_id=i.session_id)
            UNION ALL SELECT 'more than one open session on PC: '||device_id FROM gaming_sessions
              WHERE session_status IN ('CREATED','ACTIVE','PAUSED') GROUP BY device_id HAVING count(*) > 1";
        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();
        await using var r = await new NpgsqlCommand(sql, conn).ExecuteReaderAsync();
        var list = new List<string>();
        while (await r.ReadAsync()) list.Add(r.GetString(0));
        return list;
    }

    /// <summary>Runs <paramref name="count"/> operations released at the same instant; each gets its own DbContext/connection.</summary>
    public static async Task<List<(int Index, T? Result, Exception? Error)>> RunSimultaneouslyAsync<T>(int count, Func<int, Task<T>> operation)
    {
        using var gate = new SemaphoreSlim(0, count);
        var tasks = Enumerable.Range(0, count).Select(i => Task.Run(async () =>
        {
            await gate.WaitAsync();
            try { return (i, (T?)await operation(i), (Exception?)null); }
            catch (Exception ex) { return (i, default(T), (Exception?)ex); }
        })).ToList();
        await Task.Delay(200); // let every worker reach the gate
        gate.Release(count);
        return (await Task.WhenAll(tasks)).ToList();
    }
}

/// <summary>Hosts the real API (Program) against the isolated M03 database only.</summary>
public sealed class M03ApiFactory : WebApplicationFactory<Program>
{
    private readonly M03Database _db;
    public M03ApiFactory(M03Database db) => _db = db;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:DefaultConnection", _db.ConnectionString);
        builder.UseSetting("UseInMemoryDatabase", "false");
        builder.UseSetting("Jwt:SecretKey", "M03-test-only-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
        builder.ConfigureTestServices(services =>
        {
            // Replace every DbContext options registration so nothing can reach a database configured elsewhere.
            services.RemoveAll<DbContextOptions<GamingCafeDbContext>>();
            services.RemoveAll<DbContextOptions>();
            foreach (var d in services.Where(d => d.ServiceType.IsGenericType &&
                         d.ServiceType.GetGenericTypeDefinition().Name.StartsWith("IDbContextOptionsConfiguration", StringComparison.Ordinal) &&
                         d.ServiceType.GenericTypeArguments[0] == typeof(GamingCafeDbContext)).ToList())
                services.Remove(d);
            services.AddDbContext<GamingCafeDbContext>(o => o.UseNpgsql(_db.ConnectionString));
        });
    }

    /// <summary>Throws unless the API's DbContext is connected to the isolated M03 database.</summary>
    public void AssertIsolatedDatabase()
    {
        using var scope = Services.CreateScope();
        var name = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>().Database.GetDbConnection().Database;
        if (!string.Equals(name, _db.DatabaseName, StringComparison.Ordinal) || !name.StartsWith(M03Database.DatabasePrefix, StringComparison.Ordinal))
            throw new InvalidOperationException($"Refusing to run: API is bound to database '{name}', not the isolated M03 database.");
    }
}
