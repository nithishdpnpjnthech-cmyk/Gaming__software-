using Microsoft.Extensions.Configuration;

namespace GamingCafe.Api.Authentication;

public sealed class DeviceProofPolicy
{
    private readonly bool _requireRsaPss;
    private readonly HashSet<Guid> _rsaPssDeviceIds = [];

    public DeviceProofPolicy(IConfiguration configuration)
    {
        _requireRsaPss = configuration.GetValue<bool>("DeviceAuth:RequireRsaPss");
        var cohort = configuration.GetSection("DeviceAuth:RsaPssDeviceIds");
        if (cohort.Value != null)
            throw new InvalidOperationException("DeviceAuth:RsaPssDeviceIds must be an array of device IDs.");

        foreach (var entry in cohort.GetChildren())
        {
            if (!Guid.TryParse(entry.Value, out var id) || id == Guid.Empty)
                throw new InvalidOperationException("DeviceAuth:RsaPssDeviceIds must contain valid, nonempty device IDs.");

            _rsaPssDeviceIds.Add(id);
        }
    }

    internal bool RequiresRsaPss(Guid deviceId) => _requireRsaPss || _rsaPssDeviceIds.Contains(deviceId);
}
