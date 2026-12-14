using System.Net;
using Microsoft.Extensions.Configuration;

namespace GamingCafe.Api.Hosting;

/// <summary>
/// The documented GCMS_* settings of Backend\.env, translated to ASP.NET Core configuration keys.
///
/// GCMS_TLS_MODE selects how the API listens:
///   DevelopmentCertificate  Development only. https://localhost:GCMS_BACKEND_HTTPS_PORT (and http://localhost:GCMS_BACKEND_HTTP_PORT)
///                           with the trusted ASP.NET Core development certificate. LAN TLS is not used, so a Wi-Fi/IP change
///                           never affects local development and appsettings.LanTls.json never has to be renamed.
///   LanCertificate          The approved LAN certificate (appsettings.LanTls.json, written only by the Certificate Manager).
///                           GCMS_SERVER_HOST / GCMS_SERVER_IP / GCMS_BACKEND_HTTPS_PORT must match that approval: a change of
///                           address is made with the Certificate Manager (Change endpoint), never by editing this file.
///   Production              Production environment; endpoints come only from the protected server configuration.
/// Unknown GCMS_* names fail startup (a typo must not silently fall back to a different endpoint).
/// </summary>
internal static class GcmsSettings
{
    internal const string DevelopmentCertificate = "DevelopmentCertificate";
    internal const string LanCertificate = "LanCertificate";
    internal const string ProductionMode = "Production";

    internal static readonly IReadOnlySet<string> BackendKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "GCMS_ENVIRONMENT", "GCMS_TLS_MODE", "GCMS_SERVER_HOST", "GCMS_SERVER_IP", "GCMS_LISTEN_ADDRESS",
        "GCMS_BACKEND_HTTPS_PORT", "GCMS_BACKEND_HTTP_PORT", "GCMS_ALLOWED_ORIGINS", "GCMS_LOG_LEVEL",
        "GCMS_DATABASE_PROVIDER", "GCMS_DATA_PROTECTION_KEYS", "GCMS_JWT_ISSUER", "GCMS_JWT_AUDIENCE",
        "GCMS_SMS_PROVIDER", "GCMS_SMS_HTTP_URL", "GCMS_SMS_SENDER", "GCMS_SMS_TEST_OUTBOX",
    };

    /// <summary>
    /// Shared, public Frontend settings that may also appear in a shared .env; the Backend ignores them. GCMS_API_URL and
    /// GCMS_FRONTEND_PORT are read by vite.config.ts; GCMS_APP_NAME is accepted only so older shared files keep loading
    /// (nothing reads it, and it is not documented).
    /// </summary>
    internal static readonly IReadOnlySet<string> FrontendKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "GCMS_API_URL", "GCMS_FRONTEND_PORT", "GCMS_APP_NAME",
    };

    internal sealed record HostSettings(string? Mode, string? Host, string? Ip, string? ListenAddress, int HttpsPort, int? HttpPort)
    {
        public string Describe() => Mode switch
        {
            DevelopmentCertificate => $"https://localhost:{HttpsPort}" + (HttpPort is int http ? $" and http://localhost:{http}" : string.Empty),
            LanCertificate => $"https://{Host ?? "(approved host)"}:{HttpsPort}",
            null => "(not set by GCMS_TLS_MODE)",
            _ => "(protected server configuration)",
        };
    }

    internal sealed record Translation(IDictionary<string, string?> Settings, IDictionary<string, string?> TlsOverrides, HostSettings Host);

    internal static Translation Translate(IDictionary<string, string?> values, string environment)
    {
        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var overrides = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in values.Keys.Where(k => k.StartsWith("GCMS_", StringComparison.OrdinalIgnoreCase)))
        {
            if (!BackendKeys.Contains(key) && !FrontendKeys.Contains(key) && !key.Equals("GCMS_CONFIG_DIR", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Unknown setting {key}. Supported Backend settings: {string.Join(", ", BackendKeys.Order())}.");
        }
        string? Get(string key) => values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

        if (Get("GCMS_ENVIRONMENT") is { } named && !named.Equals(environment, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"GCMS_ENVIRONMENT is {named}, but the process selected {environment} (ASPNETCORE_ENVIRONMENT). Use one of them.");

        var mode = Get("GCMS_TLS_MODE");
        if (mode is not (null or DevelopmentCertificate or LanCertificate or ProductionMode))
            throw new InvalidOperationException("GCMS_TLS_MODE must be DevelopmentCertificate, LanCertificate or Production.");
        var httpsPort = Port(Get("GCMS_BACKEND_HTTPS_PORT"), "GCMS_BACKEND_HTTPS_PORT") ?? (mode == DevelopmentCertificate ? 7071 : 5022);
        var httpText = Get("GCMS_BACKEND_HTTP_PORT");
        int? httpPort = httpText is null or "0" or "off" ? null : Port(httpText, "GCMS_BACKEND_HTTP_PORT");
        var host = Get("GCMS_SERVER_HOST");
        var ip = Get("GCMS_SERVER_IP");
        if (ip is not null && (!IPAddress.TryParse(ip, out var parsedIp) || parsedIp.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork))
            throw new InvalidOperationException("GCMS_SERVER_IP must be an IPv4 address.");
        if (host is not null && Uri.CheckHostName(host) == UriHostNameType.Unknown)
            throw new InvalidOperationException("GCMS_SERVER_HOST must be a hostname or IP address.");
        var listen = Get("GCMS_LISTEN_ADDRESS");
        if (listen is not null && !IPAddress.TryParse(listen, out _))
            throw new InvalidOperationException("GCMS_LISTEN_ADDRESS must be an IP address such as 0.0.0.0 or the selected LAN address.");

        switch (mode)
        {
            case DevelopmentCertificate:
                if (!environment.Equals("Development", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("GCMS_TLS_MODE=DevelopmentCertificate is allowed only in the Development environment.");
                if (values.ContainsKey("urls"))
                    throw new InvalidOperationException("Set GCMS_BACKEND_HTTPS_PORT / GCMS_BACKEND_HTTP_PORT, not ASPNETCORE_URLS, together with GCMS_TLS_MODE.");
                if (values.TryGetValue("LanTls:Enabled", out var lanEnabled) && bool.TryParse(lanEnabled, out var lan) && lan)
                    throw new InvalidOperationException("LanTls__Enabled=true conflicts with GCMS_TLS_MODE=DevelopmentCertificate.");
                if (host is not null && !host.Equals("localhost", StringComparison.OrdinalIgnoreCase) && host != "127.0.0.1")
                    throw new InvalidOperationException("DevelopmentCertificate mode listens on localhost only; set GCMS_SERVER_HOST=localhost or use LanCertificate.");
                overrides["LanTls:Enabled"] = "false";
                overrides["urls"] = $"https://localhost:{httpsPort}" + (httpPort is int http ? $";http://localhost:{http}" : string.Empty);
                break;
            case LanCertificate:
                if (values.TryGetValue("LanTls:Enabled", out var disabled) && bool.TryParse(disabled, out var enabled) && !enabled)
                    throw new InvalidOperationException("LanTls__Enabled=false conflicts with GCMS_TLS_MODE=LanCertificate.");
                overrides["LanTls:Enabled"] = "true";
                if (listen is not null) overrides["LanTls:ListenAddress"] = listen;
                break;
            case ProductionMode:
                if (!environment.Equals("Production", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("GCMS_TLS_MODE=Production requires the Production environment.");
                break;
        }

        if (Get("GCMS_ALLOWED_ORIGINS") is { } origins)
        {
            if (values.Keys.Any(k => k.StartsWith("AllowedCorsOrigins", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Set either GCMS_ALLOWED_ORIGINS or AllowedCorsOrigins__N, not both.");
            var list = origins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var i = 0; i < list.Length; i++)
            {
                if (!Uri.TryCreate(list[i], UriKind.Absolute, out var origin) || origin.AbsolutePath != "/" || origin.Scheme is not ("http" or "https"))
                    throw new InvalidOperationException($"GCMS_ALLOWED_ORIGINS entry '{list[i]}' must be an http(s) origin without a path.");
                settings[$"AllowedCorsOrigins:{i}"] = origin.GetLeftPart(UriPartial.Authority);
            }
        }
        if (Get("GCMS_LOG_LEVEL") is { } level)
        {
            if (level is not ("Verbose" or "Debug" or "Information" or "Warning" or "Error"))
                throw new InvalidOperationException("GCMS_LOG_LEVEL must be Verbose, Debug, Information, Warning or Error.");
            settings["Serilog:MinimumLevel:Default"] = level;
            settings["Logging:LogLevel:Default"] = level == "Verbose" ? "Trace" : level;
        }
        if (Get("GCMS_DATABASE_PROVIDER") is { } provider)
        {
            if (provider.Equals("InMemory", StringComparison.OrdinalIgnoreCase))
            {
                if (!environment.Equals("Development", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("GCMS_DATABASE_PROVIDER=InMemory is allowed only in Development.");
                settings["UseInMemoryDatabase"] = "true";
            }
            else if (provider.Equals("PostgreSql", StringComparison.OrdinalIgnoreCase)) settings["UseInMemoryDatabase"] = "false";
            else throw new InvalidOperationException("GCMS_DATABASE_PROVIDER must be PostgreSql or InMemory.");
        }
        if (Get("GCMS_DATA_PROTECTION_KEYS") is { } keys)
        {
            if (!Path.IsPathFullyQualified(keys)) throw new InvalidOperationException("GCMS_DATA_PROTECTION_KEYS must be an absolute path.");
            settings["DataProtection:KeyRingPath"] = keys;
        }
        if (Get("GCMS_JWT_ISSUER") is { } issuer) settings["Jwt:Issuer"] = issuer;
        if (Get("GCMS_JWT_AUDIENCE") is { } audience) settings["Jwt:Audience"] = audience;
        // Customer OTP / invoice SMS. The gateway API key is a secret: user-secrets or the protected service environment
        // (Sms__Http__ApiKey), never .env in Production. The Test provider is refused outside Development (Program.cs).
        if (Get("GCMS_SMS_PROVIDER") is { } smsProvider)
        {
            if (smsProvider is not ("None" or "Http" or "Test"))
                throw new InvalidOperationException("GCMS_SMS_PROVIDER must be None, Http or Test.");
            if (smsProvider == "Test" && !environment.Equals("Development", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("GCMS_SMS_PROVIDER=Test is allowed only in Development.");
            settings["Sms:Provider"] = smsProvider;
        }
        if (Get("GCMS_SMS_HTTP_URL") is { } smsUrl)
        {
            if (!Uri.TryCreate(smsUrl, UriKind.Absolute, out var smsUri) || smsUri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidOperationException("GCMS_SMS_HTTP_URL must be an https:// URL.");
            settings["Sms:Http:Url"] = smsUrl;
        }
        if (Get("GCMS_SMS_SENDER") is { } smsSender) settings["Sms:Http:Sender"] = smsSender;
        if (Get("GCMS_SMS_TEST_OUTBOX") is { } outbox)
        {
            if (!Path.IsPathFullyQualified(outbox)) throw new InvalidOperationException("GCMS_SMS_TEST_OUTBOX must be an absolute path.");
            settings["Sms:TestOutboxFile"] = outbox;
        }

        return new Translation(settings, overrides, new HostSettings(mode, host, ip, listen, httpsPort, httpPort));
    }

    /// <summary>
    /// After all configuration sources are combined: in LanCertificate mode the .env endpoint must equal the approval the
    /// Certificate Manager wrote. A difference is reported instead of starting on a different identity.
    /// </summary>
    internal static void ValidateAgainstApproval(IConfiguration configuration, HostSettings host)
    {
        if (host.Mode != LanCertificate) return;
        var approval = configuration.GetSection("LanTls");
        if (string.IsNullOrWhiteSpace(approval["Thumbprint"]))
            throw new InvalidOperationException("GCMS_TLS_MODE=LanCertificate needs an approved certificate binding (appsettings.LanTls.json). " +
                "Run the GCMS Server Certificate Manager (Generate and Configure) or Configure-GCMS.ps1.");
        static string Label(string? name) => (name ?? string.Empty).Split('.')[0];
        if (host.Host is { } wanted && !Label(wanted).Equals(Label(approval["Host"]), StringComparison.OrdinalIgnoreCase) &&
            !wanted.Equals(approval["ExpectedIp"], StringComparison.Ordinal))
            throw new InvalidOperationException($"Backend .env names the server '{wanted}', but the approved certificate binding is for '{approval["Host"]}'. " +
                "Change the endpoint with the Certificate Manager (Change endpoint) or Configure-GCMS.ps1; editing .env does not approve a new identity.");
        if (host.Ip is { } ip && !string.IsNullOrWhiteSpace(approval["ExpectedIp"]) && ip != approval["ExpectedIp"])
            throw new InvalidOperationException($"Backend .env selects {ip}, but the approved certificate binding is for {approval["ExpectedIp"]}. " +
                "Run Configure-GCMS.ps1 -Mode Lan to review the address; it starts the authorized Certificate Manager endpoint change when needed.");
        var approvedPort = int.TryParse(approval["Port"], out var p) ? p : 5022;
        if (host.HttpsPort != approvedPort)
            throw new InvalidOperationException($"Backend .env selects HTTPS port {host.HttpsPort}, but the approved binding uses {approvedPort}. Change it with the Certificate Manager.");
    }

    private static int? Port(string? text, string name)
    {
        if (text is null) return null;
        if (!int.TryParse(text, out var port) || port is < 1 or > 65535) throw new InvalidOperationException($"{name} must be a port between 1 and 65535.");
        return port;
    }
}
