using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Net.Http;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.Shared.DTOs;
using Moq;

namespace GamingCafe.Agent.Tests;

public class AckFallbackTests
{
    [Fact]
    public async Task HttpAcknowledgement_RetriesTransientErrorsWithFreshRequests()
    {
        using var handler = new SequenceHandler(HttpStatusCode.ServiceUnavailable, HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
        using var http = new HttpClient(handler);
        var config = new Mock<IAgentConfigurationStore>();
        config.SetupGet(store => store.Config).Returns(new AgentConfig { ServerHost = "station.test" });
        var client = new ApiClient(http, config.Object, NullLogger<ApiClient>.Instance);
        Assert.True(await client.AcknowledgeCommandAsync(new CommandAckDto(), "device-token"));
        Assert.Equal(3, handler.Attempts);
    }

    [Fact]
    public async Task HttpAcknowledgement_DoesNotRetryPermanentRejection()
    {
        using var handler = new SequenceHandler(HttpStatusCode.Unauthorized);
        using var http = new HttpClient(handler);
        var config = new Mock<IAgentConfigurationStore>();
        config.SetupGet(store => store.Config).Returns(new AgentConfig { ServerHost = "station.test" });
        var client = new ApiClient(http, config.Object, NullLogger<ApiClient>.Instance);
        Assert.False(await client.AcknowledgeCommandAsync(new CommandAckDto(), "device-token"));
        Assert.Equal(1, handler.Attempts);
    }

    private sealed class SequenceHandler(params HttpStatusCode[] responses) : HttpMessageHandler
    {
        public int Attempts { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/devices/commands/ack", request.RequestUri!.AbsolutePath);
            Assert.Equal("device-token", request.Headers.Authorization!.Parameter);
            return Task.FromResult(new HttpResponseMessage(responses[Attempts++]));
        }
    }
}
