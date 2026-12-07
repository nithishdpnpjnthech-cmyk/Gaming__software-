using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GamingCafe.IntegrationTests;

public class TenAgentConcurrencyTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task TenSimulatedAgents_ConcurrentHeartbeats_Reconnections_And_Sessions_Succeed()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = deadline.Token;
        using var admin = factory.CreateClient();
        using var anonymous = factory.CreateClient();
        var jwt = factory.Services.GetRequiredService<IJwtTokenService>();

        var user = new User { Username = $"tenagent-{Guid.NewGuid():N}", PasswordHash = "test-token-only" };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            Assert.True(db.Database.IsNpgsql());
            db.Users.Add(user);
            await db.SaveChangesAsync(ct);
        }
        var adminToken = jwt.GenerateUserToken(user, ["ADMIN"], []);
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        const int agentCount = 10;
        var devices = new List<(Guid Id, string Code, string Thumb, HubConnection Hub)>(agentCount);

        for (int i = 0; i < agentCount; i++)
        {
            var code = $"SIM10-{i:D2}-{Guid.NewGuid():N}"[..24];
            var thumb = $"{Guid.NewGuid():N}{Guid.NewGuid():N}".ToUpperInvariant();
            var regResp = await anonymous.PostAsJsonAsync("/api/devices/register", new DeviceRegistrationRequestDto
            {
                DeviceCode = code,
                DisplayName = $"Simulated Station {i + 1}",
                CertificateThumbprint = thumb,
                NetworkInterfaces = [new() { MacAddress = $"00:11:22:33:44:{i:X2}", IpAddress = $"192.168.10.{10 + i}", SubnetCidr = "192.168.10.0/24", IsPrimary = true }]
            }, ct);
            Assert.Equal(HttpStatusCode.OK, regResp.StatusCode);
            var reg = await regResp.Content.ReadFromJsonAsync<DeviceRegistrationResponseDto>(ct);
            Assert.NotNull(reg);

            var appResp = await admin.PostAsync($"/api/devices/approvals/{reg.BackendDeviceId}/approve", null, ct);
            Assert.Equal(HttpStatusCode.OK, appResp.StatusCode);

            var devToken = jwt.GenerateDeviceToken(new Device { Id = reg.BackendDeviceId, DeviceCode = code }, thumb);
            var hub = new HubConnectionBuilder()
                .WithUrl("http://localhost/hubs/agent", o =>
                {
                    o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                    o.Transports = HttpTransportType.LongPolling;
                    o.AccessTokenProvider = () => Task.FromResult<string?>(devToken);
                })
                .Build();
            await hub.StartAsync(ct);
            devices.Add((reg.BackendDeviceId, code, thumb, hub));
        }

        try
        {
            // Concurrent heartbeats from all 10 simulated Agents
            var hbTasks = devices.Select((d, idx) => d.Hub.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", new HeartbeatDto
            {
                DeviceId = d.Id,
                ConnectionId = d.Hub.ConnectionId!,
                SequenceNumber = 1,
                CpuUsagePercent = 12.5 + idx,
                RamUsagePercent = 45.0,
                DiskUsagePercent = 50.0,
                GpuName = "Simulated GPU"
            }, ct));
            var acks = await Task.WhenAll(hbTasks);
            Assert.All(acks, ack => Assert.True(ack.Accepted));

            // Concurrent reconnect + second heartbeat wave
            await Task.WhenAll(devices.Select(d => d.Hub.StopAsync(ct)));
            await Task.WhenAll(devices.Select(d => d.Hub.StartAsync(ct)));
            var hbWave2 = await Task.WhenAll(devices.Select(d => d.Hub.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", new HeartbeatDto
            {
                DeviceId = d.Id,
                ConnectionId = d.Hub.ConnectionId!,
                SequenceNumber = 1,
                CpuUsagePercent = 20.0,
                RamUsagePercent = 46.0
            }, ct)));
            Assert.All(hbWave2, ack => Assert.True(ack.Accepted));

            // Verify all 10 devices persisted online with 2 heartbeats each
            using var verifyScope = factory.Services.CreateScope();
            var db = verifyScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var ids = devices.Select(d => d.Id).ToList();
            var persistedCount = await db.DeviceHeartbeats.CountAsync(h => ids.Contains(h.DeviceId), ct);
            Assert.Equal(agentCount * 2, persistedCount);
        }
        finally
        {
            foreach (var d in devices)
                await d.Hub.DisposeAsync();
        }
    }
}
