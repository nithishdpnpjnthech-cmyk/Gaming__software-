using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Models;
using GamingCafe.Api.Data.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Moq;
using Npgsql;

namespace GamingCafe.IntegrationTests;

[Collection("Branch and station migrations")]
public sealed class StationMigrationTests : IAsyncLifetime
{
    private const string Standard = "10000000-0000-0000-0000-000000000001";
    private const string Retired = "10000000-0000-0000-0000-000000000002";
    private const string Paused = "10000000-0000-0000-0000-000000000004";
    private const string Idle = "10000000-0000-0000-0000-000000000005";
    private const string Rejected = "10000000-0000-0000-0000-000000000006";
    private const string OtherBranch = "8d96b9bb-59c0-4ec9-8516-8fd899b79f32";
    private const string DefaultBranch = "8d96b9bb-59c0-4ec9-8516-8fd899b79f31";
    private const string Admin = "40000000-0000-0000-0000-000000000001";
    private readonly string _schema = $"station_test_{Guid.NewGuid():N}";
    private NpgsqlConnection _db = null!;
    private string _scratchConnectionString = null!;

    public async Task InitializeAsync()
    {
        var config = new NpgsqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(BranchFoundationMigrationTests.ConnectionVariable)!);
        Assert.True(config.Host is "127.0.0.1" or "localhost");
        Assert.StartsWith("gcms_branch_stage1_test_", config.Database, StringComparison.Ordinal);
        config.Pooling = false;
        config.SearchPath = _schema;
        _scratchConnectionString = config.ConnectionString;
        _db = new NpgsqlConnection(_scratchConnectionString);
        await _db.OpenAsync();
        await ExecuteAsync(_db, $"CREATE SCHEMA {_schema};");
        foreach (var file in new[] { "01_schema.sql", "04_business_session_schema.sql", "branch_foundation.sql",
                                     "05_command_types_patch.sql", "06_branch_foundation.sql", "stations.sql",
                                     "07_invoice_tax_snapshot.sql", "08_notification_outbox_and_maintenance.sql",
                                     "09_enrollment_revision.sql" })
        {
            await ApplyAsync(file);
        }
        // Controller integration cases use the current model, including K01 fields.
        // Apply the actual migration SQL to this disposable scratch schema.
        foreach (var operation in new K01LayoutsAndTelemetry().UpOperations.OfType<SqlOperation>())
            await ExecuteAsync(_db, operation.Sql);
        await ExecuteAsync(_db, PostgreSqlMigrationSql.Load("GamingCafe.Api.Database.Migrations.16_auth_refresh_and_branch_scope.sql"));
        await ExecuteAsync(_db, """
            ALTER TABLE users ADD COLUMN IF NOT EXISTS security_revision bigint NOT NULL DEFAULT 1;
            INSERT INTO roles (id, code, name, is_system_role)
            VALUES (gen_random_uuid(), 'ADMIN', 'ADMIN', true),
                   (gen_random_uuid(), 'STAFF', 'STAFF', true)
            ON CONFLICT (code) DO NOTHING;
            """);
    }

    public async Task DisposeAsync()
    {
        if (_db is null) return;
        if (_db.State == System.Data.ConnectionState.Open)
            await ExecuteAsync(_db, $"ROLLBACK; DROP SCHEMA {_schema} CASCADE;");
        await _db.DisposeAsync();
    }

    [BranchFoundationFact]
    public async Task UpAndDown_PreserveSessionsAndBackfillOnlyApprovedDeviceLinks()
    {
        var snapshot = await SessionSnapshotAsync();
        await ApplyAsync("07_stations.sql");
        Assert.Equal(snapshot, await SessionSnapshotAsync());
        Assert.Equal(5L, await ScalarAsync(_db, "SELECT count(*) FROM stations WHERE station_type = 'PC_STANDARD' AND needs_type_review"));
        Assert.Equal(3L, await ScalarAsync(_db, "SELECT count(*) FROM stations WHERE device_id IS NOT NULL"));
        Assert.Equal(4L, await ScalarAsync(_db, "SELECT count(*) FROM gaming_sessions WHERE station_id = device_id"));
        Assert.Equal(
            $"PC-STANDARD-01~{Guid.Parse(Standard):N}",
            await ScalarAsync(_db, $"SELECT code FROM stations WHERE id = '{Standard}'"));
        Assert.Equal(
            $"PC-STANDARD-01~{Guid.Parse(Paused):N}",
            await ScalarAsync(_db, $"SELECT code FROM stations WHERE id = '{Paused}'"));
        Assert.Equal(2L, await ScalarAsync(_db, $"SELECT count(*) FROM stations WHERE id IN ('{Retired}', '{Rejected}') AND device_id IS NULL"));
        await ApplyAsync("07_stations_rollback.sql");
        Assert.Equal(snapshot, await SessionSnapshotAsync());
        Assert.Equal(true, await ScalarAsync(_db, $"SELECT to_regclass('{_schema}.stations') IS NULL"));
        Assert.Equal(0L, await ScalarAsync(_db, """
            SELECT count(*) FROM information_schema.columns
            WHERE table_schema = current_schema() AND table_name = 'gaming_sessions' AND column_name = 'station_id'
            """));
    }

    [BranchFoundationFact]
    public async Task DatabaseConstraints_RejectDuplicateAndCrossBranchLinks_AndGuardDowngrade()
    {
        await ApplyAsync("07_stations.sql");
        var duplicate = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(_db, $"""
            INSERT INTO stations (branch_id, code, display_name, station_type, device_id)
            VALUES ('{DefaultBranch}', 'DUPLICATE', 'Duplicate', 'PC_STANDARD', '{Idle}')
            """));
        Assert.Equal("uq_stations_device", duplicate.ConstraintName);

        await ExecuteAsync(_db, $"""
            INSERT INTO branches (id, code, name, time_zone, tax_percent, tax_inclusive)
            VALUES ('{OtherBranch}', 'TEST', 'Other branch', 'Asia/Kolkata', 18, true)
            """);
        await ExecuteAsync(_db, $"UPDATE stations SET device_id = NULL WHERE id = '{Idle}'");
        var crossBranch = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(_db, $"""
            INSERT INTO stations (branch_id, code, display_name, station_type, device_id)
            VALUES ('{OtherBranch}', 'CROSS-BRANCH', 'Cross branch', 'PC_STANDARD', '{Idle}')
            """));
        Assert.Equal("fk_stations_device_branch", crossBranch.ConstraintName);

        await ExecuteAsync(_db, $"UPDATE stations SET needs_type_review = false WHERE id = '{Idle}'");
        var guard = await Assert.ThrowsAsync<PostgresException>(() => ApplyAsync("07_stations_rollback.sql"));
        Assert.Contains("would discard station changes", guard.MessageText);
        await ExecuteAsync(_db, "ROLLBACK;");
        Assert.Equal(false, await ScalarAsync(_db, "SELECT to_regclass('stations') IS NULL"));
    }

    [BranchFoundationFact]
    public async Task StationIndex_RejectsConcurrentStartsWithDifferentDevices()
    {
        await ApplyAsync("07_stations.sql");
        await ExecuteAsync(_db, $"""
            UPDATE gaming_sessions SET station_id = '{Idle}' WHERE device_id IN ('{Retired}', '{Rejected}')
            """);
        await using var first = new NpgsqlConnection(_scratchConnectionString);
        await using var second = new NpgsqlConnection(_scratchConnectionString);
        await first.OpenAsync();
        await second.OpenAsync();
        await ExecuteAsync(first, $"BEGIN; UPDATE gaming_sessions SET session_status = 'ACTIVE' WHERE device_id = '{Retired}'");
        var contender = ExecuteAsync(second, $"UPDATE gaming_sessions SET session_status = 'PAUSED' WHERE device_id = '{Rejected}'");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!Equals(true, await ScalarAsync(_db,
                       $"SELECT wait_event_type = 'Lock' FROM pg_stat_activity WHERE pid = {second.ProcessID}")))
                await Task.Delay(20, timeout.Token);
        }
        finally
        {
            await ExecuteAsync(first, "COMMIT;");
        }
        var conflict = await Assert.ThrowsAsync<PostgresException>(() => contender);
        Assert.Equal("uq_single_active_session_per_station", conflict.ConstraintName);
        Assert.Equal(1L, await ScalarAsync(_db, $"""
            SELECT count(*) FROM gaming_sessions WHERE station_id = '{Idle}' AND session_status IN ('ACTIVE', 'PAUSED')
            """));
    }

    [BranchFoundationFact]
    public async Task RejectAndRevoke_RollBackDeviceAndStationWhenCredentialWriteFails()
    {
        await ApplyAsync("07_stations.sql");
        var pending = Guid.NewGuid();
        await ExecuteAsync(_db, $"""
            INSERT INTO users (id, username, password_hash) VALUES ('{Admin}', 'enrollment-test-admin', 'unused');
            INSERT INTO user_roles (user_id, role_id) SELECT '{Admin}', id FROM roles WHERE code = 'ADMIN';
            INSERT INTO devices (id, device_code, display_name, registration_status)
            VALUES ('{pending}', 'PENDING-REVIEW', 'Pending review', 'PENDING');
            INSERT INTO device_credentials
                (device_id, certificate_thumbprint, certificate_serial_number, certificate_subject, credential_status)
            VALUES ('{Idle}', repeat('A', 64), 'test', 'CN=test', 'ACTIVE'),
                   ('{pending}', repeat('B', 64), 'pending-test', 'CN=pending-test', 'PENDING');
            ALTER TABLE device_credentials ADD CONSTRAINT test_reject_credential_update
                CHECK (device_id NOT IN ('{Idle}', '{pending}') OR credential_status <> 'REVOKED');
            """);
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseSetting("ConnectionStrings:DefaultConnection", _scratchConnectionString);
            host.UseSetting("Jwt:SecretKey", "StationStageTwoIntegrationTestsOnly_ChangeBeforeDeployment");
            host.ConfigureServices(services => services.RemoveAll<IHostedService>());
        });
        using var client = factory.CreateClient();
        var tokens = factory.Services.GetRequiredService<IJwtTokenService>();
        var admin = new User { Id = Guid.Parse(Admin), Username = "enrollment-test-admin" };
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", tokens.GenerateUserToken(admin, ["ADMIN"], []));

        foreach (var (device, action, registration, credential) in new[]
        {
            (pending.ToString(), "reject", "PENDING", "PENDING"),
            (Idle, "revoke", "APPROVED", "ACTIVE")
        })
        {
            using var response = await client.PostAsync($"/api/devices/approvals/{device}/{action}", null);
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Equal(registration, await ScalarAsync(_db, $"SELECT registration_status FROM devices WHERE id = '{device}'"));
            Assert.Equal(credential, await ScalarAsync(_db, $"SELECT credential_status FROM device_credentials WHERE device_id = '{device}'"));
            Assert.Equal(Guid.Parse(Idle), await ScalarAsync(_db, $"SELECT device_id FROM stations WHERE id = '{Idle}'"));
            Assert.Equal(0L, await ScalarAsync(_db, $"SELECT count(*) FROM audit_logs WHERE target_id = '{device}'"));
        }
    }

    [BranchFoundationFact]
    public Task Approve_RollsBackAndDoesNotNotifyWhenAuditWriteFails()
        => AssertReviewRollsBackAsync("approve", "audit_logs", "target_id");

    [BranchFoundationFact]
    public Task Reject_RollsBackAndDoesNotNotifyWhenAuditWriteFails()
        => AssertReviewRollsBackAsync("reject", "audit_logs", "target_id");

    [BranchFoundationFact]
    public Task Approve_RollsBackAndDoesNotNotifyWhenSecurityEventWriteFails()
        => AssertReviewRollsBackAsync("approve", "security_events", "device_id");

    private async Task AssertReviewRollsBackAsync(string action, string failingTable, string targetColumn)
    {
        await ApplyAsync("07_stations.sql");
        var pending = Guid.NewGuid();
        await ExecuteAsync(_db, $"""
            INSERT INTO users (id, username, password_hash) VALUES ('{Admin}', 'atomic-review-admin', 'unused');
            INSERT INTO user_roles (user_id, role_id) SELECT '{Admin}', id FROM roles WHERE code = 'ADMIN';
            INSERT INTO devices (id, device_code, display_name, registration_status)
            VALUES ('{pending}', 'ATOMIC-REVIEW', 'Atomic review', 'PENDING');
            INSERT INTO device_credentials (device_id, certificate_thumbprint, credential_status)
            VALUES ('{pending}', repeat('C', 64), 'PENDING');
            ALTER TABLE {failingTable} ADD CONSTRAINT test_review_required_record_write
                CHECK ({targetColumn} <> '{pending}');
            """);

        var hub = new Mock<IHubContext<AgentHub>>();
        var hubClients = new Mock<IHubClients>();
        var dashboard = new Mock<IClientProxy>();
        dashboard.Setup(client => client.SendCoreAsync("DeviceEnrollmentChanged", It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        hubClients.Setup(clients => clients.Group("AdminDashboard")).Returns(dashboard.Object);
        hub.SetupGet(context => context.Clients).Returns(hubClients.Object);
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseSetting("ConnectionStrings:DefaultConnection", _scratchConnectionString);
            host.UseSetting("Jwt:SecretKey", "StationStageTwoIntegrationTestsOnly_ChangeBeforeDeployment");
            host.ConfigureServices(services =>
            {
                services.RemoveAll<IHostedService>();
                services.RemoveAll<IHubContext<AgentHub>>();
                services.AddSingleton(hub.Object);
            });
        });
        using var client = factory.CreateClient();
        var tokens = factory.Services.GetRequiredService<IJwtTokenService>();
        var admin = new User { Id = Guid.Parse(Admin), Username = "atomic-review-admin" };
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", tokens.GenerateUserToken(admin, ["ADMIN"], []));

        using var response = await client.PostAsync($"/api/devices/approvals/{pending}/{action}", null);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        using var problem = await response.Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Contains("device review and its audit records could not be saved", problem!.RootElement.GetProperty("message").GetString());
        Assert.NotEqual(Guid.Empty, problem.RootElement.GetProperty("correlationId").GetGuid());

        Assert.Equal("PENDING", await ScalarAsync(_db, $"SELECT registration_status FROM devices WHERE id = '{pending}' AND approved_by IS NULL AND approved_at IS NULL"));
        Assert.Equal("PENDING", await ScalarAsync(_db, $"SELECT credential_status FROM device_credentials WHERE device_id = '{pending}' AND issued_at IS NULL AND expires_at IS NULL AND revoked_at IS NULL"));
        Assert.Equal(0L, await ScalarAsync(_db, $"SELECT count(*) FROM stations WHERE id = '{pending}' OR device_id = '{pending}'"));
        Assert.Equal(0L, await ScalarAsync(_db, $"SELECT count(*) FROM audit_logs WHERE target_id = '{pending}'"));
        Assert.Equal(0L, await ScalarAsync(_db, $"SELECT count(*) FROM security_events WHERE device_id = '{pending}'"));
        dashboard.Verify(client => client.SendCoreAsync("DeviceEnrollmentChanged", It.IsAny<object?[]>(), It.IsAny<CancellationToken>()),
            Times.Never);

        await ExecuteAsync(_db, $"ALTER TABLE {failingTable} DROP CONSTRAINT test_review_required_record_write;");
        using var retry = await client.PostAsync($"/api/devices/approvals/{pending}/{action}", null);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        dashboard.Verify(client => client.SendCoreAsync("DeviceEnrollmentChanged", It.IsAny<object?[]>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [BranchFoundationFact]
    public async Task LegacyAndStationStart_UseSameRoute_AndAdminCanReviewAndAssign()
    {
        await ApplyAsync("07_stations.sql");

        // The route uses the current model against this legacy adoption fixture.
        // Apply the remaining schema only here so the legacy migration cases keep their original baseline.
        Migration[] currentSchema =
        [
            new PricingSnapshotAndQuotes(),
            new BusinessModulesAndArenaActions(),
            new CommandLifecycle(),
            new CommandObservation(),
            new SessionRevision(),
            new DeviceSessionRevision(),
            new SessionTransferEvent(),
            new SessionOperationIdempotency(),
            new DurableSessionCompletionLock(),
            new GamingCafe.Api.Data.Migrations.SessionInvoiceFinalization(),
            new AuthRefreshAndBranchScope(),
            new SessionEventTypesUnion(),
            new BranchScopeBusinessModules(),
            new SessionFinalInvoices(),
            new ApprovedGameLaunchCatalog(),
            new GameCatalogArtwork(),
            new UserNotificationsAndCustomerWallets(),
            new HumanSecurityRevision()
        ];
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(_db).Options;
        await using var schemaContext = new GamingCafeDbContext(options);
        var generator = schemaContext.GetService<IMigrationsSqlGenerator>();
        foreach (var migration in currentSchema)
        {
            migration.ActiveProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";
            foreach (var command in generator.Generate(migration.UpOperations, migration.TargetModel))
                await ExecuteAsync(_db, command.CommandText);
        }
        await ExecuteAsync(_db, $"""
            INSERT INTO users (id, username, password_hash) VALUES ('{Admin}', 'station-test-admin', 'unused');
            INSERT INTO user_roles (user_id, role_id) SELECT '{Admin}', id FROM roles WHERE code = 'ADMIN';
            INSERT INTO system_settings (setting_key, setting_value) VALUES ('billing.tax_percent', '18'), ('billing.tax_method', '"INCLUSIVE"');
            """);
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseSetting("ConnectionStrings:DefaultConnection", _scratchConnectionString);
            host.UseSetting("Jwt:SecretKey", "StationStageTwoIntegrationTestsOnly_ChangeBeforeDeployment");
            host.ConfigureServices(services => services.RemoveAll<IHostedService>());
        });
        using var client = factory.CreateClient();
        var tokens = factory.Services.GetRequiredService<IJwtTokenService>();
        var adminId = Guid.Parse(Admin);
        var user = await schemaContext.Users.AsNoTracking().SingleAsync(row => row.Id == adminId);
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", tokens.GenerateUserToken(user, ["ADMIN"], []));

        foreach (var (deviceId, expected) in new[]
        {
            (Standard, HttpStatusCode.Conflict), (Paused, HttpStatusCode.Conflict),
            (Retired, HttpStatusCode.BadRequest), (Rejected, HttpStatusCode.BadRequest)
        })
        {
            using var denied = await client.PostAsJsonAsync("/api/sessions/start",
                new { deviceId, customerName = "Guest", durationMinutes = 30 });
            Assert.Equal(expected, denied.StatusCode);
        }

        using var legacy = await client.PostAsJsonAsync("/api/sessions/start",
            new { deviceId = Idle, customerName = "Guest", durationMinutes = 30 });
        Assert.Equal(HttpStatusCode.OK, legacy.StatusCode);
        using var body = await legacy.Content.ReadFromJsonAsync<JsonDocument>();
        var sessionId = body!.RootElement.GetProperty("id").GetGuid();
        Assert.Equal(Guid.Parse(Idle), await ScalarAsync(_db, $"SELECT station_id FROM gaming_sessions WHERE id = '{sessionId}'"));

        using var occupied = await client.PutAsJsonAsync($"/api/stations/{Idle}/device", new { deviceId = (Guid?)null });
        Assert.Equal(HttpStatusCode.Conflict, occupied.StatusCode);
        using var ended = await client.PostAsync($"/api/sessions/{sessionId}/end", null);
        Assert.Equal(HttpStatusCode.OK, ended.StatusCode);
        using var stationStart = await client.PostAsJsonAsync("/api/sessions/start",
            new { stationId = Idle, customerName = "Guest", durationMinutes = 30 });
        Assert.Equal(HttpStatusCode.OK, stationStart.StatusCode);

        using var review = await client.PatchAsJsonAsync($"/api/stations/{Idle}/type", new { stationType = "VIP" });
        Assert.True(review.IsSuccessStatusCode, await review.Content.ReadAsStringAsync());
        Assert.Equal(1L, await ScalarAsync(_db, $"""
            SELECT count(*) FROM audit_logs WHERE target_id = '{Idle}' AND action = 'STATION_TYPE_REVIEWED'
                AND details->'before'->>'StationType' = 'PC_STANDARD'
                AND details->'after'->>'StationType' = 'VIP'
            """));

        using var consoleReview = await client.PatchAsJsonAsync($"/api/stations/{Idle}/type", new { stationType = "PS5" });
        Assert.Equal(HttpStatusCode.BadRequest, consoleReview.StatusCode);
        Assert.Equal("VIP", await ScalarAsync(_db, $"SELECT station_type FROM stations WHERE id = '{Idle}'"));

        await ExecuteAsync(_db, $"UPDATE devices SET registration_status = 'REVOKED' WHERE id = '{Idle}'");
        Assert.Equal(1L, await ScalarAsync(_db, $"SELECT count(*) FROM stations WHERE id = '{Idle}' AND device_id IS NULL"));
        Assert.Equal(2L, await ScalarAsync(_db, $"SELECT count(*) FROM gaming_sessions WHERE device_id = '{Idle}' AND station_id = '{Idle}'"));

        const string newlyApproved = "10000000-0000-0000-0000-000000000003";
        await ExecuteAsync(_db, $"UPDATE devices SET registration_status = 'APPROVED' WHERE id = '{newlyApproved}'");
        Assert.Equal(1L, await ScalarAsync(_db, $"SELECT count(*) FROM stations WHERE device_id = '{newlyApproved}' AND needs_type_review"));
        using var unlink = await client.PutAsJsonAsync($"/api/stations/{newlyApproved}/device", new { deviceId = (Guid?)null });
        Assert.Equal(HttpStatusCode.OK, unlink.StatusCode);

        using var created = await client.PostAsJsonAsync("/api/stations",
            new { branchId = DefaultBranch, code = "spare station", displayName = "Spare station" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var stationBody = await created.Content.ReadFromJsonAsync<JsonDocument>();
        var spareStationId = stationBody!.RootElement.GetProperty("id").GetGuid();
        using var assignment = await client.PutAsJsonAsync($"/api/stations/{spareStationId}/device", new { deviceId = newlyApproved });
        Assert.Equal(HttpStatusCode.OK, assignment.StatusCode);
        var starts = await Task.WhenAll(
            client.PostAsJsonAsync("/api/sessions/start",
                new { deviceId = newlyApproved, customerName = "Guest", durationMinutes = 30 }),
            client.PostAsJsonAsync("/api/sessions/start",
                new { stationId = spareStationId, customerName = "Guest", durationMinutes = 30 }));
        using var firstStart = starts[0];
        using var secondStart = starts[1];
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict },
            starts.Select(response => response.StatusCode).OrderBy(status => status));
        Assert.Equal(1L, await ScalarAsync(_db, $"""
            SELECT count(*) FROM gaming_sessions WHERE station_id = '{spareStationId}' AND device_id = '{newlyApproved}'
            """));

        var staffId = Guid.NewGuid();
        await ExecuteAsync(_db, $"""
            INSERT INTO users (id, username, password_hash) VALUES ('{staffId}', 'station-test-staff', 'unused');
            INSERT INTO user_roles (user_id, role_id) SELECT '{staffId}', id FROM roles WHERE code = 'STAFF';
            """);
        var staffUser = await schemaContext.Users.AsNoTracking().SingleAsync(row => row.Id == staffId);
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", tokens.GenerateUserToken(staffUser, ["STAFF"], []));
        using var list = await client.GetAsync("/api/stations");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var deniedReview = await client.PatchAsJsonAsync($"/api/stations/{Idle}/type", new { stationType = "XBOX" });
        Assert.Equal(HttpStatusCode.Forbidden, deniedReview.StatusCode);
    }

    private Task<object?> SessionSnapshotAsync() => ScalarAsync(_db, """
        SELECT md5(string_agg((to_jsonb(s) - 'station_id')::text, ',' ORDER BY s.id))
        FROM gaming_sessions AS s
        """);

    private async Task ApplyAsync(string file)
        => await ExecuteAsync(_db, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "BranchFoundation", file)));

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }
}
