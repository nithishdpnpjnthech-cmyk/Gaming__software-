using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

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
}
