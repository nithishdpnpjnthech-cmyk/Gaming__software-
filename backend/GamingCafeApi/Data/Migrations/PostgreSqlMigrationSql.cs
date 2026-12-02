using System.Reflection;

namespace GamingCafe.Api.Data.Migrations;

internal static class PostgreSqlMigrationSql
{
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
