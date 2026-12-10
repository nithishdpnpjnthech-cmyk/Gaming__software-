using FluentAssertions;
using GamingCafe.Api.Data;
using Npgsql;

namespace GamingCafe.Api.Tests;

public class DatabaseTargetGuardTests
{
    [Fact]
    public void ApplicationConnection_RequiresExplicitTargetAndUsername()
    {
        Action missing = () => DatabaseTargetGuard.ValidateApplicationConnection(new NpgsqlConnectionStringBuilder("Host=localhost;Database=cafe"));
        missing.Should().Throw<InvalidOperationException>().WithMessage("*ConnectionStrings:DefaultConnection*");
        Action valid = () => DatabaseTargetGuard.ValidateApplicationConnection(new NpgsqlConnectionStringBuilder("Host=localhost;Database=cafe;Username=operator"));
        valid.Should().NotThrow();
    }
    [Fact]
    public void PendingMigrationDiagnostic_IdentifiesDatabaseAndMigrationsWithoutLeakingConnectionDetails()
    {
        var message = DatabaseSchemaCompatibility.PendingMigrationMessage("cafe_test", ["20261206170000_DeviceSessionRevision", "20261206180000_SessionTransferEvent"]);
        message.Should().Contain("Database: cafe_test").And.Contain("20261206170000_DeviceSessionRevision")
            .And.Contain("20261206180000_SessionTransferEvent").And.Contain("Back up");
        DatabaseSchemaCompatibility.PendingMigrationMessage("Password=secret", ["migration"])
            .Should().NotContain("secret").And.Contain("<unavailable>");
    }

    [Fact]
    public void MissingDatabaseName_IsRejected()
    {
        Action actNull = () => DatabaseTargetGuard.ValidateTargetDatabaseName(null);
        actNull.Should().Throw<InvalidOperationException>();

        Action actBuilder = () => DatabaseTargetGuard.ResolveMigrationsConnection(
            "Host=localhost;Port=5432;Username=postgres;Password=secret");
        actBuilder.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void EmptyDatabaseName_IsRejected()
    {
        Action actEmpty = () => DatabaseTargetGuard.ValidateTargetDatabaseName("   ");
        actEmpty.Should().Throw<InvalidOperationException>();

        Action actFactory = () => DatabaseTargetGuard.ResolveMigrationsConnection(
            "Host=localhost;Port=5432;Database=   ;Username=postgres;Password=secret");
        actFactory.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void IncorrectDatabaseTarget_IsRejected()
    {
        Action act = () => DatabaseTargetGuard.ResolveMigrationsConnection(
            "Host=localhost;Port=5432;Database=k01_other_db;Username=postgres;Password=secret",
            expectedDatabaseName: "k01_expected_db",
            hasExpectedDatabaseEnvVar: true);
        act.Should().Throw<InvalidOperationException>().WithMessage("*mismatch*");
    }

    [Fact]
    public void SourceDatabase_WhenTargetedAsIsolated_IsRejected()
    {
        Action actName = () => DatabaseTargetGuard.ValidateTargetDatabaseName("gamingcafe_gcms");
        actName.Should().Throw<InvalidOperationException>().WithMessage("*gamingcafe_gcms*");

        Action actBuild = () => DatabaseTargetGuard.BuildIsolatedConnectionString(
            "Host=localhost;Port=5432;Database=other;Username=postgres;Password=secret",
            "GAMINGCAFE_GCMS");
        actBuild.Should().Throw<InvalidOperationException>().WithMessage("*gamingcafe_gcms*");

        Action actTest = () => DatabaseTargetGuard.ValidateIsolatedTestConnection(
            "Host=localhost;Port=5432;Database=gamingcafe_gcms;Username=postgres;Password=secret");
        actTest.Should().Throw<InvalidOperationException>().WithMessage("*gamingcafe_gcms*");
    }

    [Fact]
    public void FailedEnvironmentVariableAssignment_FailsClosed()
    {
        var priorConn = Environment.GetEnvironmentVariable("GAMINGCAFE_MIGRATIONS_CONNECTION");
        var priorExpected = Environment.GetEnvironmentVariable("GAMINGCAFE_EXPECTED_MIGRATION_DATABASE");
        var priorIso = Environment.GetEnvironmentVariable("GAMINGCAFE_ISOLATED_TARGET_ONLY");
        try
        {
            Environment.SetEnvironmentVariable("GAMINGCAFE_MIGRATIONS_CONNECTION", null);
            Environment.SetEnvironmentVariable("GAMINGCAFE_EXPECTED_MIGRATION_DATABASE", "k01_isolated_test");
            Environment.SetEnvironmentVariable("GAMINGCAFE_ISOLATED_TARGET_ONLY", "true");

            var factory = new GamingCafeDbContextFactory();
            Action missingConn = () => factory.CreateDbContext([]);
            missingConn.Should().Throw<InvalidOperationException>();

            Environment.SetEnvironmentVariable("GAMINGCAFE_MIGRATIONS_CONNECTION",
                "Host=localhost;Port=5432;Database=gamingcafe_gcms;Username=postgres;Password=secret");
            Action staleExpectedMismatch = () => factory.CreateDbContext([]);
            staleExpectedMismatch.Should().Throw<InvalidOperationException>();

            Environment.SetEnvironmentVariable("GAMINGCAFE_MIGRATIONS_CONNECTION",
                "Host=localhost;Port=5432;Database=k01_isolated_test;Username=postgres;Password=secret");
            Environment.SetEnvironmentVariable("GAMINGCAFE_EXPECTED_MIGRATION_DATABASE", "");
            Action emptyExpected = () => factory.CreateDbContext([]);
            emptyExpected.Should().Throw<InvalidOperationException>();
        }
        finally
        {
            Environment.SetEnvironmentVariable("GAMINGCAFE_MIGRATIONS_CONNECTION", priorConn);
            Environment.SetEnvironmentVariable("GAMINGCAFE_EXPECTED_MIGRATION_DATABASE", priorExpected);
            Environment.SetEnvironmentVariable("GAMINGCAFE_ISOLATED_TARGET_ONLY", priorIso);
        }
    }

    [Fact]
    public void UnexpectedConnectionStringFallback_IsRejected_AndPasswordsAreRedacted()
    {
        Action fallbackNull = () => DatabaseTargetGuard.BuildIsolatedConnectionString(null, "k01_isolated_test");
        fallbackNull.Should().Throw<InvalidOperationException>();

        Action testFallback = () => DatabaseTargetGuard.ValidateIsolatedTestConnection(null);
        testFallback.Should().Throw<InvalidOperationException>().WithMessage("*User Secrets*");

        var redacted = DatabaseTargetGuard.RedactConnectionString(
            "Host=localhost;Port=5432;Database=k01_isolated_test;Username=postgres;Password=super-secret-value");
        redacted.Should().NotContain("super-secret-value");
        redacted.Should().Contain("***");
    }
}
