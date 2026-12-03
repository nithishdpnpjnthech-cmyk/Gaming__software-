using System.Reflection;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

internal static class PostgreSqlMigrationSql
{
    // Earlier deployments could apply these two scripts outside EF. Recognize complete
    // stages without rerunning their backfills, and fail on incomplete installations.
    public static void ApplyStage(MigrationBuilder builder, string? provider, string script, string marker, string isComplete)
    {
        if (provider != "Npgsql.EntityFrameworkCore.PostgreSQL")
            throw new NotSupportedException("The Gaming Cafe production schema requires PostgreSQL.");

        var sql = Load($"GamingCafe.Api.Database.Migrations.{script}");
        builder.Sql($"""
            DO $gcms_stage$
            BEGIN
                IF to_regclass(format('%I.{marker}', current_schema())) IS NULL THEN
                    EXECUTE $gcms_script$
                    {sql}
                    $gcms_script$;
                ELSIF NOT ({isComplete}) THEN
                    RAISE EXCEPTION 'Incomplete existing schema for {script}. Reconcile it before running migrations.';
                END IF;
            END
            $gcms_stage$;
            """);
    }

    internal static string Load(string resourceName)
    {
        var assembly = typeof(PostgreSqlMigrationSql).Assembly;
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded PostgreSQL migration resource: {resourceName}");
        using var reader = new StreamReader(stream);
        var sql = reader.ReadToEnd();
        // The EF migration transaction is authoritative. Strip only top-level wrapper lines;
        // procedural BEGIN blocks are not terminated by a semicolon on the same line.
        return System.Text.RegularExpressions.Regex.Replace(sql, "(?im)^\\s*(BEGIN|COMMIT);\\s*$", "");
    }
}
