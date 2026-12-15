using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.ClientAgent.Communication;
using Xunit;

namespace GamingCafe.Agent.Tests;

/// <summary>IPv4-first connection: the server hostname resolved to IPv6 first while the server and firewall serve IPv4.</summary>
public class LanConnectorTests
{
    [Fact]
    public void IPv4AddressesAreTriedFirst_KeepingTheirOrder()
    {
        var ordered = LanConnector.Order([IPAddress.Parse("fe80::1"), IPAddress.Parse("2409::1"), IPAddress.Parse("172.20.10.3"), IPAddress.Parse("172.25.48.1")]);
        ordered.Should().Equal(IPAddress.Parse("172.20.10.3"), IPAddress.Parse("172.25.48.1"), IPAddress.Parse("fe80::1"), IPAddress.Parse("2409::1"));
    }

    [Fact]
    public async Task AHostnameThatResolvesToIPv6First_ReachesAnIPv4OnlyServer()
    {
        // "localhost" resolves to ::1 before 127.0.0.1; this listener accepts IPv4 only, like the former LAN listener.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var buffer = new byte[2048];
            _ = await stream.ReadAsync(buffer);
            var body = "ok";
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"));
        });
        try
        {
            using var http = new HttpClient(LanConnector.CreateHandler()) { Timeout = TimeSpan.FromSeconds(10) };
            (await http.GetStringAsync($"http://localhost:{port}/")).Should().Be("ok");
            await server;
        }
        finally { listener.Stop(); }
    }
}
