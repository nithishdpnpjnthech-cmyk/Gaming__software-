namespace GamingCafe.Api.Models;

public sealed class DeviceTelemetry
{
    public Guid DeviceId { get; set; }
    public DateTime ReceivedAtUtc { get; set; }
    public string Payload { get; set; } = "{}";
}
