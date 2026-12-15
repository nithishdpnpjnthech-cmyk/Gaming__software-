using GamingCafe.Api.Models;
using GamingCafe.Shared.Constants;

namespace GamingCafe.Api.Services;

/// <summary>
/// Commands that change what a PC is doing run one at a time per station. The dashboard hides the conflicting
/// buttons; this is the server-side rule for every other caller (second admin, stale page, API). Commands queued
/// for an offline PC have not started and do not block.
/// </summary>
public static class CommandConflicts
{
    private static readonly HashSet<string> Power = new(StringComparer.Ordinal) { "RESTART", "SHUTDOWN", "SLEEP", "HIBERNATE" };
    private static readonly HashSet<string> Exclusive = new(Power, StringComparer.Ordinal)
    {
        CommandTypes.UpdateClient, CommandTypes.EnterMaintenance, CommandTypes.ExitMaintenance
    };
    // Reading status, locking and telling the player something stay possible; Wake-on-LAN targets a PC that is off.
    private static readonly HashSet<string> AlwaysAllowed = new(StringComparer.Ordinal)
    {
        CommandTypes.GetStatus, CommandTypes.Lock, CommandTypes.PlayerMessage, CommandTypes.Wake
    };

    public static void Ensure(IEnumerable<DeviceCommand> recent, string commandType, DateTime now)
    {
        if (AlwaysAllowed.Contains(commandType)) return;
        var running = recent.FirstOrDefault(c => Exclusive.Contains(c.CommandType) && c.ExpiresAt > now &&
            (c.CommandStatus is "DISPATCHED" or "ACKNOWLEDGED" ||
             // A scheduled restart or shutdown has not happened yet. (A SCHEDULED maintenance entry is a lease.)
             (c.CommandStatus == "SCHEDULED" && c.CommandType is "RESTART" or "SHUTDOWN")));
        if (running is null) return;
        // Two power commands are refused by the power reservation itself, under its database lock.
        if (Power.Contains(commandType) && Power.Contains(running.CommandType)) return;
        throw new InvalidOperationException(
            $"A {running.CommandType} command is already pending on this PC. Wait for its result before sending {commandType}.");
    }
}
