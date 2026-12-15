using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.Agent.Tests;

/// <summary>
/// The journal is rewritten on every command, so finished entries must not pile up. An entry may only be dropped once
/// a redelivery of that command could no longer execute it, which the expiry check already guarantees.
/// </summary>
public sealed class CommandJournalRetentionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gcms-journal-" + Guid.NewGuid().ToString("N"));
    private readonly Guid _device = Guid.NewGuid();
    private int _executions;

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    private DeviceCommandDto Command(TimeSpan expiresIn) => new()
    {
        CommandId = Guid.NewGuid(), DeviceId = _device, CommandType = "LOCK", Reason = "first",
        ExpiresAtUtc = DateTime.UtcNow + expiresIn
    };

    private Task<CommandAckDto> Run(CommandJournal journal, DeviceCommandDto command) =>
        journal.ExecuteOnceAsync(command, () =>
        {
            _executions++;
            return Task.FromResult(new CommandAckDto { CommandId = command.CommandId, DeviceId = _device, Status = "SUCCEEDED" });
        });

    private static DeviceCommandDto Altered(DeviceCommandDto c) => new()
    {
        CommandId = c.CommandId, DeviceId = c.DeviceId, CommandType = c.CommandType, Reason = "altered", ExpiresAtUtc = c.ExpiresAtUtc
    };

    [Fact]
    public async Task ADeliveredCommandExpiredLongAgoIsForgottenAndStillNeverRunsAgain()
    {
        var journal = new CommandJournal(_directory);
        var old = Command(TimeSpan.FromDays(-2));
        await Run(journal, old);
        await journal.MarkAcknowledgedAsync(old.CommandId);

        await Run(journal, Command(TimeSpan.FromMinutes(5)));

        // Forgotten: the stored content is no longer there to compare against. It is past expiry, so it is not executed.
        var redelivered = await Run(journal, Altered(old));
        Assert.Equal("EXPIRED", redelivered.Status);
        Assert.Equal(1, _executions);
    }

    [Theory]
    [InlineData(5)]    // still valid
    [InlineData(-60)]  // expired an hour ago
    public async Task ARecentCommandIsKept(int expiresInMinutes)
    {
        var journal = new CommandJournal(_directory);
        var recent = Command(TimeSpan.FromMinutes(expiresInMinutes));
        await Run(journal, recent);
        await journal.MarkAcknowledgedAsync(recent.CommandId);

        await Run(journal, Command(TimeSpan.FromMinutes(5)));

        await Assert.ThrowsAsync<InvalidDataException>(() => Run(journal, Altered(recent)));
    }

    [Theory]
    [InlineData(2, true)]    // the server may still be waiting for this result
    [InlineData(31, false)]
    public async Task AnUndeliveredResultIsKeptForAMonth(int daysExpired, bool kept)
    {
        var journal = new CommandJournal(_directory);
        var undelivered = Command(TimeSpan.FromDays(-daysExpired));
        await Run(journal, undelivered);

        await Run(journal, Command(TimeSpan.FromMinutes(5)));

        var pending = await journal.GetPendingAcknowledgementsAsync(_device);
        Assert.Equal(kept, pending.Any(entry => entry.CommandId == undelivered.CommandId));
    }
}
