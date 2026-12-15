using GamingCafe.ClientAgent.Agent;
using Microsoft.AspNetCore.SignalR.Client;

namespace GamingCafe.Agent.Tests;

public sealed class ServerReconnectDelayTests
{
    [Fact]
    public void APcNeverWaitsMoreThanTenSecondsToFindItsServerAgain()
    {
        var wait = 5;
        for (var attempt = 0; attempt < 20; attempt++)
        {
            wait = DeviceEnrollmentService.NextPollSeconds(wait);
            Assert.InRange(wait, 5, 10);
        }
    }

    [Fact]
    public async Task APcPingsWellInsideTheServersFifteenSecondLimit_WhateverItsHeartbeatInterval()
    {
        await using var connection = AgentWorkerService.BuildHubConnection("https://localhost:5022/hubs/agent", () => Task.FromResult<string?>(null));
        Assert.InRange(connection.KeepAliveInterval, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(7.5));
    }
}
