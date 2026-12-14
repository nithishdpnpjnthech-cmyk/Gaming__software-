using GamingCafe.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;

namespace GamingCafe.IntegrationTests;

[Collection("Branch and station migrations")]
public sealed class SchemaCompatibilityTests
{
    [BranchFoundationFact]
    public async Task GuardRejectsPendingAndMissingObjectsAndAcceptsMigratedSchema()
    {
        var config = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(BranchFoundationMigrationTests.ConnectionVariable)!);
        Assert.True(config.Host is "127.0.0.1" or "localhost");
        Assert.StartsWith("gcms_branch_stage1_test_", config.Database, StringComparison.Ordinal);
        config.Pooling = false;
        var schema = $"compatibility_test_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(config.ConnectionString);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", admin)) await create.ExecuteNonQueryAsync();
        try
        {
            config.SearchPath = schema;
            var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(config.ConnectionString).Options;
            var environment = new Mock<IHostEnvironment>();
            environment.SetupGet(e => e.EnvironmentName).Returns("Development");
            await using var db = new GamingCafeDbContext(options);
            var checker = new DatabaseSchemaCompatibility(db, environment.Object, NullLogger<DatabaseSchemaCompatibility>.Instance);
            Assert.Empty(await db.Database.GetAppliedMigrationsAsync());
            Assert.NotEmpty(await db.Database.GetPendingMigrationsAsync());

            var pending = await checker.CheckAsync();
            Assert.False(pending.Compatible);
            Assert.Contains("migration", pending.Message, StringComparison.OrdinalIgnoreCase);

            var services = new ServiceCollection();
            services.AddSingleton<IHostEnvironment>(environment.Object);
            services.AddLogging();
            services.AddScoped(_ => new GamingCafeDbContext(options));
            services.AddScoped<DatabaseSchemaCompatibility>();
            await using var provider = services.BuildServiceProvider();
            var guard = new DatabaseSchemaStartupGuard(provider.GetRequiredService<IServiceScopeFactory>());
            await Assert.ThrowsAsync<InvalidOperationException>(() => guard.StartAsync(CancellationToken.None));

            await db.Database.MigrateAsync();
            var ready = await checker.CheckAsync();
            Assert.True(ready.Compatible, ready.Message);

            await db.Database.ExecuteSqlRawAsync("ALTER TABLE gaming_sessions DROP COLUMN station_id CASCADE");
            var broken = await checker.CheckAsync();
            Assert.False(broken.Compatible);
            Assert.Contains("gaming_sessions.station_id", broken.Message);
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
