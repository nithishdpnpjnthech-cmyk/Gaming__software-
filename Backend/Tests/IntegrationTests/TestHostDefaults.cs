using System.Runtime.CompilerServices;

namespace GamingCafe.IntegrationTests;

/// <summary>
/// Every test class creates its own in-process API host against the same PostgreSQL database. The
/// production session timer in each of those hosts would complete any session a test has just made
/// "expired", racing the test's own assertions. The timer is therefore off for all hosts in this
/// assembly; a test that needs it opts in with <c>UseSetting("BackgroundServices:SessionTimer:Enabled", "true")</c>.
/// </summary>
internal static class TestHostDefaults
{
    [ModuleInitializer]
    internal static void DisableSharedSessionTimer()
    {
        Environment.SetEnvironmentVariable("BackgroundServices__SessionTimer__Enabled", "false");
        // Same reason: an alert raised by one host's evaluator would show up in another test's outbox.
        Environment.SetEnvironmentVariable("BackgroundServices__OperationalAlerts__Enabled", "false");
    }
}
