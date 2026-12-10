using FluentAssertions;
using GamingCafe.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace GamingCafe.IntegrationTests;

/// <summary>
/// The model snapshot is what lets "dotnet ef migrations add" write only the difference, and what makes
/// "dotnet ef migrations has-pending-model-changes" a real guard. Changing an entity, a property, an index or a
/// relationship without adding a migration makes this test fail. It never opens a connection.
/// </summary>
public sealed class ModelSnapshotTests
{
    private static GamingCafeDbContext OfflineContext() =>
        new(new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql("Host=localhost;Database=gcms_offline_model_check").Options);

    [Fact]
    public void ModelSnapshot_Exists_AndMatchesTheCurrentModel()
    {
        using var db = OfflineContext();

        db.GetService<IMigrationsAssembly>().ModelSnapshot.Should().NotBeNull(
            "a ModelSnapshot class must ship with the migrations; regenerate it with 'dotnet ef migrations add'");
        db.GetService<IMigrator>().HasPendingModelChanges().Should().BeFalse(
            "the EF model changed without a migration: run 'dotnet ef migrations add <Name>' and review the generated SQL");
    }
}
