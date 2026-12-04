using System.Runtime.CompilerServices;
using GamingCafe.Api.Data;

namespace GamingCafe.IntegrationTests;

internal static class IntegrationTestDatabaseGuard
{
    [ModuleInitializer]
    internal static void EnforceIsolatedDatabaseTarget()
    {
        var conn = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        var envVars = Environment.GetEnvironmentVariables();
        bool hasExpected = envVars.Contains("GAMINGCAFE_TEST_TARGET_DATABASE");
        var expectedDb = hasExpected ? Environment.GetEnvironmentVariable("GAMINGCAFE_TEST_TARGET_DATABASE") : null;

        DatabaseTargetGuard.ValidateIsolatedTestConnection(conn, expectedDb, hasExpected);
    }
}
