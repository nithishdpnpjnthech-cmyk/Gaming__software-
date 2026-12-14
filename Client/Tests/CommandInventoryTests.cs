using System.IO;
using System.Linq;
using FluentAssertions;
using GamingCafe.Shared.Constants;
using Xunit;

namespace GamingCafe.Agent.Tests;

/// <summary>
/// The remote command inventory: every command the server lets an administrator dispatch must have a real handler in the
/// Agent, and nothing the Agent can only fail may be dispatchable. Read from source so no command is ever executed here.
/// </summary>
public class CommandInventoryTests
{
    private static readonly string[] ExpectedDispatchable =
    [
        "WAKE", "SHUTDOWN", "RESTART", "SLEEP", "HIBERNATE", "LOCK", "UNLOCK", "GET_STATUS", "LAUNCH_GAME",
        "PLAYER_MESSAGE", "ENTER_MAINTENANCE", "EXIT_MAINTENANCE", "REFRESH_CONFIGURATION", "CLOSE_APPROVED_APPLICATION", "UPDATE_CLIENT",
    ];

    [Fact]
    public void TheDispatchAllowlist_IsExactlyTheInventory()
    {
        CommandTypes.AllowedCommands.Should().BeEquivalentTo(ExpectedDispatchable);
    }

    [Fact]
    public void SessionLifecycleNames_AreNotDispatchable()
    {
        CommandTypes.AllowedCommands.Intersect(CommandTypes.SessionLifecycleNames).Should().BeEmpty(
            "sessions go through the Sessions API; as device commands they could only fail on the Agent");
    }

    [Fact]
    public void EveryDispatchableCommand_HasAnAgentExecutionHandler()
    {
        var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "Client", "Agent", "Commands", "CommandExecutor.cs"));
        var fields = typeof(CommandTypes).GetFields().Where(f => f.IsLiteral).ToDictionary(f => (string)f.GetRawConstantValue()!, f => f.Name);
        foreach (var command in CommandTypes.AllowedCommands)
            source.Should().Contain($"case CommandTypes.{fields[command]}:", $"{command} must be executed by the Agent");
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(System.AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "GamingCafe.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root (GamingCafe.slnx) not found.");
    }
}
