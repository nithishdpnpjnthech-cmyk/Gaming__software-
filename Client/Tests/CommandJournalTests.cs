using System.IO;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.Agent.Tests;

public class CommandJournalTests
{
    [Fact]
    public async Task ConcurrentJournalInstances_DoNotExecuteSameCommand()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-command-");
        try
        {
            var command = new DeviceCommandDto { CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(), CommandType = "LOCK", ExpiresAtUtc = DateTime.UtcNow.AddMinutes(1) };
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var count = 0;
            async Task<CommandAckDto> Execute()
            {
                Interlocked.Increment(ref count);
                started.TrySetResult();
                await release.Task;
                return new CommandAckDto { CommandId = command.CommandId, DeviceId = command.DeviceId, Status = "SUCCEEDED" };
            }
            var first = new CommandJournal(dir.FullName);
            var second = new CommandJournal(dir.FullName);
            var running = first.ExecuteOnceAsync(command, Execute);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await FluentActions.Invoking(() => second.ExecuteOnceAsync(command, Execute)).Should().ThrowAsync<IOException>();
            release.TrySetResult();
            await running;
            (await second.ExecuteOnceAsync(command, Execute)).Status.Should().Be("SUCCEEDED");
            count.Should().Be(1);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task DuplicateAndRestart_ReturnStoredResultWithoutRepeatingOperation()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-command-");
        try
        {
            var command = new DeviceCommandDto { CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(), CommandType = "LOCK", ExpiresAtUtc = DateTime.UtcNow.AddMinutes(1) };
            var count = 0;
            async Task<CommandAckDto> Execute()
            {
                Interlocked.Increment(ref count);
                await Task.Delay(20);
                return new CommandAckDto { CommandId = command.CommandId, DeviceId = command.DeviceId, Status = "SUCCEEDED" };
            }
            var journal = new CommandJournal(dir.FullName);
            var results = await Task.WhenAll(journal.ExecuteOnceAsync(command, Execute), journal.ExecuteOnceAsync(command, Execute));
            count.Should().Be(1);
            results.Should().OnlyContain(x => x.Status == "SUCCEEDED");
            var restarted = new CommandJournal(dir.FullName);
            (await restarted.ExecuteOnceAsync(command, Execute)).Status.Should().Be("SUCCEEDED");
            count.Should().Be(1);
            var altered = new DeviceCommandDto { CommandId = command.CommandId, DeviceId = command.DeviceId, CommandType = "SHUTDOWN", ExpiresAtUtc = command.ExpiresAtUtc };
            await FluentActions.Invoking(() => restarted.ExecuteOnceAsync(altered, Execute)).Should().ThrowAsync<InvalidDataException>();
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task InterruptedExecution_IsNotRepeatedAfterRestart()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-command-");
        try
        {
            var command = new DeviceCommandDto { CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(), CommandType = "RESTART", ExpiresAtUtc = DateTime.UtcNow.AddMinutes(1) };
            var entries = new Dictionary<Guid, object> { [command.CommandId] = new { command.DeviceId, command.CommandType, command.Reason, command.ExpiresAtUtc, Result = (CommandAckDto?)null } };
            var raw = JsonSerializer.SerializeToUtf8Bytes(entries);
            await File.WriteAllBytesAsync(Path.Combine(dir.FullName, "command-journal.bin"), ProtectedData.Protect(raw, null, DataProtectionScope.LocalMachine));
            var ran = false;
            var restarted = new CommandJournal(dir.FullName);
            var result = await restarted.ExecuteOnceAsync(command, () => { ran = true; return Task.FromResult(new CommandAckDto()); });
            ran.Should().BeFalse();
            result.Status.Should().Be("UNKNOWN");
            result.ErrorMessage.Should().Contain("unknown");
            (await new CommandJournal(dir.FullName).ExecuteOnceAsync(command, () => throw new InvalidOperationException("must not run")))
                .Status.Should().Be("UNKNOWN");
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task ExecutorThrows_ResultIsUnknownAndNotRetried()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-command-");
        try
        {
            var command = new DeviceCommandDto { CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(),
                CommandType = "SHUTDOWN", ExpiresAtUtc = DateTime.UtcNow.AddMinutes(1) };
            var attempts = 0;
            Task<CommandAckDto> Execute() { attempts++; throw new IOException("private diagnostic"); }
            var first = await new CommandJournal(dir.FullName).ExecuteOnceAsync(command, Execute);
            var replay = await new CommandJournal(dir.FullName).ExecuteOnceAsync(command, Execute);
            attempts.Should().Be(1);
            first.Status.Should().Be("UNKNOWN");
            replay.Status.Should().Be("UNKNOWN");
            first.ErrorMessage.Should().NotContain("private diagnostic");
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task ExpiredCommand_IsNotExecuted()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-command-");
        try
        {
            var journal = new CommandJournal(dir.FullName);
            var command = new DeviceCommandDto { CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(), CommandType = "LOCK", ExpiresAtUtc = DateTime.UtcNow.AddSeconds(-1) };
            var ran = false;
            var result = await journal.ExecuteOnceAsync(command, () => { ran = true; return Task.FromResult(new CommandAckDto()); });
            ran.Should().BeFalse();
            result.Status.Should().Be("EXPIRED");
        }
        finally { dir.Delete(true); }
    }
}
