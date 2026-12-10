using Microsoft.AspNetCore.SignalR;
using GamingCafe.Api.Interfaces;

namespace GamingCafe.Api.Hubs;

/// <summary>Unrestricted super administrators and branch-scoped operators use separate groups.</summary>
internal static class AdminRealtime
{
    internal const string GlobalGroup = "AdminDashboard";
    internal static string BranchGroup(Guid branchId) => $"AdminBranch:{branchId:D}";

    internal static async Task SendAsync(IHubClients<IClientProxy> clients, Guid branchId, string method, object payload, CancellationToken ct = default)
    {
        await clients.Group(GlobalGroup).SendAsync(method, payload, ct);
        await clients.Group(BranchGroup(branchId)).SendAsync(method, payload, ct);
    }

    internal static async Task SendForDeviceAsync(IHubClients<IClientProxy> clients, IDeviceRepository devices, Guid deviceId, string method, object payload, CancellationToken ct = default)
    {
        var device = await devices.GetByIdAsync(deviceId, ct);
        if (device is not null) await SendAsync(clients, device.BranchId, method, payload, ct);
        else await clients.Group(GlobalGroup).SendAsync(method, payload, ct);
    }
}
