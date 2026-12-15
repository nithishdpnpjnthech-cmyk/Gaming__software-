using System;
using System.IO;
using FluentAssertions;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.ClientAgent.Security;
using Xunit;

namespace GamingCafe.Agent.Tests;

/// <summary>
/// R03.06: an upgrade stops the Agent and the Lock Screen, which would cut off a paying customer. The installer asks the new
/// Agent (read-only) whether a session is in progress before it changes or stops anything. These tests pin what that answer
/// is built from: IDLE is clear, ACTIVE and PAUSED block, and a missing or unreadable record is unknown.
/// </summary>
public class InstallSessionGuardTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gcms_guard_" + Guid.NewGuid().ToString("N"));

    public InstallSessionGuardTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    private static SessionOrderingStore.Snapshot Snapshot(string state, Guid? local = null, Guid? backend = null) =>
        new(1, local ?? Guid.NewGuid(), backend ?? Guid.NewGuid(), 3, state == "IDLE" ? null : Guid.NewGuid(), 7, state);

    private (int Exit, string Output) Run()
    {
        using var writer = new StringWriter();
        int exit = InstallSessionGuard.Check(_directory, writer);
        return (exit, writer.ToString().Trim());
    }

    [Fact]
    public void NoRecord_IsClear_BecauseNoSessionWasEverUnlockedOnThisPc()
    {
        // Regression: the setup wizard creates identity.bin before the service has ever run, so the installer treated a
        // clean PC as an existing installation and this guard refused it ("a paid session cannot be ruled out").
        Run().Should().Be((InstallSessionGuard.Clear, "CLEAR NO_SESSION_RECORD"));
    }

    [Fact]
    public void MissingDirectory_IsClear()
    {
        using var writer = new StringWriter();
        InstallSessionGuard.Check(Path.Combine(_directory, "does-not-exist"), writer).Should().Be(InstallSessionGuard.Clear);
    }

    [Fact]
    public void RecoverySnapshotWithoutOrderingRecord_IsStillUnknown()
    {
        // An older Agent may have kept only the session recovery snapshot: stay conservative.
        File.WriteAllBytes(Path.Combine(_directory, "session-recovery.bin"), [1, 2, 3]);
        Run().Should().Be((InstallSessionGuard.Unknown, "UNKNOWN"));
    }

    [Fact]
    public void IdleRecord_IsClear()
    {
        new SessionOrderingStore(_directory).Save(Snapshot("IDLE"));
        Run().Should().Be((InstallSessionGuard.Clear, "CLEAR"));
    }

    [Theory]
    [InlineData("ACTIVE")]
    [InlineData("PAUSED")]
    public void ActiveOrPausedSession_BlocksTheInstaller(string state)
    {
        new SessionOrderingStore(_directory).Save(Snapshot(state));
        Run().Should().Be((InstallSessionGuard.SessionInProgress, "SESSION_IN_PROGRESS " + state));
    }

    [Fact]
    public void ARecordBoundToAnotherDevice_StillBlocks_BecauseTheInstallerMustBeConservative()
    {
        var store = new SessionOrderingStore(_directory);
        store.Save(Snapshot("ACTIVE", local: Guid.NewGuid(), backend: Guid.NewGuid()));

        Run().Exit.Should().Be(InstallSessionGuard.SessionInProgress);
        // The normal, bound read is unchanged by the new peek: another device's record is still rejected.
        FluentActions.Invoking(() => store.Load(Guid.NewGuid(), Guid.NewGuid())).Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void BoundRead_StillReturnsTheRecordForItsOwnDevice()
    {
        var local = Guid.NewGuid();
        var backend = Guid.NewGuid();
        var store = new SessionOrderingStore(_directory);
        var saved = Snapshot("PAUSED", local, backend);
        store.Save(saved);

        store.Load(local, backend).Should().Be(saved);
    }

    [Fact]
    public void UnreadableRecord_IsUnknown_NotClear_AndNotAnException()
    {
        File.WriteAllBytes(Path.Combine(_directory, "session-ordering.bin"), new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        Run().Should().Be((InstallSessionGuard.Unknown, "UNKNOWN"));
    }

    [Fact]
    public void PlaintextRecord_IsUnknown_BecauseOnlyTheMachineProtectedFormatIsTrusted()
    {
        File.WriteAllText(Path.Combine(_directory, "session-ordering.bin"),
            "{\"FormatVersion\":1,\"State\":\"IDLE\"}");
        Run().Should().Be((InstallSessionGuard.Unknown, "UNKNOWN"));
    }

    [Fact]
    public void StateOutsideTheKnownSet_IsUnknown()
    {
        new SessionOrderingStore(_directory).Save(Snapshot("COMPLETED"));
        Run().Exit.Should().Be(InstallSessionGuard.Unknown);
    }

    [Fact]
    public void TheGuardNeverWritesAnything()
    {
        var store = new SessionOrderingStore(_directory);
        store.Save(Snapshot("ACTIVE"));
        var path = Path.Combine(_directory, "session-ordering.bin");
        var before = File.ReadAllBytes(path);
        var stamp = File.GetLastWriteTimeUtc(path);

        Run();

        File.ReadAllBytes(path).Should().Equal(before);
        File.GetLastWriteTimeUtc(path).Should().Be(stamp);
        Directory.GetFiles(_directory).Should().ContainSingle();
    }
}
