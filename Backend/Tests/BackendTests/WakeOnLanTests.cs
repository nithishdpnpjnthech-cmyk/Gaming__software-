using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using Xunit;

namespace GamingCafe.Api.Tests;

public class WakeOnLanTests
{
    private sealed class RecordingSender : IWakeOnLanSender
    {
        public List<WakeOnLanTarget> Targets { get; } = new();
        public Task<int> SendAsync(IReadOnlyList<WakeOnLanTarget> targets, CancellationToken ct = default)
        {
            Targets.AddRange(targets);
            return Task.FromResult(targets.Count);
        }
    }

    [Fact]
    public void MagicPacket_IsSixFFBytesThenTheMacSixteenTimes()
    {
        var mac = WakeOnLanPacket.ParseMac("AA:BB:CC:DD:EE:01")!;
        var packet = WakeOnLanPacket.Build(mac);
        packet.Should().HaveCount(102);
        packet[..6].Should().AllBeEquivalentTo((byte)0xFF);
        for (int i = 0; i < 16; i++) packet[(6 + i * 6)..(12 + i * 6)].Should().Equal(mac);
    }

    [Theory]
    [InlineData("AA-BB-CC-DD-EE-01", true)]
    [InlineData("aabbccddee01", true)]
    [InlineData("00:00:00:00:00:00", false)]
    [InlineData("FF:FF:FF:FF:FF:FF", false)]
    [InlineData("not-a-mac", false)]
    [InlineData("", false)]
    public void ParseMac_AcceptsOnlyRealAdapterAddresses(string mac, bool valid)
        => (WakeOnLanPacket.ParseMac(mac) != null).Should().Be(valid);

    [Theory]
    [InlineData("192.168.1.20/24", "192.168.1.255")]
    [InlineData("10.0.5.9/16", "10.0.255.255")]
    [InlineData("172.16.3.4/23", "172.16.3.255")]
    [InlineData("192.168.1.20", null)]
    [InlineData("fe80::1/64", null)]
    public void DirectedBroadcast_IsComputedFromTheReportedSubnet(string cidr, string? expected)
        => WakeOnLanPacket.DirectedBroadcast(cidr)?.ToString().Should().Be(expected);

    private static async Task<(GamingCafeDbContext Db, Guid DeviceId)> SeedAsync(params DeviceNetworkInterface[] nics)
    {
        var db = new GamingCafeDbContext(new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var deviceId = Guid.NewGuid();
        db.Devices.Add(new Device { Id = deviceId, DeviceCode = "PC-01", DisplayName = "PC 01", RegistrationStatus = RegistrationStatuses.Approved });
        foreach (var nic in nics) { nic.DeviceId = deviceId; db.DeviceNetworkInterfaces.Add(nic); }
        await db.SaveChangesAsync();
        return (db, deviceId);
    }

    [Fact]
    public async Task Wake_IsSentByTheServer_AndAwaitsTheDeviceReconnecting()
    {
        var (db, deviceId) = await SeedAsync(
            new DeviceNetworkInterface { MacAddress = "AA:BB:CC:DD:EE:01", SubnetCidr = "192.168.1.20/24", IsPrimary = true },
            new DeviceNetworkInterface { MacAddress = "00:00:00:00:00:00" });
        var sender = new RecordingSender();
        var service = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db), wakeOnLan: sender);

        var command = await service.DispatchCommandAsync(deviceId, Guid.NewGuid(), CommandTypes.Wake, "Open for the day");

        sender.Targets.Should().ContainSingle().Which.MacAddress.Should().Be("AA:BB:CC:DD:EE:01");
        var stored = await db.DeviceCommands.FindAsync(command!.Id);
        // A sent packet does not prove the PC woke up: the command stays DISPATCHED until the device reconnects.
        stored!.CommandStatus.Should().Be("DISPATCHED");
        stored.CompletedAt.Should().BeNull();
        stored.ErrorMessage.Should().Contain("awaiting device reconnection");
        (await db.DeviceCommandLogs.CountAsync(l => l.CommandId == command.Id && l.EventType == "DISPATCHED")).Should().Be(1);
        (await db.AuditLogs.CountAsync(a => a.Action == "COMMAND_DISPATCHED")).Should().Be(1);
    }

    [Fact]
    public async Task Wake_WithoutAnyMacOnRecord_FailsWithAClearReason()
    {
        var (db, deviceId) = await SeedAsync();
        var sender = new RecordingSender();
        var service = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db), wakeOnLan: sender);

        var command = await service.DispatchCommandAsync(deviceId, Guid.NewGuid(), CommandTypes.Wake, null);

        sender.Targets.Should().BeEmpty();
        var stored = await db.DeviceCommands.FindAsync(command!.Id);
        stored!.CommandStatus.Should().Be("FAILED");
        stored.ErrorMessage.Should().Be("No Wake-on-LAN-enabled network interface is configured.");
    }

    [Fact]
    public async Task Wake_WithoutASender_FailsInsteadOfWaitingForever()
    {
        var (db, deviceId) = await SeedAsync(new DeviceNetworkInterface { MacAddress = "AA:BB:CC:DD:EE:01" });
        var service = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db), new LogRepository(db));

        var command = await service.DispatchCommandAsync(deviceId, Guid.NewGuid(), CommandTypes.Wake, null);

        (await db.DeviceCommands.FindAsync(command!.Id))!.CommandStatus.Should().Be("FAILED");
    }
}
