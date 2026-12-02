using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace GamingCafe.Api.Data;

/// <summary>Design-time factory only. It never applies migrations or contacts a database.</summary>
public sealed class GamingCafeDbContextFactory : IDesignTimeDbContextFactory<GamingCafeDbContext>
{
    public GamingCafeDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("GAMINGCAFE_MIGRATIONS_CONNECTION");
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("Set GAMINGCAFE_MIGRATIONS_CONNECTION before invoking EF Core design-time tooling.");
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseNpgsql(connection)
            .Options;
        return new GamingCafeDbContext(options);
    }
}
