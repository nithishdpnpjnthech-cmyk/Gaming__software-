using System.Text.Json;
using System.Text.Json.Nodes;

namespace GamingCafe.ClientAgent.Communication;

public sealed record CustomerRelayResult(int Status, string BodyJson);

/// <summary>
/// Relays the Lock Screen's customer sign-in requests to the server with this station's device token. Only the operations
/// below are allowed (no arbitrary URLs). The customer session token lives only in this process's memory: it is removed
/// from every reply to the Lock Screen and forgotten at logout or when the gaming session ends.
/// </summary>
public sealed class CustomerPortalRelay(IApiClient api, Func<string?> deviceToken)
{
    private static readonly IReadOnlyDictionary<string, (HttpMethod Method, string Path, bool NeedsSession)> Routes =
        new Dictionary<string, (HttpMethod, string, bool)>(StringComparer.Ordinal)
        {
            ["register"] = (HttpMethod.Post, "register", false),
            ["register_verify"] = (HttpMethod.Post, "register/verify", false),
            ["login"] = (HttpMethod.Post, "login", false),
            ["login_verify"] = (HttpMethod.Post, "login/verify", false),
            ["resend"] = (HttpMethod.Post, "otp/resend", false),
            ["recovery"] = (HttpMethod.Post, "recovery", false),
            ["recovery_complete"] = (HttpMethod.Post, "recovery/complete", false),
            ["me"] = (HttpMethod.Get, "me", true),
            ["logout"] = (HttpMethod.Post, "logout", true),
            ["offers"] = (HttpMethod.Get, "offers", true),
            ["start_session"] = (HttpMethod.Post, "sessions/start", true),
            ["activation_status"] = (HttpMethod.Post, "sessions/activation", false),
            ["extension_options"] = (HttpMethod.Get, "extension-options", true),
            ["extend_session"] = (HttpMethod.Post, "sessions/extend", true),
            ["bill"] = (HttpMethod.Get, "bill", true),
            ["menu"] = (HttpMethod.Get, "menu", true),
            ["menu_image"] = (HttpMethod.Post, "menu/image", true),
            ["food_order"] = (HttpMethod.Post, "food-orders", true),
            ["food_orders"] = (HttpMethod.Get, "food-orders", true),
        };

    public const int MaxBodyChars = 8 * 1024;
    private readonly object _gate = new();
    private string? _session;

    public bool SignedIn { get { lock (_gate) return _session != null; } }

    public async Task<CustomerRelayResult> HandleAsync(string? operation, string? bodyJson, CancellationToken ct = default)
    {
        if (operation is null || !Routes.TryGetValue(operation, out var route))
            return Error(400, "unsupported", "This action is not available.");
        if (bodyJson is { Length: > MaxBodyChars }) return Error(413, "too_large", "The request is too large.");
        if (bodyJson != null)
        {
            try { using var _ = JsonDocument.Parse(bodyJson); }
            catch (JsonException) { return Error(400, "invalid", "The request is not valid."); }
        }
        var token = deviceToken();
        if (string.IsNullOrEmpty(token)) return Error(503, "offline", "This PC is not connected to the server yet. Please ask at the counter.");
        string? session;
        lock (_gate) session = _session;
        if (route.NeedsSession && session is null) return Error(401, "signed_out", "Please sign in.");

        var (status, body) = await api.CustomerPortalAsync(route.Method, route.Path, route.Method == HttpMethod.Get ? null : bodyJson ?? "{}", token, session, ct);

        if (operation is "logout" || (operation == "me" && status == 401)) Forget();
        if (status == 200 && operation is "register_verify" or "login_verify") body = KeepSessionPrivate(body);
        return new CustomerRelayResult(status, body);
    }

    /// <summary>Signs the customer out on the server (best effort) and forgets the session (gaming session ended).</summary>
    public async Task SignOutAsync(CancellationToken ct = default)
    {
        string? session;
        lock (_gate) { session = _session; _session = null; }
        var token = deviceToken();
        if (session != null && !string.IsNullOrEmpty(token))
        {
            try { await api.CustomerPortalAsync(HttpMethod.Post, "logout", "{}", token, session, ct); } catch (OperationCanceledException) { }
        }
    }

    public void Forget() { lock (_gate) _session = null; }

    private string KeepSessionPrivate(string body)
    {
        try
        {
            if (JsonNode.Parse(body) is not JsonObject json) return body;
            if (json["sessionToken"]?.GetValue<string>() is { Length: > 0 } token) lock (_gate) _session = token;
            json.Remove("sessionToken");
            return json.ToJsonString();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return "{}"; }
    }

    private static CustomerRelayResult Error(int status, string code, string message) =>
        new(status, JsonSerializer.Serialize(new { code, message }));
}
