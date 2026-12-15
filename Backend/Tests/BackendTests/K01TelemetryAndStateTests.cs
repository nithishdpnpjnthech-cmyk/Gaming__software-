using System.Text.Json;
using FluentAssertions;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.Api.Tests;

public class K01TelemetryAndStateTests
{
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-0.1)]
    [InlineData(100.01)]
    public void HeartbeatValidation_RejectsInvalidAndNonFiniteTelemetryNumbers(double badValue)
    {
        DeviceObservationValidation.IsValid(new HeartbeatDto { CpuUsagePercent = badValue }).Should().BeFalse();
        DeviceObservationValidation.IsValid(new HeartbeatDto { RamUsagePercent = badValue }).Should().BeFalse();
        DeviceObservationValidation.IsValid(new HeartbeatDto { DiskUsagePercent = badValue }).Should().BeFalse();
        DeviceObservationValidation.IsValid(new HeartbeatDto { GpuUsagePercent = badValue }).Should().BeFalse();
    }

    [Fact]
    public void HeartbeatValidation_RejectsOversizedFieldsAndTooManyInterfaces_AllowsNullSensors()
    {
        DeviceObservationValidation.IsValid(new HeartbeatDto
        {
            CpuUsagePercent = null,
            RamUsagePercent = null,
            DiskUsagePercent = null,
            GpuUsagePercent = null,
            GpuName = null,
            ActiveWindowsUser = null
        }).Should().BeTrue();

        DeviceObservationValidation.IsValid(new HeartbeatDto { AgentVersion = new string('1', 31) }).Should().BeFalse();
        DeviceObservationValidation.IsValid(new HeartbeatDto { GpuName = new string('G', 257) }).Should().BeFalse();
        DeviceObservationValidation.IsValid(new HeartbeatDto { ActiveWindowsUser = new string('U', 257) }).Should().BeFalse();
        DeviceObservationValidation.IsValid(new HeartbeatDto { AgentVersion = "1.0\0" }).Should().BeFalse();

        var tooManyNics = Enumerable.Range(0, 129)
            .Select(i => new NetworkInterfaceDto { MacAddress = $"00:11:22:33:44:{i % 100:D2}" })
            .ToList();
        DeviceObservationValidation.IsValid(new HeartbeatDto { NetworkInterfaces = tooManyNics }).Should().BeFalse();
    }

    [Fact]
    public void TelemetryFreshness_AndConnectivity_AndMaintenance_AreIndependent()
    {
        var now = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var device = new Device
        {
            Id = Guid.NewGuid(),
            DeviceCode = "PC-IND-01",
            RegistrationStatus = RegistrationStatuses.Approved,
            IsMaintenance = true,
            MaintenanceUntilUtc = now.AddMinutes(30),
            DesiredKioskState = "UNLOCKED",
            ObservedKioskState = "UNLOCKED",
            Status = new DeviceStatus
            {
                LastSeenAt = now.AddSeconds(-20) // offline under 15s cutoff
            }
        };

        var connectivityCutoff = DeviceConnectivity.Cutoff(now, "15");
        DeviceConnectivity.IsOnline(device, connectivityCutoff).Should().BeFalse();
        DeviceState.IsInMaintenance(device, now).Should().BeTrue();

        // Telemetry received 5 seconds ago is fresh under 15s freshness even though device is offline under 15s or 3s.
        var freshTelemetry = new DeviceTelemetry
        {
            DeviceId = device.Id,
            ReceivedAtUtc = now.AddSeconds(-5),
            Payload = "{\"cpuUsagePercent\":42.5,\"gpuUsagePercent\":null}"
        };
        var freshJson = JsonSerializer.SerializeToElement(DeviceState.Telemetry(freshTelemetry, now, 15));
        freshJson.GetProperty("isStale").GetBoolean().Should().BeFalse();
        freshJson.GetProperty("lastObservation").GetProperty("gpuUsagePercent").ValueKind.Should().Be(JsonValueKind.Null);

        // Telemetry received 16 seconds ago is stale even if device just sent an invalid/rejected heartbeat or is online under 90s.
        var onlineUnder90 = DeviceConnectivity.IsOnline(device, DeviceConnectivity.Cutoff(now, "90"));
        onlineUnder90.Should().BeTrue();
        var staleTelemetry = new DeviceTelemetry
        {
            DeviceId = device.Id,
            ReceivedAtUtc = now.AddSeconds(-16),
            Payload = "{\"cpuUsagePercent\":10}"
        };
        var staleJson = JsonSerializer.SerializeToElement(DeviceState.Telemetry(staleTelemetry, now, 15));
        staleJson.GetProperty("isStale").GetBoolean().Should().BeTrue();
    }
}
