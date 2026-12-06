using GamingCafe.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace GamingCafe.IntegrationTests;

[Collection("Branch and station migrations")]
public sealed class PackagedMigrationTests
{
    private const string Initial = "20261202120000_InitialPostgreSqlSchema";
    private const string Branch = "20261203120000_BranchFoundation";
    private const string Station = "20261203121000_StationFoundation";
    private const string Revision = "20261203122000_EnrollmentRevision";
    private const string K01 = "20261203170000_K01LayoutsAndTelemetry";
    private const string BusinessModules = "20261203202951_BusinessModulesAndArenaActions";
    private const string CommandLifecycle = "20261204190000_CommandLifecycle";
    private const string CommandObservation = "20261204200000_CommandObservation";
    private const string SessionRevision = "20261206160000_SessionRevision";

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
        Assert.Equal(new[] { Initial, Branch, Station, Revision, K01, BusinessModules, CommandLifecycle, CommandObservation, SessionRevision }, await db.Database.GetAppliedMigrationsAsync());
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
        Assert.Equal(new[] { Initial, Branch }, await db.Database.GetAppliedMigrationsAsync());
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

        Assert.Equal(new[] { Initial, Branch, Station, Revision, K01, BusinessModules, CommandLifecycle, CommandObservation, SessionRevision }, await db.Database.GetAppliedMigrationsAsync());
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
