using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using GamingCafe.Api.Hosting;
using Microsoft.Extensions.Configuration;

namespace GamingCafe.Api.Tests;

/// <summary>
/// Backend\.env GCMS_* settings: local development independent of the LAN IP, LAN mode bound to the approved certificate,
/// and every conflict reported instead of silently using a different endpoint.
/// </summary>
[Collection("Real API processes")]
public class GcmsSettingsTests
{
    private static Dictionary<string, string?> Values(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => (string?)p.Value, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void DevelopmentCertificateMode_ListensOnLocalhostAndSwitchesLanTlsOff()
    {
        var t = GcmsSettings.Translate(Values(("GCMS_TLS_MODE", "DevelopmentCertificate"), ("GCMS_BACKEND_HTTPS_PORT", "7071"),
            ("GCMS_BACKEND_HTTP_PORT", "5268")), "Development");
        Assert.Equal("false", t.TlsOverrides["LanTls:Enabled"]);
        Assert.Equal("https://localhost:7071;http://localhost:5268", t.TlsOverrides["urls"]);
        Assert.Equal("https://localhost:7071 and http://localhost:5268", t.Host.Describe());
    }

    [Fact]
    public void DevelopmentCertificateMode_CanOmitThePlainHttpListener()
    {
        var t = GcmsSettings.Translate(Values(("GCMS_TLS_MODE", "DevelopmentCertificate"), ("GCMS_BACKEND_HTTP_PORT", "off")), "Development");
        Assert.Equal("https://localhost:7071", t.TlsOverrides["urls"]);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void DevelopmentCertificateMode_IsRefusedOutsideDevelopment(string environment)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => GcmsSettings.Translate(Values(("GCMS_TLS_MODE", "DevelopmentCertificate")), environment));
        Assert.Contains("only in the Development environment", ex.Message);
    }

    [Theory]
    [InlineData("GCMS_SERVER_HOST", "172.20.10.3", "localhost only")]
    [InlineData("urls", "https://0.0.0.0:7071", "not ASPNETCORE_URLS")]
    [InlineData("LanTls:Enabled", "true", "conflicts")]
    public void DevelopmentCertificateMode_ReportsConflicts(string key, string value, string message)
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            GcmsSettings.Translate(Values(("GCMS_TLS_MODE", "DevelopmentCertificate"), (key, value)), "Development"));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public void UnknownGcmsSettings_FailInsteadOfBeingIgnored()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => GcmsSettings.Translate(Values(("GCMS_SERVR_IP", "1.2.3.4")), "Development"));
        Assert.Contains("Unknown setting GCMS_SERVR_IP", ex.Message);
    }

    [Fact]
    public void SharedFrontendSettings_AreAcceptedAndIgnoredByTheBackend()
    {
        var t = GcmsSettings.Translate(Values(("GCMS_API_URL", "https://localhost:7071"), ("GCMS_FRONTEND_PORT", "5173")), "Development");
        Assert.Empty(t.Settings);
        Assert.Empty(t.TlsOverrides);
    }

    [Fact]
    public void GeneralSettings_MapToTheExistingConfigurationKeys()
    {
        var t = GcmsSettings.Translate(Values(("GCMS_ALLOWED_ORIGINS", "http://localhost:5173, https://cafe-server:5022/"),
            ("GCMS_LOG_LEVEL", "Debug"), ("GCMS_DATABASE_PROVIDER", "InMemory"), ("GCMS_JWT_ISSUER", "Cafe"),
            ("GCMS_DATA_PROTECTION_KEYS", @"C:\keys")), "Development");
        Assert.Equal("http://localhost:5173", t.Settings["AllowedCorsOrigins:0"]);
        Assert.Equal("https://cafe-server:5022", t.Settings["AllowedCorsOrigins:1"]);
        Assert.Equal("Debug", t.Settings["Serilog:MinimumLevel:Default"]);
        Assert.Equal("true", t.Settings["UseInMemoryDatabase"]);
        Assert.Equal("Cafe", t.Settings["Jwt:Issuer"]);
        Assert.Equal(@"C:\keys", t.Settings["DataProtection:KeyRingPath"]);
    }

    [Theory]
    [InlineData("GCMS_DATABASE_PROVIDER", "InMemory", "Production")]
    [InlineData("GCMS_ENVIRONMENT", "Development", "Production")]
    [InlineData("GCMS_TLS_MODE", "Production", "Development")]
    [InlineData("GCMS_BACKEND_HTTPS_PORT", "70000", "Development")]
    [InlineData("GCMS_SERVER_IP", "not-an-ip", "Development")]
    [InlineData("GCMS_ALLOWED_ORIGINS", "http://localhost:5173/admin", "Development")]
    public void InvalidOrUnsafeCombinations_AreRejected(string key, string value, string environment)
    {
        Assert.Throws<InvalidOperationException>(() => GcmsSettings.Translate(Values((key, value)), environment));
    }

    private static IConfiguration Approval(string host = "cafe-server", string ip = "192.168.29.98", string port = "5022", string? thumbprint = "AB") =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["LanTls:Enabled"] = "true", ["LanTls:Host"] = host, ["LanTls:ExpectedIp"] = ip, ["LanTls:Port"] = port, ["LanTls:Thumbprint"] = thumbprint,
        }).Build();

    [Fact]
    public void LanMode_MatchingTheApproval_IsAccepted()
    {
        var t = GcmsSettings.Translate(Values(("GCMS_TLS_MODE", "LanCertificate"), ("GCMS_SERVER_HOST", "cafe-server"),
            ("GCMS_SERVER_IP", "192.168.29.98"), ("GCMS_BACKEND_HTTPS_PORT", "5022")), "Development");
        GcmsSettings.ValidateAgainstApproval(Approval(), t.Host);
        Assert.Equal("true", t.TlsOverrides["LanTls:Enabled"]);
    }

    [Fact]
    public void LanMode_ANewIpInDotEnv_DoesNotApproveItself()
    {
        // The Wi-Fi changed from 192.168.29.98 to 172.20.10.3: editing .env alone must not start on an unapproved identity.
        var t = GcmsSettings.Translate(Values(("GCMS_TLS_MODE", "LanCertificate"), ("GCMS_SERVER_IP", "172.20.10.3")), "Development");
        var ex = Assert.Throws<InvalidOperationException>(() => GcmsSettings.ValidateAgainstApproval(Approval(), t.Host));
        Assert.Contains("Configure-GCMS.ps1", ex.Message);
    }

    [Theory]
    [InlineData("GCMS_SERVER_HOST", "other-server", "approved certificate binding is for 'cafe-server'")]
    [InlineData("GCMS_BACKEND_HTTPS_PORT", "6022", "approved binding uses 5022")]
    public void LanMode_HostOrPortDifferentFromTheApproval_IsReported(string key, string value, string message)
    {
        var t = GcmsSettings.Translate(Values(("GCMS_TLS_MODE", "LanCertificate"), (key, value)), "Development");
        var ex = Assert.Throws<InvalidOperationException>(() => GcmsSettings.ValidateAgainstApproval(Approval(), t.Host));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public void LanMode_WithoutAnApprovedBinding_PointsToTheCertificateManager()
    {
        var t = GcmsSettings.Translate(Values(("GCMS_TLS_MODE", "LanCertificate")), "Development");
        var ex = Assert.Throws<InvalidOperationException>(() => GcmsSettings.ValidateAgainstApproval(Approval(thumbprint: null), t.Host));
        Assert.Contains("Certificate Manager", ex.Message);
    }

    [Fact]
    public void ComponentDotEnv_IsReadFromTheContentRoot_AndCanNameTheEnvironment()
    {
        var root = Directory.CreateTempSubdirectory("gcms-component-env-");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, ".env"), "GCMS_ENVIRONMENT=Development\nGCMS_TLS_MODE=DevelopmentCertificate\nExample__Key=base\n");
            File.WriteAllText(Path.Combine(root.FullName, ".env.development"), "Example__Key=dev\n");
            Assert.Equal("Development", EnvironmentFiles.ReadEnvironmentName(root.FullName));
            var values = EnvironmentFiles.ReadComponent(root.FullName, "Development");
            Assert.Equal("dev", values["Example:Key"]);
            Assert.Equal("DevelopmentCertificate", values["GCMS_TLS_MODE"]);
            Assert.Equal(2, EnvironmentFiles.LoadedFiles(root.FullName, "Development").Count);
            File.WriteAllText(Path.Combine(root.FullName, ".env"), "GCMS_ENVIRONMENT=Testing\n");
            Assert.Throws<InvalidOperationException>(() => EnvironmentFiles.ReadEnvironmentName(root.FullName));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task TheApi_StartsOnLocalhost_FromItsOwnDotEnv_EvenWithAStaleLanApproval()
    {
        // Regression: the approved LAN IP left the adapter (Wi-Fi change) and local development could not start without
        // renaming appsettings.LanTls.json. The child process has no ASPNETCORE_/GCMS_ variables; only the content root's .env.
        var root = Directory.CreateTempSubdirectory("gcms-dotenv-start-");
        Process? process = null;
        try
        {
            int FreePort() { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }
            var https = FreePort(); var http = FreePort();
            await File.WriteAllTextAsync(Path.Combine(root.FullName, ".env"),
                $"GCMS_ENVIRONMENT=Development\nGCMS_TLS_MODE=DevelopmentCertificate\nGCMS_BACKEND_HTTPS_PORT={https}\nGCMS_BACKEND_HTTP_PORT={http}\n" +
                $"GCMS_DATABASE_PROVIDER=InMemory\nGCMS_DATA_PROTECTION_KEYS={Path.Combine(root.FullName, "keys")}\n" +
                "Jwt__SecretKey=isolated-test-key-not-for-use-outside-this-test-0123456789\n");
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "appsettings.LanTls.json"),
                "{\"LanTls\":{\"Enabled\":true,\"Host\":\"old-host\",\"ExpectedIp\":\"192.0.2.10\",\"Port\":5022,\"Thumbprint\":\"" + new string('A', 40) + "\"}}");
            var start = new ProcessStartInfo("dotnet") { WorkingDirectory = root.FullName, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            start.ArgumentList.Add(typeof(global::Program).Assembly.Location);
            foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("ASPNETCORE_", StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith("DOTNET_ENVIRONMENT", StringComparison.OrdinalIgnoreCase) || k.StartsWith("LanTls__", StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith("ConnectionStrings__", StringComparison.OrdinalIgnoreCase) || k.StartsWith("GCMS_", StringComparison.OrdinalIgnoreCase) ||
                k.Equals("UseInMemoryDatabase", StringComparison.OrdinalIgnoreCase) || k.StartsWith("Jwt__", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the API.");
            var output = new System.Text.StringBuilder();
            var errors = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var listening = false;
            while (!timeout.IsCancellationRequested && (await process.StandardOutput.ReadLineAsync(timeout.Token)) is { } line)
            {
                output.AppendLine(line);
                if (line.Contains($"Now listening on: http://localhost:{http}", StringComparison.Ordinal)) { listening = true; break; }
            }
            Assert.True(listening, "The API did not start from its .env: " + output + (process.HasExited ? await errors : ""));
            Assert.Contains("TLS mode DevelopmentCertificate", output.ToString());
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"http://localhost:{http}/api/health/ready", timeout.Token)).StatusCode);
        }
        finally
        {
            if (process is { HasExited: false }) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            process?.Dispose();
            try { root.Delete(true); } catch (IOException) { }
        }
    }
}
