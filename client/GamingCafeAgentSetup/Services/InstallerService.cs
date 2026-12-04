using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace GamingCafe.AgentSetup.Services;

public class InstallerService
{
    private static readonly string InstallDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GamingCafe", "Agent");
    public const string ServiceName = "GamingCafeClientAgent";

    public static async Task<bool> InstallAndStartServiceAsync(string serverHost, int serverPort)
    {
        try
        {
            var script = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Scripts", "Install-ClientSuite.ps1"));
            if (!File.Exists(script)) return false;

            var start = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                UseShellExecute = true,
                Verb = "runas"
            };
            foreach (string argument in new[] { "-NoProfile", "-File", script, "-ServerHost", serverHost,
                         "-ServerPort", serverPort.ToString(System.Globalization.CultureInfo.InvariantCulture) })
                start.ArgumentList.Add(argument);
            using var installer = Process.Start(start);
            if (installer == null) return false;
            await installer.WaitForExitAsync();
            return installer.ExitCode == 0;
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
