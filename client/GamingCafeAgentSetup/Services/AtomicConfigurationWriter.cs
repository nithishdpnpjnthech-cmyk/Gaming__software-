namespace GamingCafe.AgentSetup.Services;

internal static class AtomicConfigurationWriter
{
    internal static void Write(string path, string contents) =>
        GamingCafe.Shared.Security.AtomicConfigurationWriter.Write(path, contents);
}
