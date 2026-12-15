using System;
using System.Text.Json;
using GamingCafe.LockScreen.Services;

namespace GamingCafe.Agent.Tests;

public class RemoteLaunchPayloadTests
{
    private static readonly Guid Game = Guid.Parse("7d4a2f2e-7a55-4c7b-9a43-0b7f4a7f9c11");

    [Theory]
    [InlineData("gameId")] // the server and the dashboard send this
    [InlineData("GameId")]
    public void TheGameIsReadFromThePayloadAsTheAgentForwardsIt(string property)
    {
        var sent = $"{{\"{property}\":\"{Game}\"}}";
        var forwarded = JsonSerializer.Serialize(JsonSerializer.Deserialize<JsonElement>(sent));

        Assert.Equal(Game, StandaloneGameLauncher.ReadRequestedGame(forwarded));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"gameId\":\"not-a-guid\"}")]
    public void APayloadNamingNoGameIsRefused(string? payload) =>
        Assert.Null(StandaloneGameLauncher.ReadRequestedGame(payload));
}
