using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

namespace GamingCafe.AgentSetup.Services;

public class InstallerService
{
    private static readonly string InstallDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GamingCafe", "Agent");
    private static readonly string ServiceExePath = Path.Combine(InstallDir, "GamingCafe.ClientAgent.exe");
    public const string ServiceName = "GamingCafeClientAgent";

    public static async Task<bool> InstallAndStartServiceAsync()
    {
        try
        {
            Directory.CreateDirectory(InstallDir);

            // 1. Extract embedded payload
            var assembly = Assembly.GetExecutingAssembly();
            var resourceName = "GamingCafe.AgentSetup.Payload.GamingCafe.ClientAgent.exe";

            using (var stream = assembly.GetManifestResourceStream(resourceName))
            {
                if (stream != null)
                {
                    using var fileStream = new FileStream(ServiceExePath, FileMode.Create, FileAccess.Write);
                    await stream.CopyToAsync(fileStream);
                }
            }

            // 2. Register Windows Service if not already registered
            RunProcess("sc.exe", $"create \"{ServiceName}\" binPath= \"\\\"{ServiceExePath}\\\"\" start= auto DisplayName= \"Gaming Cafe Client Agent\"");

            // 2b. Configure Hardened Service Recovery Options (Restart on failure: 5s, 10s, 30s)
            RunProcess("sc.exe", $"failure \"{ServiceName}\" reset= 86400 actions= restart/5000/restart/10000/restart/30000");
            RunProcess("sc.exe", $"failureflag \"{ServiceName}\" 1");

            // 3. Configure Windows Firewall (Outbound only, scoped to binary)
            RunProcess("netsh.exe", $"advfirewall firewall add rule name=\"Gaming Cafe Client Agent\" dir=out action=allow program=\"{ServiceExePath}\" enable=yes");

            // 4. Start Windows Service
            RunProcess("sc.exe", $"start \"{ServiceName}\"");

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void UninstallService(bool retainData = true)
    {
        try
        {
            // Stop and delete service
            RunProcess("sc.exe", $"stop \"{ServiceName}\"");
            RunProcess("sc.exe", $"delete \"{ServiceName}\"");

            // Remove firewall rule
            RunProcess("netsh.exe", $"advfirewall firewall delete rule name=\"Gaming Cafe Client Agent\"");

            // Clean install directory
            if (Directory.Exists(InstallDir))
            {
                Directory.Delete(InstallDir, true);
            }

            if (!retainData)
            {
                var dataDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe");
                if (Directory.Exists(dataDir))
                {
                    Directory.Delete(dataDir, true);
                }
            }
        }
        catch { }
    }

    private static void RunProcess(string fileName, string args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(5000);
        }
        catch { }
    }
}
