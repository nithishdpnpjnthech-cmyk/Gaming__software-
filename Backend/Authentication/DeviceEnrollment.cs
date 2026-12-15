using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.Api.Interfaces;

namespace GamingCafe.Api.Authentication;

public static class DeviceEnrollment
{
    public static bool IsDevice(ClaimsPrincipal? principal)
        => principal?.FindFirstValue("token_type") == "device" || principal?.IsInRole("Device") == true;

    public static Task<bool> IsCurrentAsync(ClaimsPrincipal? principal, IDeviceRepository devices, CancellationToken ct)
    {
        var thumbprint = principal?.FindFirstValue("thumbprint");
        return thumbprint is { Length: 64 } &&
            Guid.TryParse(principal?.FindFirstValue("device_id"), out var id)
            ? devices.HasActiveCredentialAsync(id, thumbprint, ct)
            : Task.FromResult(false);
    }
}
