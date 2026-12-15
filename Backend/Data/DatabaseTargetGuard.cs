using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GamingCafe.Api.Data;

internal static partial class DatabaseTargetGuard
{
    // Keep destructive/rehearsal tooling from ever treating the active production database as isolated.
    public const string SourceDatabaseName = "gamingcafe_gcms";

    [GeneratedRegex("^[A-Za-z0-9_]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeDatabaseIdentifierRegex();

    public static void ValidateApplicationConnection(NpgsqlConnectionStringBuilder settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Host) || string.IsNullOrWhiteSpace(settings.Username) ||
            string.IsNullOrWhiteSpace(settings.Database) || settings.Port is < 1 or > 65535)
            throw new InvalidOperationException("ConnectionStrings:DefaultConnection must explicitly specify a PostgreSQL host, database and username, with a valid port.");
        ValidateTargetDatabaseName(settings.Database, allowSourceDatabase: true);
    }

    public static string ValidateTargetDatabaseName(string? databaseName, bool allowSourceDatabase = false)
    {
        if (string.IsNullOrWhiteSpace(databaseName))
            throw new InvalidOperationException("Target database name is missing or empty.");

        var trimmed = databaseName.Trim();
        if (!SafeDatabaseIdentifierRegex().IsMatch(trimmed))
            throw new InvalidOperationException($"Target database name '{trimmed}' contains unsafe characters.");

        if (!allowSourceDatabase && string.Equals(trimmed, SourceDatabaseName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Refusing to target protected source database '{SourceDatabaseName}' for isolated execution.");

        return trimmed;
    }

    public static string BuildIsolatedConnectionString(
        string? baseConnectionString,
        string? expectedDatabaseName,
        bool allowSourceDatabase = false)
    {
        if (string.IsNullOrWhiteSpace(baseConnectionString))
            throw new InvalidOperationException("Base connection string is missing; falling back to application defaults is prohibited.");

        var targetDb = ValidateTargetDatabaseName(expectedDatabaseName, allowSourceDatabase);

        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException("Base connection string is malformed.", ex);
        }

        if (string.IsNullOrWhiteSpace(builder.Host))
            throw new InvalidOperationException("Connection string must specify a database host.");
        if (string.IsNullOrWhiteSpace(builder.Username))
            throw new InvalidOperationException("Connection string must specify a database username.");

        builder.Database = targetDb;

        // Re-parse serialized connection string to verify no key aliasing or builder mismatch occurred.
        var verification = new NpgsqlConnectionStringBuilder(builder.ConnectionString);
        if (!string.Equals(verification.Database, targetDb, StringComparison.Ordinal))
            throw new InvalidOperationException($"Connection string database mismatch: expected '{targetDb}', got '{verification.Database}'.");

        return builder.ConnectionString;
    }

    public static string ResolveMigrationsConnection(
        string? envConnectionString,
        string? expectedDatabaseName = null,
        bool hasExpectedDatabaseEnvVar = false,
        bool allowSourceDatabase = false)
    {
        if (string.IsNullOrWhiteSpace(envConnectionString))
            throw new InvalidOperationException("GAMINGCAFE_MIGRATIONS_CONNECTION must be set explicitly before invoking EF Core design-time tooling.");

        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(envConnectionString);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException("GAMINGCAFE_MIGRATIONS_CONNECTION is malformed.", ex);
        }

        if (string.IsNullOrWhiteSpace(builder.Host))
            throw new InvalidOperationException("GAMINGCAFE_MIGRATIONS_CONNECTION must specify a database host.");
        if (string.IsNullOrWhiteSpace(builder.Username))
            throw new InvalidOperationException("GAMINGCAFE_MIGRATIONS_CONNECTION must specify a database username.");
        if (builder.Port is < 1 or > 65535)
            throw new InvalidOperationException("GAMINGCAFE_MIGRATIONS_CONNECTION must specify a valid port (1-65535).");

        var actualDb = ValidateTargetDatabaseName(builder.Database, allowSourceDatabase);

        if (hasExpectedDatabaseEnvVar || expectedDatabaseName is not null)
        {
            var expectedDb = ValidateTargetDatabaseName(expectedDatabaseName, allowSourceDatabase);
            if (!string.Equals(actualDb, expectedDb, StringComparison.Ordinal))
                throw new InvalidOperationException($"EF Core migration target mismatch: expected '{expectedDb}', got '{actualDb}'.");
        }

        return builder.ConnectionString;
    }

    public static string ValidateIsolatedTestConnection(
        string? testConnectionString,
        string? expectedDatabaseName = null,
        bool hasExpectedDatabaseEnvVar = false)
    {
        if (string.IsNullOrWhiteSpace(testConnectionString))
            throw new InvalidOperationException(
                "Explicit isolated test database connection (ConnectionStrings__DefaultConnection) is required; silent fallback to application User Secrets is blocked.");

        var validated = ResolveMigrationsConnection(
            testConnectionString,
            expectedDatabaseName,
            hasExpectedDatabaseEnvVar,
            allowSourceDatabase: false);

        return validated;
    }

    public static async Task AssertConnectedDatabaseAsync(
        DbContext db,
        string expectedDatabaseName,
        string? expectedHost = null,
        int? expectedPort = null,
        string? expectedUsername = null,
        CancellationToken ct = default)
    {
        var targetDb = ValidateTargetDatabaseName(expectedDatabaseName, allowSourceDatabase: true);
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT current_database(), current_user, COALESCE(inet_server_port(), 5432);";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            throw new InvalidOperationException("Failed to verify PostgreSQL current_database().");

        var actualDb = reader.GetString(0);
        var actualUser = reader.GetString(1);
        var actualPort = reader.GetInt32(2);

        if (!string.Equals(actualDb, targetDb, StringComparison.Ordinal))
            throw new InvalidOperationException($"Connected PostgreSQL database '{actualDb}' does not match expected target '{targetDb}'.");

        if (!string.IsNullOrWhiteSpace(expectedUsername) &&
            !string.Equals(actualUser, expectedUsername.Trim(), StringComparison.Ordinal))
            throw new InvalidOperationException($"Connected PostgreSQL user '{actualUser}' does not match expected '{expectedUsername}'.");

        if (expectedPort.HasValue && actualPort != expectedPort.Value)
            throw new InvalidOperationException($"Connected PostgreSQL port '{actualPort}' does not match expected '{expectedPort.Value}'.");

        if (!string.IsNullOrWhiteSpace(expectedHost))
        {
            var csb = new NpgsqlConnectionStringBuilder(conn.ConnectionString);
            if (!string.Equals(csb.Host, expectedHost.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Connected PostgreSQL host '{csb.Host}' does not match expected '{expectedHost}'.");
        }
    }

    public static string RedactConnectionString(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return "<empty>";
        try
        {
            var csb = new DbConnectionStringBuilder { ConnectionString = connectionString };
            foreach (var key in new[] { "Password", "Pwd", "SSL Password", "Passfile" })
            {
                if (csb.ContainsKey(key))
                    csb[key] = "***";
            }
            return csb.ConnectionString;
        }
        catch
        {
            return "<malformed-connection-string>";
        }
    }
}
