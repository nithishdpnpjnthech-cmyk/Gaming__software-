using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Xunit;

namespace GamingCafe.IntegrationTests.M03;

/// <summary>
/// Pins the least-privilege runtime role contract. It runs the SAME SQL the installer uses
/// (Scripts/Database/Scripts/maintenance/grant_application_role.sql, copied next to the test assembly) against the
/// disposable M03 database, then connects as the role it created and proves what that role can and cannot do.
///
/// The role is a unique throwaway (gcms_m03_app_*), never a real "gcms_app", and is dropped in a finally block.
/// </summary>
[Collection(M03Collection.Name)]
public sealed class M03LeastPrivilegeRoleTests(M03Database database)
{
    private static string GrantSql => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "grant_application_role.sql"));

    private static async Task ExecAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Runs the shared grant SQL as the owner, exactly as Grant-ApplicationRole.ps1 does (variable first, script second).</summary>
    private static async Task RunGrantAsync(NpgsqlConnection owner, string role)
    {
        await using (var set = new NpgsqlCommand("SELECT set_config('gcms.app_role', @role, false)", owner))
        {
            set.Parameters.AddWithValue("role", role);
            await set.ExecuteNonQueryAsync();
        }
        await ExecAsync(owner, GrantSql);
    }

    private static async Task AssertDeniedAsync(NpgsqlConnection app, string sql)
    {
        var failure = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(app, sql));
        failure.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege, because: $"the application role must not be able to run: {sql}");
    }

    [M03Fact]
    public async Task GrantScript_CreatesALimitedRole_ThatDoesDml_NotDdl_AndNeedsNoRegrantAfterLaterMigrations()
    {
        var role = $"gcms_m03_app_{Guid.NewGuid():N}"[..30];
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(18));
        var ownerBuilder = new NpgsqlConnectionStringBuilder(database.ConnectionString) { Pooling = false };
        var appBuilder = new NpgsqlConnectionStringBuilder(database.ConnectionString)
        {
            Username = role,
            Password = password,
            Pooling = false,
            ApplicationName = "gcms-m03-role-test"
        };

        await using var owner = new NpgsqlConnection(ownerBuilder.ConnectionString);
        await owner.OpenAsync();
        try
        {
            // 1. The script creates the role when it is missing, and the role is not privileged.
            await RunGrantAsync(owner, role);
            await ExecAsync(owner, $"ALTER ROLE \"{role}\" PASSWORD '{password}'");

            await using (var attributes = new NpgsqlCommand(
                "SELECT rolsuper, rolcreatedb, rolcreaterole, rolreplication, rolbypassrls, rolcanlogin FROM pg_roles WHERE rolname = @role", owner))
            {
                attributes.Parameters.AddWithValue("role", role);
                await using var reader = await attributes.ExecuteReaderAsync();
                (await reader.ReadAsync()).Should().BeTrue("the grant script must create a missing role");
                reader.GetBoolean(0).Should().BeFalse("superuser");
                reader.GetBoolean(1).Should().BeFalse("createdb");
                reader.GetBoolean(2).Should().BeFalse("createrole");
                reader.GetBoolean(3).Should().BeFalse("replication");
                reader.GetBoolean(4).Should().BeFalse("bypassrls");
                reader.GetBoolean(5).Should().BeTrue("the application must be able to log in");
            }

            await using var app = new NpgsqlConnection(appBuilder.ConnectionString);
            await app.OpenAsync();
            (await ScalarAsync<string>(app, "SELECT current_user")).Should().Be(role);
            (await ScalarAsync<string>(app, "SELECT current_setting('is_superuser')")).Should().Be("off");

            // 2. Declared privileges: full DML on every table, usage on every sequence, nothing more.
            var tableCount = await ScalarAsync<long>(app, "SELECT count(*) FROM pg_class WHERE relnamespace = 'public'::regnamespace AND relkind IN ('r','p')");
            tableCount.Should().BeGreaterThan(50, "the check must not pass vacuously on an empty schema");

            var missingDml = await ScalarAsync<string>(app, """
                SELECT coalesce(string_agg(c.relname, ', ' ORDER BY c.relname), '')
                FROM pg_class c
                WHERE c.relnamespace = 'public'::regnamespace AND c.relkind IN ('r','p') AND c.relname <> '__EFMigrationsHistory'
                  AND NOT (has_table_privilege(current_user, c.oid, 'SELECT') AND has_table_privilege(current_user, c.oid, 'INSERT')
                       AND has_table_privilege(current_user, c.oid, 'UPDATE') AND has_table_privilege(current_user, c.oid, 'DELETE'))
                """);
            missingDml.Should().BeEmpty("the runtime role needs SELECT/INSERT/UPDATE/DELETE on every table");

            var excessive = await ScalarAsync<string>(app, """
                SELECT coalesce(string_agg(c.relname, ', ' ORDER BY c.relname), '')
                FROM pg_class c
                WHERE c.relnamespace = 'public'::regnamespace AND c.relkind IN ('r','p')
                  AND (has_table_privilege(current_user, c.oid, 'TRUNCATE') OR has_table_privilege(current_user, c.oid, 'REFERENCES')
                       OR has_table_privilege(current_user, c.oid, 'TRIGGER'))
                """);
            excessive.Should().BeEmpty("TRUNCATE, REFERENCES and TRIGGER are not runtime needs");

            // The application never applies migrations, so it may read the history table but must not change it.
            (await ScalarAsync<bool>(app, "SELECT has_table_privilege(current_user, '\"__EFMigrationsHistory\"', 'SELECT')")).Should().BeTrue();
            (await ScalarAsync<bool>(app, "SELECT has_table_privilege(current_user, '\"__EFMigrationsHistory\"', 'INSERT, UPDATE, DELETE')")).Should().BeFalse();
            await AssertDeniedAsync(app, "DELETE FROM \"__EFMigrationsHistory\"");

            var sequenceGaps = await ScalarAsync<string>(app, """
                SELECT coalesce(string_agg(c.relname, ', ' ORDER BY c.relname), '')
                FROM pg_class c
                WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'S'
                  AND NOT (has_sequence_privilege(current_user, c.oid, 'USAGE') AND has_sequence_privilege(current_user, c.oid, 'SELECT'))
                """);
            sequenceGaps.Should().BeEmpty();
            (await ScalarAsync<bool>(app, "SELECT has_schema_privilege(current_user, 'public', 'CREATE')")).Should().BeFalse();
            (await ScalarAsync<bool>(app, "SELECT has_database_privilege(current_user, current_database(), 'CREATE')")).Should().BeFalse();

            // 3. Real DML through the application's own EF mapping, including an identity-backed insert (needs sequence USAGE).
            await using (var db = database.CreateContext(connectionString: appBuilder.ConnectionString))
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                var customer = new Customer { Id = Guid.NewGuid(), CustomerCode = $"R{Guid.NewGuid():N}"[..12], Name = "Role probe", IsActive = true };
                db.Customers.Add(customer);
                db.AuditLogs.Add(new AuditLog { UserId = M03Database.AdminUserId, Action = "M03_ROLE_PROBE", TargetType = "Role", OccurredAt = DateTime.UtcNow });
                await db.SaveChangesAsync();
                customer.Name = "Role probe (updated)";
                await db.SaveChangesAsync();
                db.Customers.Remove(customer);
                await db.SaveChangesAsync();
                await tx.RollbackAsync();
            }

            // 4. The startup schema check works under the role (it reads catalogs, never writes).
            var environment = new Mock<IHostEnvironment>();
            environment.SetupGet(e => e.EnvironmentName).Returns("Production");
            await using (var db = database.CreateContext(connectionString: appBuilder.ConnectionString))
            {
                var compatibility = await new DatabaseSchemaCompatibility(db, environment.Object, NullLogger<DatabaseSchemaCompatibility>.Instance).CheckAsync();
                compatibility.Compatible.Should().BeTrue(compatibility.Message);
            }

            // 5. No DDL, no TRUNCATE, no database/role creation. Each must be refused for lack of privilege.
            foreach (var statement in new[]
            {
                "CREATE TABLE gcms_role_probe (i int)",
                "ALTER TABLE customers ADD COLUMN gcms_role_probe int",
                "ALTER TABLE customers DISABLE TRIGGER ALL",
                "CREATE INDEX gcms_role_probe_idx ON customers (name)",
                "DROP TABLE customers",
                "TRUNCATE customers",
                "CREATE SCHEMA gcms_role_probe",
                "CREATE FUNCTION gcms_role_probe() RETURNS int LANGUAGE sql AS 'SELECT 1'",
                "CREATE DATABASE gcms_role_probe",
                "CREATE ROLE gcms_role_probe"
            })
            {
                await AssertDeniedAsync(app, statement);
            }

            // 6. A later migration (run by the owner) must not require re-granting: default privileges cover it.
            await ExecAsync(owner, "CREATE TABLE gcms_m03_role_later (id serial PRIMARY KEY, v text)");
            try
            {
                await ExecAsync(app, "INSERT INTO gcms_m03_role_later (v) VALUES ('a')");
                await ExecAsync(app, "UPDATE gcms_m03_role_later SET v = 'b'");
                (await ScalarAsync<string>(app, "SELECT v FROM gcms_m03_role_later")).Should().Be("b");
                await ExecAsync(app, "DELETE FROM gcms_m03_role_later");
                await AssertDeniedAsync(app, "TRUNCATE gcms_m03_role_later");
            }
            finally { await ExecAsync(owner, "DROP TABLE IF EXISTS gcms_m03_role_later"); }

            // 7. Re-running the script changes nothing and does not fail.
            await RunGrantAsync(owner, role);
            (await ScalarAsync<bool>(app, "SELECT has_table_privilege(current_user, 'customers', 'DELETE')")).Should().BeTrue();

            // 8. The script refuses to treat a superuser as the application role.
            if (await ScalarAsync<bool>(owner, "SELECT rolsuper FROM pg_roles WHERE rolname = current_user"))
            {
                var ownerName = await ScalarAsync<string>(owner, "SELECT current_user");
                var refusal = await Assert.ThrowsAsync<PostgresException>(() => RunGrantAsync(owner, ownerName));
                refusal.MessageText.Should().Contain("superuser");
            }
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            if (owner.State == System.Data.ConnectionState.Open)
            {
                await ExecAsync(owner, $"DROP OWNED BY \"{role}\"");
                await ExecAsync(owner, $"DROP ROLE IF EXISTS \"{role}\"");
            }
        }
    }
}
