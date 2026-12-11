using GamingCafe.Api.Data;

namespace GamingCafe.Api.Hubs;

internal static class DashboardEvents
{
    private const string ScopedPrefix = "AdminDashboard:scope:";

    // This is an internal routing address, never a SignalR membership group.
    public static string Target(Guid[]? branches, bool adminOnly = false) =>
        !adminOnly && branches is not { Length: > 0 } ? HumanDashboardLifetimeManager.DashboardGroupName :
        ScopedPrefix + (adminOnly ? "admin:" : "operator:") +
        string.Join(",", (branches ?? []).Distinct().OrderBy(id => id).Select(id => id.ToString("N")));

    public static bool TryReadTarget(string target, out Guid[] branches, out bool adminOnly)
    {
        adminOnly = false;
        branches = [];
        if (target == HumanDashboardLifetimeManager.DashboardGroupName) return true;
        if (!target.StartsWith(ScopedPrefix, StringComparison.Ordinal)) return false;

        var scope = target[ScopedPrefix.Length..].Split(':', 2);
        if (scope.Length != 2 || scope[0] is not ("admin" or "operator"))
            throw new InvalidOperationException("Invalid dashboard routing address.");
        adminOnly = scope[0] == "admin";
        if (scope[1].Length == 0) return true;
        branches = scope[1].Split(',').Select(value => Guid.ParseExact(value, "N")).ToArray();
        if (branches.Contains(Guid.Empty))
            throw new InvalidOperationException("Invalid dashboard branch.");
        return true;
    }

    public static async Task<string> ForResourceAsync(GamingCafeDbContext? db, string type, Guid id, CancellationToken ct)
        => Target(db == null ? null : await db.ResolveEventBranchesAsync(type, id, [], true, ct, "DASHBOARD_EVENT"));
}
