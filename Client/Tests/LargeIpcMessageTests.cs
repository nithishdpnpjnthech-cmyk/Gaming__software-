using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.LockScreen.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GamingCafe.Agent.Tests;

/// <summary>Game covers (and later food photos) make Agent-to-Lock Screen messages far larger than one IPC frame.</summary>
public sealed class LargeIpcMessageTests
{
    private static List<ApprovedGameLaunchDto> CatalogWithCovers(int games, int artworkChars) =>
        Enumerable.Range(0, games).Select(i => new ApprovedGameLaunchDto
        {
            GameId = Guid.NewGuid(), Title = $"Game {i}", Category = "Racing", ExecutablePath = @"C:\Games\g.exe",
            ArtworkDataUri = "data:image/png;base64," + new string((char)('A' + i % 26), artworkChars),
        }).ToList();

    [Fact]
    public async Task A_catalog_with_large_cover_art_reaches_the_lock_screen_without_dropping_the_connection()
    {
        var pipe = $"gcms-large-{Guid.NewGuid():N}";
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipe, serviceSession: false);
        using var client = new LockScreenIpcClient(pipe);
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drops = 0;
        client.OnConnectionChanged += up => { if (up) connected.TrySetResult(); else drops++; };
        var received = new TaskCompletionSource<LockScreenIpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.OnMessageReceived += m => { if (m.MessageType == "GAME_CATALOG") received.TrySetResult(m); };
        server.Start();
        client.Start();
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);

        var games = CatalogWithCovers(6, 200_000);          // about 1.2 MB in one message
        await server.BroadcastMessageAsync("GAME_CATALOG", games);

        var message = await received.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var roundTrip = JsonSerializer.Deserialize<List<ApprovedGameLaunchDto>>(message.PayloadJson!)!;
        roundTrip.Should().HaveCount(6);
        roundTrip.Should().OnlyContain(g => g.ArtworkDataUri!.Length == 200_000 + "data:image/png;base64,".Length);
        drops.Should().Be(0, "a large message must not drop the pipe (the Agent re-locks the PC when it does)");
    }

    [Fact]
    public async Task A_restarted_lock_screen_gets_the_large_catalog_again_and_an_unchanged_refresh_is_not_resent()
    {
        var pipe = $"gcms-large-{Guid.NewGuid():N}";
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipe, serviceSession: false);
        var games = CatalogWithCovers(3, 100_000);
        server.Start();
        await server.BroadcastMessageAsync("GAME_CATALOG", games);   // before any Lock Screen is connected

        using var client = new LockScreenIpcClient(pipe);
        var count = 0;
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.OnMessageReceived += m => { if (m.MessageType == "GAME_CATALOG") { count++; first.TrySetResult(); } };
        client.Start();
        await first.Task.WaitAsync(TimeSpan.FromSeconds(15));        // replayed on connect

        await server.BroadcastMessageAsync("GAME_CATALOG", games);   // unchanged five-minute refresh
        await server.BroadcastMessageAsync("GAME_CATALOG", games);
        await Task.Delay(500);
        count.Should().Be(1);
    }

    [Fact]
    public void Only_a_complete_in_order_sequence_is_reassembled()
    {
        var message = JsonSerializer.Serialize(new LockScreenIpcMessage { MessageType = "GAME_CATALOG", PayloadJson = new string('x', 40_000) });
        var frames = IpcChunking.Frames(message).ToList();
        frames.Should().HaveCountGreaterThan(3).And.OnlyContain(f => f.Length < LockScreenIpcClient.MaxMessageBytes);
        LockScreenIpcMessage Read(string frame) => JsonSerializer.Deserialize<LockScreenIpcMessage>(frame)!;

        var assembler = new IpcChunkAssembler();
        frames.Take(frames.Count - 1).Select(f => assembler.Add(Read(f))).Should().OnlyContain(m => m == null);
        assembler.Add(Read(frames[^1]))!.PayloadJson.Should().HaveLength(40_000);

        assembler.Add(Read(frames[1])).Should().BeNull("the first chunk is missing");
        assembler.Add(Read(frames[0]));
        assembler.Add(Read(frames[2])).Should().BeNull("a skipped chunk discards the message");
        assembler.Add(new LockScreenIpcMessage { MessageType = IpcChunking.MessageType, PayloadJson = "abc:0:999999:zzzz" }).Should().BeNull();
        assembler.Add(new LockScreenIpcMessage { MessageType = IpcChunking.MessageType, PayloadJson = "abc:0:1:!!!not-base64" }).Should().BeNull();

        IpcChunking.Frames("{\"MessageType\":\"LOCK\"}").Should().ContainSingle("small messages are not chunked");
    }
}
