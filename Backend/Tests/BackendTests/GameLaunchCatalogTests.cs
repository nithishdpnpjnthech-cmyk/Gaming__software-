using FluentAssertions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Tests;

public sealed class GameLaunchCatalogTests
{
    [Fact]
    public async Task StoresOnlyPerStationApprovedLocalExecutableConfiguration()
    {
        await using var db = new GamingCafeDbContext(new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase($"games-{Guid.NewGuid():N}").Options);
        var station = new Device { Id = Guid.NewGuid(), DeviceCode = "GAME-01", DisplayName = "Game PC", RegistrationStatus = "APPROVED" };
        db.Devices.Add(station);
        await db.SaveChangesAsync();
        var service = new GameLibraryService(db);

        var game = await service.CreateGameAsync("Local Racer", "Racing", null, true, [station.Id], Guid.NewGuid(),
            [new GameDeviceLaunch(station.Id, @"D:\\Games\\Local Racer\\racer.exe", @"D:\\Games\\Local Racer", ["-windowed"])]);

        var assignment = game.SupportedDevices.Should().ContainSingle().Subject;
        assignment.ExecutablePath.Should().Be(@"D:\\Games\\Local Racer\\racer.exe");
        assignment.WorkingDirectory.Should().Be(@"D:\\Games\\Local Racer");
        assignment.LaunchArgumentsJson.Should().Contain("-windowed");

        await FluentActions.Invoking(() => service.UpdateGameAsync(game.Id, game.Title, game.Category, null, true, [station.Id], Guid.NewGuid(),
            [new GameDeviceLaunch(station.Id, @"\\\\server\\share\\unsafe.exe", null, [])]))
            .Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task RejectsAssignmentsToMissingOrUnapprovedStationsInsteadOfSilentlyDroppingThem()
    {
        await using var db = new GamingCafeDbContext(new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase($"games-{Guid.NewGuid():N}").Options);
        var pendingStation = new Device { Id = Guid.NewGuid(), DeviceCode = "PENDING-01", DisplayName = "Pending PC", RegistrationStatus = "PENDING" };
        db.Devices.Add(pendingStation);
        await db.SaveChangesAsync();
        var service = new GameLibraryService(db);

        await FluentActions.Invoking(() => service.CreateGameAsync("Safe title", "FPS", null, true,
            [pendingStation.Id], Guid.NewGuid())).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => service.CreateGameAsync("Safe title", "FPS", null, true,
            [Guid.NewGuid()], Guid.NewGuid())).Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task AcceptsOnlyBoundedRasterArtworkData()
    {
        await using var db = new GamingCafeDbContext(new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase($"games-{Guid.NewGuid():N}").Options);
        var service = new GameLibraryService(db);
        const string png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAAB";

        var game = await service.CreateGameAsync("Artwork game", "Arcade", null, true, [], Guid.NewGuid(), artworkDataUri: png);
        game.ArtworkDataUri.Should().Be(png);
        await FluentActions.Invoking(() => service.UpdateGameAsync(game.Id, game.Title, game.Category, null, true, [], Guid.NewGuid(), artworkDataUri: "data:image/png;base64,MTIzNDU2Nzg5MDEyMzQ1Ng=="))
            .Should().ThrowAsync<ArgumentException>();
    }
}
