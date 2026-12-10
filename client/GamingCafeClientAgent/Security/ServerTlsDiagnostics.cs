using System;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace GamingCafe.ClientAgent.Security;

public sealed record HttpsProbeResult(
    bool Reachable,
    bool CertificateValid,
    string UserMessage,
    string? Thumbprint = null,
    string? Subject = null,
    DateTimeOffset? ExpiresAtUtc = null);

public static class ServerTlsDiagnostics
{
    public static string TranslateConnectionException(Exception ex)
    {
        for (var current = ex; current != null; current = current.InnerException)
        {
            if (current is AuthenticationException authEx)
            {
                var msg = authEx.Message;
                if (msg.Contains("RemoteCertificateNameMismatch", StringComparison.OrdinalIgnoreCase) ||
                    msg.Contains("name", StringComparison.OrdinalIgnoreCase) && msg.Contains("mismatch", StringComparison.OrdinalIgnoreCase))
                    return "The server's security certificate does not match its current IP address or hostname. Update or regenerate the LAN certificate on the server.";

                if (msg.Contains("UntrustedRoot", StringComparison.OrdinalIgnoreCase) ||
                    msg.Contains("PartialChain", StringComparison.OrdinalIgnoreCase) ||
                    msg.Contains("remote certificate is invalid", StringComparison.OrdinalIgnoreCase))
                    return "This PC does not trust the server's LAN security certificate yet. Install the server's public trust certificate or re-run Client Setup.";

                if (msg.Contains("NotTimeValid", StringComparison.OrdinalIgnoreCase) ||
                    msg.Contains("expired", StringComparison.OrdinalIgnoreCase))
                    return "The server's security certificate is expired or this PC's clock is incorrect. Check the PC clock and renew the server certificate.";

                return "Secure TLS handshake with the server failed. Verify the server HTTPS certificate and trust settings.";
            }

            if (current is SocketException sockEx)
            {
                return sockEx.SocketErrorCode switch
                {
                    SocketError.ConnectionRefused => "The server refused the connection. Verify the GCMS Server service is running on the configured port.",
                    SocketError.TimedOut => "Connection to the server timed out. Check network connectivity and server firewall rules.",
                    SocketError.HostNotFound or SocketError.NoData => "Could not resolve the server hostname. Verify DNS or switch to the server's LAN IP address.",
                    SocketError.NetworkUnreachable or SocketError.HostUnreachable => "The server is unreachable on the local network. Check cables, Wi-Fi, or router status.",
                    _ => "Unable to establish a network connection to the server."
                };
            }

            if (current is HttpRequestException httpEx && httpEx.StatusCode is { } statusCode)
            {
                return statusCode switch
                {
                    HttpStatusCode.Unauthorized => "The server rejected this PC's authentication credentials.",
                    HttpStatusCode.Forbidden => "This PC is not authorized to perform the requested action.",
                    HttpStatusCode.TooManyRequests => "Too many connection attempts were made. Waiting briefly before retrying.",
                    _ => $"The server returned an unexpected HTTP response ({(int)statusCode})."
                };
            }
        }

        return "Unable to reach the server securely right now. Retrying automatically.";
    }

    public static async Task<HttpsProbeResult> ProbeHttpsAsync(string serverBaseUrl, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(serverBaseUrl?.TrimEnd('/') + "/api/health", UriKind.Absolute, out var probeUri) ||
            probeUri.Scheme != Uri.UriSchemeHttps)
        {
            return new HttpsProbeResult(false, false, "Configure a valid HTTPS server address first.");
        }

        string? thumbprint = null;
        string? subject = null;
        DateTimeOffset? expiresAt = null;
        SslPolicyErrors policyErrors = SslPolicyErrors.None;

        using var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (req, cert, chain, errors) =>
            {
                policyErrors = errors;
                if (cert != null)
                {
                    thumbprint = cert.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);
                    subject = cert.Subject;
                    expiresAt = new DateTimeOffset(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero);
                }
                // Strict validation: never bypass TLS errors!
                return errors == SslPolicyErrors.None;
            }
        };

        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(6) };
        try
        {
            using var response = await client.GetAsync(probeUri, ct);
            if (!response.IsSuccessStatusCode)
            {
                return new HttpsProbeResult(true, true, $"Server responded with status {(int)response.StatusCode}.",
                    thumbprint, subject, expiresAt);
            }
            return new HttpsProbeResult(true, true, "HTTPS connection and server certificate verified cleanly.",
                thumbprint, subject, expiresAt);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            var friendly = policyErrors switch
            {
                var e when (e & SslPolicyErrors.RemoteCertificateNameMismatch) != 0 =>
                    "The server certificate SAN does not include this server address or hostname.",
                var e when (e & SslPolicyErrors.RemoteCertificateChainErrors) != 0 =>
                    "The server's LAN Root CA is not installed in this PC's Trusted Root store.",
                _ => TranslateConnectionException(ex)
            };
            return new HttpsProbeResult(false, false, friendly, thumbprint, subject, expiresAt);
        }
    }
}
