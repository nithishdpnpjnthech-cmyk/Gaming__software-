using Npgsql;

namespace GamingCafe.IntegrationTests;

public sealed class BranchFoundationFactAttribute : FactAttribute
{
    public BranchFoundationFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(BranchFoundationMigrationTests.ConnectionVariable)))
            Skip = "Set GCMS_BRANCH_STAGE1_TEST_CONNECTION to a dedicated loopback scratch database.";
    }
}

[Collection("Branch and station migrations")]
public sealed class BranchFoundationMigrationTests
{
    public const string ConnectionVariable = "GCMS_BRANCH_STAGE1_TEST_CONNECTION";

    private static readonly string[] BranchTables =
        ["devices", "customers", "gaming_sessions", "session_rates", "session_packages"];

    [BranchFoundationFact]
    public async Task UpAndDown_PreserveRowsDeviceLinksAndMoney_AndLegacyInsertsGetDefaultBranch()
    {
        var config = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ConnectionVariable)!);
        Assert.True(config.Host is "127.0.0.1" or "localhost");
        Assert.StartsWith("gcms_branch_stage1_test_", config.Database, StringComparison.Ordinal);
        config.Pooling = false;
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync();

        var schema = $"branch_test_{Guid.NewGuid():N}";
        await ExecuteAsync(db, $"CREATE SCHEMA {schema}; SET search_path TO {schema}, public;");
        try
        {
            await ApplyAsync(db, "01_schema.sql");
            await ApplyAsync(db, "04_business_session_schema.sql");
            await ApplyAsync(db, "branch_foundation.sql");
            var before = await SnapshotAsync(db);

            await ApplyAsync(db, "06_branch_foundation.sql");
            Assert.Equal(before, await SnapshotAsync(db));
            Assert.Equal(1L, await ScalarAsync(db, """
                SELECT count(*) FROM branches
                WHERE code = 'DEFAULT' AND time_zone = 'Asia/Kolkata'
                  AND tax_percent = 18.00 AND tax_inclusive AND is_active
                """));
            foreach (var table in BranchTables)
            {
                Assert.Equal(0L, await ScalarAsync(db, $"""
                    SELECT count(*) FROM {table} AS row
                    LEFT JOIN branches AS branch ON row.branch_id = branch.id
                    WHERE branch.code IS DISTINCT FROM 'DEFAULT'
                    """));
            }

            await ExecuteAsync(db, """
                INSERT INTO devices (device_code, display_name)
                VALUES ('LEGACY-INSERT', 'Legacy agent enrollment')
                """);
            Assert.Equal(1L, await ScalarAsync(db, """
                SELECT count(*) FROM devices AS d JOIN branches AS b ON b.id = d.branch_id
                WHERE d.device_code = 'LEGACY-INSERT' AND b.code = 'DEFAULT'
                """));
            var wrongBranch = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(db, """
                UPDATE devices SET branch_id = gen_random_uuid() WHERE device_code = 'LEGACY-INSERT'
                """));
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, wrongBranch.SqlState);
            await ExecuteAsync(db, "DELETE FROM devices WHERE device_code = 'LEGACY-INSERT'");

            await ApplyAsync(db, "06_branch_foundation_rollback.sql");
            Assert.Equal(before, await SnapshotAsync(db));
            Assert.Equal(0L, await ScalarAsync(db, """
                SELECT count(*) FROM information_schema.columns
                WHERE table_schema = current_schema() AND (column_name = 'branch_id' OR table_name = 'branches')
                """));
        }
        finally
        {
            await ExecuteAsync(db, $"ROLLBACK; SET search_path TO public; DROP SCHEMA {schema} CASCADE;");
        }
    }

    private static async Task<string[]> SnapshotAsync(NpgsqlConnection db)
    {
        var result = new List<string>();
        foreach (var table in BranchTables.Concat(["session_invoices", "session_payments"]))
        {
            var digest = await ScalarAsync(db, $"""
                SELECT md5(coalesce(string_agg((to_jsonb(row) - 'branch_id')::text, ',' ORDER BY row.id), ''))
                FROM {table} AS row
                """);
            result.Add(Assert.IsType<string>(digest));
        }
        return result.ToArray();
    }

    private static async Task ApplyAsync(NpgsqlConnection db, string file)
        => await ExecuteAsync(db, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "BranchFoundation", file)));

    private static async Task ExecuteAsync(NpgsqlConnection db, string sql)
    {
        await using var command = new NpgsqlCommand(sql, db);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection db, string sql)
    {
        await using var command = new NpgsqlCommand(sql, db);
        return await command.ExecuteScalarAsync();
    }
}
