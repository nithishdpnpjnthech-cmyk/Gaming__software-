using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace GamingCafe.ClientAgent.Communication;

/// <summary>
/// Connects to the server address by address, IPv4 first, with a short timeout per address. A server hostname commonly
/// resolves to IPv6 addresses before its IPv4 address (observed on PC1: three IPv6 entries, then 172.20.10.3), while the
/// GCMS firewall rule admits the IPv4 LAN only. Trying addresses in resolver order then spends the whole request timeout on
/// silently dropped IPv6 attempts and the Agent never connects. TLS is unaffected: the certificate is still validated against
/// the configured hostname.
/// </summary>
public static class LanConnector
{
    internal static readonly TimeSpan PerAddressTimeout = TimeSpan.FromSeconds(4);

    public static SocketsHttpHandler CreateHandler() => new()
    {
        ConnectCallback = ConnectAsync,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AllowAutoRedirect = false,
    };

    internal static IReadOnlyList<IPAddress> Order(IEnumerable<IPAddress> addresses) =>
        addresses.Where(a => a.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
            .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).ToArray();

    internal static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var endpoint = context.DnsEndPoint;
        var addresses = IPAddress.TryParse(endpoint.Host, out var literal)
            ? new[] { literal }
            : Order(await Dns.GetHostAddressesAsync(endpoint.Host, cancellationToken));
        if (addresses.Count == 0) throw new HttpRequestException($"'{endpoint.Host}' did not resolve to an IP address.");
        Exception? last = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attempt.CancelAfter(PerAddressTimeout);
                await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), attempt.Token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                socket.Dispose();
                last = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        throw new HttpRequestException($"Could not connect to {endpoint.Host}:{endpoint.Port} on any of its addresses ({string.Join(", ", addresses)}).", last);
    }
}
