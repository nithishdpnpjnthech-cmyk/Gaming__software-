using FluentAssertions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Tests;

public class DevicePresenceRepositoryTests
{
    private static GamingCafeDbContext CreateDb() => new(new DbContextOptionsBuilder<GamingCafeDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Fact]
    public async Task HeartbeatRefreshDoesNotRewritePowerStateChangeTimestamp()
    {
        await using var db = CreateDb();
        var repository = new DeviceRepository(db);
        var deviceId = Guid.NewGuid();
        var changedAt = DateTime.UtcNow.AddMinutes(-1);

        await repository.UpdateDeviceStatusAsync(new DeviceStatus
        {
            DeviceId = deviceId,
            LastSeenAt = changedAt,
            ReportedPowerState = "ON",
            LastStatusChangeAt = changedAt
        });
        await repository.UpdateDeviceStatusAsync(new DeviceStatus
        {
            DeviceId = deviceId,
            LastSeenAt = DateTime.UtcNow,
            ReportedPowerState = "ON",
            LastStatusChangeAt = DateTime.UtcNow
        });

        var saved = await db.DeviceStatuses.SingleAsync();
        saved.LastStatusChangeAt.Should().Be(changedAt);
        saved.LastSeenAt.Should().NotBeNull();
        saved.LastSeenAt!.Value.Should().BeAfter(changedAt);
    }

    [Fact]
    public async Task NetworkInterfaceReportsAreMergedByDeviceAndMacAddress()
    {
        await using var db = CreateDb();
        var repository = new DeviceRepository(db);
        var deviceId = Guid.NewGuid();

        await repository.AddNetworkInterfacesAsync([
            new DeviceNetworkInterface { DeviceId = deviceId, MacAddress = "00:11:22:33:44:55", InterfaceName = "Ethernet", IpAddress = "10.0.0.20" },
            new DeviceNetworkInterface { DeviceId = deviceId, MacAddress = "00:11:22:33:44:66", InterfaceName = "Wi-Fi", IpAddress = "10.0.0.21" }
        ]);
        await repository.AddNetworkInterfacesAsync([
            new DeviceNetworkInterface { DeviceId = deviceId, MacAddress = "00:11:22:33:44:55", InterfaceName = "Ethernet 2", IpAddress = "10.0.0.22" },
            new DeviceNetworkInterface { DeviceId = deviceId, MacAddress = "00:11:22:33:44:77", InterfaceName = "USB", IpAddress = "10.0.0.23" }
        ]);

        var interfaces = await db.DeviceNetworkInterfaces.OrderBy(x => x.MacAddress).ToListAsync();
        interfaces.Should().HaveCount(3);
        interfaces.Single(x => x.MacAddress == "00:11:22:33:44:55").InterfaceName.Should().Be("Ethernet 2");
        interfaces.Single(x => x.MacAddress == "00:11:22:33:44:55").IpAddress.Should().Be("10.0.0.22");
    }

    [Fact]
    public async Task HeartbeatMacInAnotherFormatUpdatesTheRegisteredInterfaceInsteadOfInsertingAgain()
    {
        await using var db = CreateDb();
        var repository = new DeviceRepository(db);
        var deviceId = Guid.NewGuid();

        await repository.AddNetworkInterfacesAsync([
            new DeviceNetworkInterface { DeviceId = deviceId, MacAddress = "02:00:00:AA:BB:CC", InterfaceName = "Ethernet", IpAddress = "10.0.0.20" }
        ]);
        await repository.AddNetworkInterfacesAsync([
            new DeviceNetworkInterface { DeviceId = deviceId, MacAddress = "02-00-00-aa-bb-cc", InterfaceName = "Ethernet", IpAddress = "10.0.0.30" },
            new DeviceNetworkInterface { DeviceId = deviceId, MacAddress = "0200.00aa.bbcc", InterfaceName = "Ethernet", IpAddress = "10.0.0.31" }
        ]);

        var saved = await db.DeviceNetworkInterfaces.SingleAsync();
        saved.MacAddress.Should().Be("02:00:00:AA:BB:CC");
        saved.IpAddress.Should().Be("10.0.0.31");
    }

    [Fact]
    public async Task MalformedMacIsSkippedWithoutFailingTheOtherInterfaces()
    {
        await using var db = CreateDb();
        var repository = new DeviceRepository(db);
        var deviceId = Guid.NewGuid();

        await repository.AddNetworkInterfacesAsync([
            new DeviceNetworkInterface { DeviceId = deviceId, MacAddress = "not-a-mac", InterfaceName = "Virtual" },
            new DeviceNetworkInterface { DeviceId = deviceId, MacAddress = "", InterfaceName = "Empty" },
            new DeviceNetworkInterface { DeviceId = deviceId, MacAddress = "00:11:22:33:44:55", InterfaceName = "Ethernet" }
        ]);

        (await db.DeviceNetworkInterfaces.SingleAsync()).InterfaceName.Should().Be("Ethernet");
    }

    [Theory]
    [InlineData("02:00:00:aa:bb:cc", "02:00:00:AA:BB:CC")]
    [InlineData("02-00-00-AA-BB-CC", "02:00:00:AA:BB:CC")]
    [InlineData("020000aabbcc", "02:00:00:AA:BB:CC")]
    [InlineData(" 0200.00aa.bbcc ", "02:00:00:AA:BB:CC")]
    [InlineData("02:00:00:AA:BB", null)]
    [InlineData("zz:00:00:AA:BB:CC", null)]
    [InlineData(null, null)]
    public void MacAddressFormatNormalizesCommonFormats(string? input, string? expected) =>
        MacAddressFormat.Normalize(input).Should().Be(expected);
}
