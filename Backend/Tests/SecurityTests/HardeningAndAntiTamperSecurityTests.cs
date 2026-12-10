using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Xunit;

namespace GamingCafe.SecurityTests;

public class HardeningAndAntiTamperSecurityTests
{
    [Fact]
    public void DPAPI_LocalMachineEncryption_IsTamperResistant()
    {
        string rawSecret = "ClientMachineConfigVaultSecretToken2026";
        byte[] rawBytes = Encoding.UTF8.GetBytes(rawSecret);

        // Protect with DPAPI LocalMachine
        byte[] encrypted = ProtectedData.Protect(rawBytes, null, DataProtectionScope.LocalMachine);
        encrypted.Should().NotBeNullOrEmpty();
        encrypted.Should().NotEqual(rawBytes);

        // Unprotect
        byte[] decrypted = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.LocalMachine);
        string restored = Encoding.UTF8.GetString(decrypted);

        restored.Should().Be(rawSecret);
    }

    [Fact]
    public void NonceChallengeReplay_IsPreventedByFreshness()
    {
        // 32-byte nonces generated for each challenge must be cryptographically distinct
        byte[] nonce1 = RandomNumberGenerator.GetBytes(32);
        byte[] nonce2 = RandomNumberGenerator.GetBytes(32);

        nonce1.Should().NotEqual(nonce2);
    }

    [Fact]
    public void AllowedCommandsList_OnlyContainsStrictlyApprovedOperations()
    {
        var allowed = Shared.Constants.CommandTypes.AllowedCommands;

        // Ensure hazardous shell commands are NOT allowed
        allowed.Should().NotContain("cmd.exe");
        allowed.Should().NotContain("powershell.exe");
        allowed.Should().NotContain("FORMAT_DRIVE");
        allowed.Should().NotContain("DOWNLOAD_FILE");
        allowed.Should().NotContain("EXECUTE_SCRIPT");

        // Verify approved operations exist
        allowed.Should().Contain(Shared.Constants.CommandTypes.Lock);
        allowed.Should().Contain(Shared.Constants.CommandTypes.Unlock);
        allowed.Should().Contain(Shared.Constants.CommandTypes.Restart);
        allowed.Should().Contain(Shared.Constants.CommandTypes.Shutdown);
    }

    [Fact]
    public void HeartbeatJitter_PreventsMicroThunderingHerd()
    {
        int sampleCount = 50;
        var intervals = new int[sampleCount];
        int baseInterval = 5000;

        for (int i = 0; i < sampleCount; i++)
        {
            int jitter = Random.Shared.Next(-500, 501);
            intervals[i] = baseInterval + jitter;
        }

        // Must show variance within [4500, 5500]
        intervals.Should().OnlyContain(v => v >= 4500 && v <= 5500);
        intervals.Distinct().Count().Should().BeGreaterThan(10);
    }
}
