using System.Net;
using System.Net.NetworkInformation;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.Api.Services;

internal static class DeviceObservationValidation
{
    public static bool IsValid(DeviceRegistrationRequestDto request) =>
        Fits(request.DeviceCode, 50) && Fits(request.DisplayName, 100) &&
        Fits(request.Hostname, 255) && Fits(request.HardwareFingerprintHash, 128) &&
        Fits(request.AgentVersion, 30) && Fits(request.CertificateSerialNumber, 128) &&
        Fits(request.CertificateSubject, 2048) &&
        request.CertificateThumbprint is { Length: 64 } &&
        request.CertificateThumbprint.All(Uri.IsHexDigit) && ValidNetworks(request.NetworkInterfaces);

    public static bool IsValid(HeartbeatDto heartbeat) =>
        heartbeat.PowerState is PowerStates.On or PowerStates.Sleep or PowerStates.Hibernate
            or PowerStates.Shutdown or PowerStates.Unknown &&
        IsPercent(heartbeat.CpuUsagePercent) && IsPercent(heartbeat.RamUsagePercent) &&
        IsPercent(heartbeat.DiskUsagePercent) && IsPercent(heartbeat.GpuUsagePercent) &&
        IsTemperature(heartbeat.CpuTemperatureCelsius) && IsTemperature(heartbeat.GpuTemperatureCelsius) &&
        (!heartbeat.RamTotalMb.HasValue || heartbeat.RamTotalMb.Value >= 0) &&
        (!heartbeat.UptimeSeconds.HasValue || heartbeat.UptimeSeconds.Value >= 0) &&
        Fits(heartbeat.AgentVersion, 30) && Fits(heartbeat.CpuModel, 256) &&
        Fits(heartbeat.GpuName, 256) && Fits(heartbeat.WindowsVersion, 128) &&
        Fits(heartbeat.ActiveWindowsUser, 256) && ValidNetworks(heartbeat.NetworkInterfaces);

    public static bool ValidNetworks(List<NetworkInterfaceDto>? interfaces) =>
        interfaces is { Count: <= 128 } && interfaces.All(n =>
            n != null && Fits(n.InterfaceName, 100) &&
            n.MacAddress is { Length: >= 12 and <= 17 } &&
            PhysicalAddress.TryParse(n.MacAddress.ToUpperInvariant(), out var mac) &&
            mac.GetAddressBytes().Length == 6 &&
            (string.IsNullOrEmpty(n.IpAddress) || IPAddress.TryParse(n.IpAddress, out _)) &&
            (string.IsNullOrEmpty(n.SubnetCidr) || ParseSubnet(n.SubnetCidr) != null));

    public static IPNetwork? ParseSubnet(string value)
    {
        var slash = value.IndexOf('/');
        if (slash < 1 || !IPAddress.TryParse(value.AsSpan(0, slash), out var address) ||
            !int.TryParse(value.AsSpan(slash + 1), out var prefix))
            return null;

        var bytes = address.GetAddressBytes();
        if (prefix < 0 || prefix > bytes.Length * 8)
            return null;

        for (var i = prefix / 8; i < bytes.Length; i++)
            bytes[i] &= (byte)(0xFF << (8 - Math.Clamp(prefix - i * 8, 0, 8)));

        return new IPNetwork(new IPAddress(bytes), prefix);
    }

    public static IPNetwork ParseRequiredSubnet(string value) =>
        ParseSubnet(value) ?? throw new FormatException("Invalid network prefix.");

    private static bool IsPercent(double? value) =>
        !value.HasValue || (double.IsFinite(value.Value) && value.Value is >= 0 and <= 100);

    private static bool IsTemperature(double? value) =>
        !value.HasValue || (double.IsFinite(value.Value) && value.Value is >= -40 and <= 150);

    private static bool Fits(string? value, int length) =>
        value == null || (value.Length <= length && !value.Contains('\0'));
}
