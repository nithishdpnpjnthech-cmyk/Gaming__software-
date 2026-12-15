using System.Diagnostics;
using System.Net;
using System.Net.Http;

namespace GamingCafe.Api.Tests;

[Collection("Real API processes")]
public class EnvironmentStartupTests
{
    [Fact]
    public async Task ExplicitDirectoryLoadsInMemoryModeAndEnvironmentOverridesStaleLanTls()
    {
        var root = Directory.CreateTempSubdirectory("gcms-startup-config-");
        Process? process = null;
        try
        {
            // This file and data directory are unique to the child. No PostgreSQL or installed GCMS data is used.
            await File.WriteAllTextAsync(Path.Combine(root.FullName, ".env"), "UseInMemoryDatabase=true\n");
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "appsettings.LanTls.json"), "{\"LanTls\":{\"Enabled\":true,\"ExpectedIp\":\"192.0.2.10\"}}");
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = root.FullName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            start.ArgumentList.Add(typeof(global::Program).Assembly.Location);
            foreach (var key in start.Environment.Keys.Where(k =>
                k.StartsWith("ASPNETCORE_", StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith("LanTls__", StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith("Kestrel__", StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith("ConnectionStrings__", StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith("GCMS_", StringComparison.OrdinalIgnoreCase) ||
                k.Equals("UseInMemoryDatabase", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.Environment["GCMS_CONFIG_DIR"] = root.FullName;
            start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
            start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
            start.Environment["LanTls__Enabled"] = "false";
            start.Environment["Jwt__SecretKey"] = "isolated-test-key-not-for-use-outside-this-test";
            start.Environment["DataProtection__KeyRingPath"] = Path.Combine(root.FullName, "keys");
            process = Process.Start(start) ?? throw new InvalidOperationException("Could not start isolated API process.");
            var errorTask = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            string? address = null;
            while (!timeout.IsCancellationRequested && (await process.StandardOutput.ReadLineAsync(timeout.Token)) is { } line)
            {
                const string marker = "Now listening on: ";
                var index = line.IndexOf(marker, StringComparison.Ordinal);
                if (index >= 0) { address = line[(index + marker.Length)..].Trim(); break; }
            }
            Assert.False(string.IsNullOrEmpty(address), "The isolated API did not start.");
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var response = await client.GetAsync(address + "/api/health/ready", timeout.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            if (process.HasExited) Assert.Fail("The isolated API exited unexpectedly: " + await errorTask);
        }
        finally
        {
            if (process is { HasExited: false }) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            process?.Dispose();
            await DeleteWithRetryAsync(root);
        }
    }

    /// <summary>Windows can hold the killed API's log file for a moment (handle close, antivirus): retry, then fail as before.</summary>
    private static async Task DeleteWithRetryAsync(DirectoryInfo directory)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try { directory.Delete(true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Task.Delay(250); }
        }
        directory.Delete(true);
    }
}
