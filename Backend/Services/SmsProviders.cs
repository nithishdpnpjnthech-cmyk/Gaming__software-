using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;

namespace GamingCafe.Api.Services;

public sealed record SmsSendResult(bool Accepted, string? ProviderMessageId, string? Error);

/// <summary>
/// Outbound SMS (customer OTP, invoice links). "Accepted" means the provider accepted the message, not that the phone
/// received it: delivery is only confirmed by a provider delivery report.
/// </summary>
public interface ISmsSender
{
    string ProviderName { get; }
    bool IsTestProvider { get; }
    Task<SmsSendResult> SendAsync(string mobileE164, string message, CancellationToken ct = default);
}

/// <summary>Default: no provider configured. Sending fails with a clear message (never pretends to send).</summary>
public sealed class DisabledSmsSender : ISmsSender
{
    public string ProviderName => "None";
    public bool IsTestProvider => false;
    public Task<SmsSendResult> SendAsync(string mobileE164, string message, CancellationToken ct = default) =>
        Task.FromResult(new SmsSendResult(false, null, "No SMS provider is configured (Sms:Provider). An administrator must configure one."));
}

/// <summary>
/// Development and automated tests only: keeps the last messages in memory so tests (and a developer, through the
/// optional local file) can read the OTP. Program.cs refuses to start with this provider outside Development, so it can
/// never be an OTP bypass in production. It has no HTTP endpoint.
/// </summary>
public sealed class TestSmsSender(string? outboxFile = null) : ISmsSender
{
    private readonly ConcurrentQueue<(string Mobile, string Message, DateTime AtUtc)> _sent = new();
    public string ProviderName => "Test";
    public bool IsTestProvider => true;
    public IReadOnlyList<(string Mobile, string Message, DateTime AtUtc)> Sent => _sent.ToArray();

    public string? LastMessageTo(string mobileE164) =>
        _sent.Where(m => m.Mobile == mobileE164).Select(m => m.Message).LastOrDefault();

    public Task<SmsSendResult> SendAsync(string mobileE164, string message, CancellationToken ct = default)
    {
        _sent.Enqueue((mobileE164, message, DateTime.UtcNow));
        while (_sent.Count > 500 && _sent.TryDequeue(out _)) { }
        if (!string.IsNullOrWhiteSpace(outboxFile))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outboxFile))!);
            File.AppendAllText(outboxFile, $"{DateTime.UtcNow:o}\t{mobileE164}\t{message}{Environment.NewLine}");
        }
        return Task.FromResult(new SmsSendResult(true, "test-" + Guid.NewGuid().ToString("N"), null));
    }
}

/// <summary>
/// Generic HTTPS SMS gateway adapter: POSTs {to, from, message} as JSON with a bearer API key to Sms:Http:Url. Most
/// gateways (or a small relay in front of them) accept this shape. Real delivery must be verified with the chosen
/// provider before production use.
/// </summary>
public sealed class HttpSmsSender(HttpClient http, string url, string apiKey, string? sender) : ISmsSender
{
    public string ProviderName => "Http";
    public bool IsTestProvider => false;

    public async Task<SmsSendResult> SendAsync(string mobileE164, string message, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(new { to = mobileE164, from = sender, message }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        try
        {
            using var response = await http.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            return response.IsSuccessStatusCode
                ? new SmsSendResult(true, body.Length > 200 ? body[..200] : body, null)
                : new SmsSendResult(false, null, $"SMS gateway returned HTTP {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new SmsSendResult(false, null, "The SMS gateway could not be reached.");
        }
    }
}

/// <summary>HMAC of short secrets (OTP codes, enrollment codes) with a purpose-specific key derived from Jwt:SecretKey.</summary>
public sealed class SecretCodeHasher(Microsoft.Extensions.Configuration.IConfiguration configuration)
{
    private byte[] Key(string purpose)
    {
        var secret = configuration["Jwt:SecretKey"];
        if (string.IsNullOrWhiteSpace(secret)) throw new InvalidOperationException("Jwt:SecretKey is not configured.");
        return HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes("GCMS/" + purpose + "/v1"));
    }

    public string Hash(string purpose, string value) =>
        Convert.ToHexString(HMACSHA256.HashData(Key(purpose), Encoding.UTF8.GetBytes(value)));

    public bool Matches(string purpose, string value, string expectedHex)
    {
        byte[] expected;
        try { expected = Convert.FromHexString(expectedHex); } catch (FormatException) { return false; }
        return CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(Key(purpose), Encoding.UTF8.GetBytes(value)), expected);
    }
}
