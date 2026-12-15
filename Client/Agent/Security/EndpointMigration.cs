using System.Net.Http;
using System.Security.Authentication;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GamingCafe.ClientAgent.Security;

/// <summary>
/// Authorized migration of an enrolled Agent to a new server endpoint (new IP, hostname or port) without re-enrollment.
/// The protected identity binds the server URL, and the Agent refuses a configuration that disagrees with it, so editing
/// agent_config.json alone (the former Set-AgentEndpoint.ps1) left a migrated PC in a permanent reconnect loop. This updates
/// both, only after the new endpoint answered over HTTPS with normal certificate validation (the public trust certificate must
/// already be trusted on this PC), and keeps the device ID, key and approval.
/// </summary>
internal static class EndpointMigration
{
    public const int Migrated = 0;
    public const int Failed = 1;
    public const int InvalidInput = 2;
    public const int NotRegistered = 3;
    public const int CertificateNotTrusted = 4;
    public const int ServerUnavailable = 5;

    internal static string? NormalizeEndpoint(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo) || uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
            Uri.CheckHostName(uri.Host) == UriHostNameType.Unknown)
            return null;
        // Same normalization the Agent uses for ServerBaseUrl, so the identity and the configuration compare equal.
        return new UriBuilder(Uri.UriSchemeHttps, uri.Host, uri.Port).Uri.GetLeftPart(UriPartial.Authority);
    }

    public static int Run(string endpoint, TextWriter output, TextWriter error)
    {
        using (var current = WindowsIdentity.GetCurrent())
        {
            if (!new WindowsPrincipal(current).IsInRole(WindowsBuiltInRole.Administrator))
            {
                error.WriteLine("Endpoint migration requires an elevated administrator.");
                return Failed;
            }
        }
        var dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe");
        return MigrateAsync(dataDirectory, new DeviceIdentityManager(), endpoint, VerifyServerAsync, output, error).GetAwaiter().GetResult();
    }

    internal static async Task<int> MigrateAsync(string dataDirectory, DeviceIdentityManager identity, string endpoint,
        Func<string, CancellationToken, Task<int>> verify, TextWriter output, TextWriter error)
    {
        var url = NormalizeEndpoint(endpoint);
        if (url is null)
        {
            error.WriteLine("Specify the new server as https://<hostname-or-IP>:<port> (for example https://cafe-server:5022).");
            return InvalidInput;
        }
        var configPath = Path.Combine(dataDirectory, "agent_config.json");
        if (!File.Exists(configPath))
        {
            error.WriteLine("This PC has no Agent configuration. Install the Client with GamingCafe.ClientSetup.exe instead.");
            return NotRegistered;
        }
        JsonObject config;
        try { config = JsonNode.Parse(await File.ReadAllTextAsync(configPath))?.AsObject() ?? throw new JsonException(); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            error.WriteLine("agent_config.json is not valid JSON; repair the installation before migrating.");
            return Failed;
        }
        if (config["BackendDeviceId"]?.GetValue<string>() is not { } idText || !Guid.TryParse(idText, out var deviceId) || deviceId == Guid.Empty)
        {
            error.WriteLine("This PC is not registered with a server yet. Change the server in GamingCafe.ClientSetup.exe and register instead.");
            return NotRegistered;
        }
        try { await identity.InitializeAsync(allowNewIdentity: false); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            error.WriteLine($"The device identity could not be read ({ex.Message}). Endpoint migration needs the existing identity.");
            return Failed;
        }
        if (identity.Identity.BackendDeviceId is Guid bound && bound != deviceId)
        {
            error.WriteLine("The configuration and the protected identity name different devices. Use supervised re-enrollment.");
            return Failed;
        }

        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
        {
            var verification = await verify(url, timeout.Token);
            if (verification != Migrated) return verification;
        }

        var previousIdentityUrl = identity.Identity.BackendServerUrl;
        if (identity.Identity.BackendDeviceId is null)
            await identity.SaveBackendRegistrationAsync(deviceId, url); // older Agents recorded the device only in the configuration
        else
            await identity.MigrateServerAsync(deviceId, url);
        var uri = new Uri(url);
        var previousHost = config["ServerHost"]?.ToJsonString();
        config["ServerHost"] = uri.Host;
        config["ServerPort"] = uri.Port;
        config["UseHttps"] = true;
        try
        {
            GamingCafe.Shared.Security.AtomicConfigurationWriter.Write(configPath,
                config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            if (previousIdentityUrl is not null && identity.Identity.BackendDeviceId is Guid id)
                await identity.MigrateServerAsync(id, previousIdentityUrl);
            throw;
        }
        output.WriteLine($"Endpoint migrated to {url} for device {deviceId} (previous server {previousIdentityUrl ?? previousHost ?? "unknown"}). " +
            "The device identity and approval are unchanged. Restart the GamingCafeClientAgent service.");
        return Migrated;
    }

    /// <summary>GET /api/health with the operating system's normal certificate validation. Never relaxes TLS.</summary>
    internal static async Task<int> VerifyServerAsync(string url, CancellationToken ct)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        try
        {
            using var response = await http.GetAsync(url + "/api/health", ct);
            if (response.IsSuccessStatusCode) return Migrated;
            Console.Error.WriteLine($"The server at {url} answered HTTP {(int)response.StatusCode}; nothing was changed.");
            return ServerUnavailable;
        }
        catch (HttpRequestException ex) when (ex.InnerException is AuthenticationException || ex.HttpRequestError == HttpRequestError.SecureConnectionError)
        {
            Console.Error.WriteLine($"The certificate of {url} is not trusted on this PC or does not match the name. Install the server's verified " +
                "public certificate (Set-AgentEndpoint.ps1 -PublicCertificate, or GamingCafe.ClientSetup.exe), then retry. Nothing was changed.");
            return CertificateNotTrusted;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Console.Error.WriteLine($"The server at {url} could not be reached ({ex.Message}); nothing was changed.");
            return ServerUnavailable;
        }
    }
}
