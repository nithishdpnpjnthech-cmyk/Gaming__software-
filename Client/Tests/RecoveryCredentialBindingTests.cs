using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FluentAssertions;
using GamingCafe.ClientAgent.Security;
using Xunit;

namespace GamingCafe.Agent.Tests;

/// <summary>
/// R02.02: the offline recovery credential must be usable only on the PC it was provisioned on. It is stored as a PBKDF2 record
/// protected with DPAPI in the machine scope, so a copy taken to another PC (or a hand-edited file) cannot be read there.
/// DPAPI cannot be run against a second machine in a unit test, so these tests pin what is checkable: only the protected
/// format is accepted, every alteration is refused, and the Agent code never uses the per-user scope (which would tie the
/// credential to whichever account ran the setup rather than to the machine the service runs on).
/// </summary>
public class RecoveryCredentialBindingTests
{
    private static byte[] Record(byte version = 1, int length = 49)
    {
        var data = new byte[length];
        RandomNumberGenerator.Fill(data);
        data[0] = version;
        return data;
    }

    private static byte[] Protect(byte[] data) => ProtectedData.Protect(data, null, DataProtectionScope.LocalMachine);

    [Fact]
    public void MachineProtectedRecord_IsAccepted()
    {
        MaintenanceAccess.HasReadableCredential(Protect(Record())).Should().BeTrue();
    }

    [Fact]
    public void UnprotectedRecord_IsRefused_EvenWithTheRightShape()
    {
        // A file someone assembled by hand, or copied out of memory, is not a credential this machine issued.
        MaintenanceAccess.HasReadableCredential(Record()).Should().BeFalse();
    }

    [Fact]
    public void AlteredCiphertext_IsRefused_AtEveryPosition()
    {
        var protectedRecord = Protect(Record());
        foreach (var position in new[] { 0, protectedRecord.Length / 2, protectedRecord.Length - 1 })
        {
            var altered = (byte[])protectedRecord.Clone();
            altered[position] ^= 0x40;
            MaintenanceAccess.HasReadableCredential(altered).Should().BeFalse($"flipping a bit at {position} breaks the protection");
        }
    }

    [Fact]
    public void TruncatedOrEmptyCiphertext_IsRefused()
    {
        // (Bytes appended after a DPAPI blob are ignored by DPAPI and do not change the plaintext, so they are not a way to
        // alter the credential; the password check still has to pass.)
        var protectedRecord = Protect(Record());
        MaintenanceAccess.HasReadableCredential(protectedRecord[..^8]).Should().BeFalse();
        MaintenanceAccess.HasReadableCredential(protectedRecord[..(protectedRecord.Length / 2)]).Should().BeFalse();
        MaintenanceAccess.HasReadableCredential(Array.Empty<byte>()).Should().BeFalse();
        MaintenanceAccess.HasReadableCredential(null).Should().BeFalse();
    }

    [Theory]
    [InlineData(0, 49)]  // unknown record version
    [InlineData(2, 49)]
    [InlineData(1, 48)]  // right version, wrong length: not a salt + 32-byte hash
    [InlineData(1, 50)]
    public void ProtectedButMalformedRecord_IsRefused(byte version, int length)
    {
        MaintenanceAccess.HasReadableCredential(Protect(Record(version, length))).Should().BeFalse();
    }

    [Fact]
    public void RotatingTheCredential_InvalidatesAnEarlierRecoveryVerification()
    {
        // "Recovery verified" is a fingerprint of the exact credential that was tested. A new or substituted credential has
        // not been proven to unlock and re-lock this PC, so the earlier proof must not carry over.
        var tested = Protect(Record());
        var proof = Convert.ToHexString(SHA256.HashData(tested));
        var replaced = Protect(Record());

        MaintenanceAccess.MatchesRecoveryTest(tested, proof).Should().BeTrue();
        MaintenanceAccess.MatchesRecoveryTest(replaced, proof).Should().BeFalse();
    }

    [Fact]
    public void AgentCode_NeverBindsSecretsToAUserAccount()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "GamingCafe.slnx"))) root = root.Parent;
        root.Should().NotBeNull();

        var agentSources = Directory.EnumerateFiles(Path.Combine(root!.FullName, "Client", "Agent"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                           !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToArray();
        agentSources.Should().NotBeEmpty();

        var perUser = agentSources.Where(path => File.ReadAllText(path).Contains("DataProtectionScope.CurrentUser")).ToArray();
        perUser.Should().BeEmpty("the service runs as LocalSystem; secrets must be bound to the machine, not to a user profile");

        var machineScope = agentSources.Count(path => File.ReadAllText(path).Contains("DataProtectionScope.LocalMachine"));
        machineScope.Should().BeGreaterThan(0);
    }
}
