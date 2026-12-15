using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace GamingCafe.Agent.Tests;

internal static class TestAssemblySetup
{
    /// <summary>Keeps the Lock Screen's diagnostic log of IPC tests out of the developer's own profile.</summary>
    [ModuleInitializer]
    internal static void RedirectCompanionDiagnostics() =>
        Environment.SetEnvironmentVariable("GAMINGCAFE_LOCKSCREEN_LOG",
            Path.Combine(Path.GetTempPath(), "gcms-agent-tests", $"lockscreen-{Environment.ProcessId}.log"));
}
