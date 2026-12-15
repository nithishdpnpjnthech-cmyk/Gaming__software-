using System.Net;
using System.Net.Sockets;

namespace GamingCafe.Api.Services;

/// <summary>
/// Sends Wake-on-LAN magic packets from the café server. A sleeping or powered-off PC cannot
/// receive a SignalR command, so WAKE is the one command the server performs itself.
/// </summary>
public interface IWakeOnLanSender
{
    /// <summary>Sends one magic packet per target and returns how many were sent.</summary>
    Task<int> SendAsync(IReadOnlyList<WakeOnLanTarget> targets, CancellationToken ct = default);
}

/// <param name="MacAddress">MAC as reported by the agent, e.g. AA:BB:CC:DD:EE:FF.</param>
/// <param name="SubnetCidr">The PC's address and prefix as reported by the agent, e.g. 192.168.1.20/24.</param>
public sealed record WakeOnLanTarget(string MacAddress, string? SubnetCidr);

public static class WakeOnLanPacket
{
    public const int Port = 9;

    /// <summary>Parses a 12-hex-digit MAC with optional ':' or '-' separators.</summary>
    public static byte[]? ParseMac(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac)) return null;
        var hex = mac.Replace(":", "").Replace("-", "").Trim();
        if (hex.Length != 12 || !hex.All(Uri.IsHexDigit)) return null;
        var bytes = Convert.FromHexString(hex);
        // An all-zero or broadcast MAC can never identify a real adapter.
        return bytes.All(b => b == 0) || bytes.All(b => b == 0xFF) ? null : bytes;
    }

    /// <summary>6 x 0xFF followed by the MAC repeated 16 times (102 bytes).</summary>
    public static byte[] Build(byte[] mac)
    {
        var packet = new byte[6 + 16 * 6];
        for (int i = 0; i < 6; i++) packet[i] = 0xFF;
        for (int i = 0; i < 16; i++) Buffer.BlockCopy(mac, 0, packet, 6 + i * 6, 6);
        return packet;
    }

    /// <summary>Directed broadcast for an IPv4 "address/prefix", e.g. 192.168.1.20/24 -> 192.168.1.255.</summary>
    public static IPAddress? DirectedBroadcast(string? subnetCidr)
    {
        if (string.IsNullOrWhiteSpace(subnetCidr)) return null;
        var parts = subnetCidr.Split('/');
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var ip) || ip.AddressFamily != AddressFamily.InterNetwork
            || !int.TryParse(parts[1], out var prefix) || prefix is < 1 or > 30) return null;
        uint address = (uint)IPAddress.NetworkToHostOrder(BitConverter.ToInt32(ip.GetAddressBytes(), 0));
        uint hostMask = prefix == 32 ? 0u : uint.MaxValue >> prefix;
        uint broadcast = address | hostMask;
        return new IPAddress(BitConverter.GetBytes(IPAddress.HostToNetworkOrder((int)broadcast)));
    }
}

public sealed class UdpWakeOnLanSender : IWakeOnLanSender
{
    private readonly ILogger<UdpWakeOnLanSender> _logger;
    public UdpWakeOnLanSender(ILogger<UdpWakeOnLanSender> logger) => _logger = logger;

    public async Task<int> SendAsync(IReadOnlyList<WakeOnLanTarget> targets, CancellationToken ct = default)
    {
        int sent = 0;
        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        foreach (var target in targets)
        {
            var mac = WakeOnLanPacket.ParseMac(target.MacAddress);
            if (mac == null) continue;
            var packet = WakeOnLanPacket.Build(mac);
            var destinations = new List<IPAddress> { IPAddress.Broadcast };
            var directed = WakeOnLanPacket.DirectedBroadcast(target.SubnetCidr);
            if (directed != null) destinations.Add(directed);
            bool any = false;
            foreach (var destination in destinations)
            {
                try
                {
                    await udp.SendAsync(packet, new IPEndPoint(destination, WakeOnLanPacket.Port), ct);
                    any = true;
                }
                catch (SocketException ex)
                {
                    _logger.LogWarning("Wake-on-LAN packet for {Mac} to {Destination} failed: {Error}", target.MacAddress, destination, ex.SocketErrorCode);
                }
            }
            if (any) sent++;
        }
        return sent;
    }
}
