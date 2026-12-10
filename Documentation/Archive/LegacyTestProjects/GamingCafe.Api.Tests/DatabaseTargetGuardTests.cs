using FluentAssertions;
using GamingCafe.Api.Data;

namespace GamingCafe.Api.Tests;

public class DatabaseTargetGuardTests
{
    [Fact]
    public void MissingOrEmptyDatabaseName_AndFallback_AreRejected()
    {
        FluentActions.Invoking(() => DatabaseTargetGuard.ValidateTargetDatabaseName(null))
            .Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => DatabaseTargetGuard.ValidateTargetDatabaseName(" "))
            .Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => DatabaseTargetGuard.ValidateIsolatedTestConnection(null))
            .Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => DatabaseTargetGuard.ValidateIsolatedTestConnection(
                "Host=localhost;Port=5432;Database=gamingcafe_gcms;Username=postgres;Password=secret"))
            .Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => DatabaseTargetGuard.ResolveMigrationsConnection(
                "Host=localhost;Port=5432;Database=k01_wrong;Username=postgres;Password=secret",
                "k01_expected",
                hasExpectedDatabaseEnvVar: true))
            .Should().Throw<InvalidOperationException>();
    }
}
