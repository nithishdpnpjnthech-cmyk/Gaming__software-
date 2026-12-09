using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace GamingCafe.Api.Data;

/// <summary>Design-time factory only. It never applies migrations or contacts a database.</summary>
public sealed class GamingCafeDbContextFactory : IDesignTimeDbContextFactory<GamingCafeDbContext>
{
    public GamingCafeDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("GAMINGCAFE_MIGRATIONS_CONNECTION");
        var envVars = Environment.GetEnvironmentVariables();
        bool hasExpectedEnv = envVars.Contains("GAMINGCAFE_EXPECTED_MIGRATION_DATABASE");
        var expectedDb = hasExpectedEnv ? Environment.GetEnvironmentVariable("GAMINGCAFE_EXPECTED_MIGRATION_DATABASE") : null;
        bool isolatedOnly = string.Equals(
            Environment.GetEnvironmentVariable("GAMINGCAFE_ISOLATED_TARGET_ONLY"),
            "true",
            StringComparison.OrdinalIgnoreCase);

        // Preserve fail-closed behavior whenever explicit isolation or target-database env vars are set.
        if (string.IsNullOrWhiteSpace(connection) && !hasExpectedEnv && !isolatedOnly)
        {
            connection = ResolveDefaultConfigurationConnection();
        }

        var validated = DatabaseTargetGuard.ResolveMigrationsConnection(
            connection,
            expectedDb,
            hasExpectedEnv,
            allowSourceDatabase: !isolatedOnly);

        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseNpgsql(validated)
            .Options;
        return new GamingCafeDbContext(options);
    }

    private static string? ResolveDefaultConfigurationConnection()
    {
        var basePath = Directory.GetCurrentDirectory();
        if (!File.Exists(Path.Combine(basePath, "appsettings.json")))
        {
            var apiSubdir = Path.Combine(basePath, "backend", "GamingCafeApi");
            if (File.Exists(Path.Combine(apiSubdir, "appsettings.json")))
                basePath = apiSubdir;
        }

        var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Development";
        var config = new ConfigurationBuilder()
            .SetBasePath(basePath)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile($"appsettings.{environment}.json", optional: true)
            .AddUserSecrets<GamingCafeDbContextFactory>(optional: true)
            .AddEnvironmentVariables()
            .Build();

        return config.GetConnectionString("DefaultConnection");
    }
}
