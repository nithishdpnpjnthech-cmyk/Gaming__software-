using System;
using System.Linq;
using System.Runtime.InteropServices;
using FluentAssertions;
using GamingCafe.AgentSetup.Services;
using Xunit;

namespace GamingCafe.Agent.Tests;

public sealed class SetupPrerequisitesTests
{
    private static readonly Version Setup = new(1, 0, 2, 3);
    private const long Gb = 1024L * 1024 * 1024;

    private static SystemSnapshot Pc(
        int build = 26100, string edition = "Professional", Architecture arch = Architecture.X64, bool admin = true,
        long freeInstall = 50 * Gb, long freeData = 50 * Gb, string dataDrive = "C:", long existingBytes = 0, bool powershell = true,
        string[]? pending = null, InstallerService.ExistingInstallation? existing = null, Version? lockVersion = null) =>
        new("Windows 10 Pro", "24H2", edition, build, arch, admin, "C:", freeInstall, dataDrive, freeData, existingBytes, powershell,
            pending ?? Array.Empty<string>(), existing ?? new InstallerService.ExistingInstallation(false, null, false, false, false), lockVersion);

    private static PrerequisiteResult Find(SystemSnapshot pc, string name) =>
        SetupPrerequisites.Evaluate(pc, Setup).Single(r => r.Name == name);

    [Fact]
    public void A_supported_fresh_pc_passes_every_check()
    {
        var results = SetupPrerequisites.Evaluate(Pc(), Setup);
        results.Should().OnlyContain(r => r.Status == PrerequisiteStatus.Pass);
        SetupPrerequisites.CanInstall(results).Should().BeTrue();
        results.Select(r => r.Name).Should().Contain(new[]
        {
            "Windows version", "Windows edition", "CPU architecture", "Administrator privileges", "Disk space",
            "Runtime dependencies", "Pending restart", "Existing installation", "Rollback readiness", "Server connection and certificate",
        });
        Find(Pc(), "Windows version").Detail.Should().StartWith("Windows 11 Pro 24H2"); // build >= 22000 is Windows 11
    }

    [Theory]
    [InlineData(17134)]
    [InlineData(10240)]
    public void Windows_older_than_1809_fails(int build) =>
        Find(Pc(build: build), "Windows version").Status.Should().Be(PrerequisiteStatus.Fail);

    [Theory]
    [InlineData("Core")]
    [InlineData("CoreSingleLanguage")]
    [InlineData("ServerStandard")]
    public void Home_and_server_editions_warn_but_do_not_block(string edition)
    {
        var results = SetupPrerequisites.Evaluate(Pc(edition: edition), Setup);
        results.Single(r => r.Name == "Windows edition").Status.Should().Be(PrerequisiteStatus.Warning);
        SetupPrerequisites.CanInstall(results).Should().BeTrue();
    }

    [Theory]
    [InlineData(Architecture.Arm64)]
    [InlineData(Architecture.X86)]
    public void Non_x64_fails(Architecture arch) =>
        Find(Pc(arch: arch), "CPU architecture").Status.Should().Be(PrerequisiteStatus.Fail);

    [Fact]
    public void Not_elevated_fails() =>
        SetupPrerequisites.CanInstall(SetupPrerequisites.Evaluate(Pc(admin: false), Setup)).Should().BeFalse();

    [Fact]
    public void Disk_space_counts_the_rollback_copy_of_an_existing_installation()
    {
        Find(Pc(freeInstall: 1536L * 1024 * 1024), "Disk space").Status.Should().Be(PrerequisiteStatus.Warning);
        var existing = new InstallerService.ExistingInstallation(true, new Version(1, 0, 2, 0), true, true, true);
        Find(Pc(freeInstall: 1536L * 1024 * 1024, existingBytes: Gb, existing: existing, lockVersion: new Version(1, 0, 2, 0)), "Disk space")
            .Status.Should().Be(PrerequisiteStatus.Fail);
        Find(Pc(freeInstall: 100L * 1024 * 1024), "Disk space").Detail.Should().Contain("Free space");
    }

    [Fact]
    public void A_nearly_full_separate_data_drive_fails() =>
        SetupPrerequisites.Evaluate(Pc(dataDrive: "D:", freeData: 50L * 1024 * 1024), Setup)
            .Single(r => r.Name == "Data disk space").Status.Should().Be(PrerequisiteStatus.Fail);

    [Fact]
    public void Missing_powershell_fails() =>
        Find(Pc(powershell: false), "Runtime dependencies").Status.Should().Be(PrerequisiteStatus.Fail);

    [Fact]
    public void A_pending_restart_warns_with_the_reason()
    {
        var r = Find(Pc(pending: new[] { "Windows Update" }), "Pending restart");
        r.Status.Should().Be(PrerequisiteStatus.Warning);
        r.Detail.Should().Contain("Windows Update");
    }

    [Fact]
    public void A_newer_installed_client_blocks_installation()
    {
        var existing = new InstallerService.ExistingInstallation(true, new Version(1, 0, 2, 5), true, true, true);
        var results = SetupPrerequisites.Evaluate(Pc(existing: existing, lockVersion: new Version(1, 0, 2, 5)), Setup);
        results.Single(r => r.Name == "Existing installation").Status.Should().Be(PrerequisiteStatus.Fail);
        SetupPrerequisites.CanInstall(results).Should().BeFalse();
    }

    [Fact]
    public void An_older_or_same_installation_is_reported_with_both_versions_and_kept_data()
    {
        var existing = new InstallerService.ExistingInstallation(true, new Version(1, 0, 2, 0), true, true, true);
        var r = Find(Pc(existing: existing, lockVersion: new Version(1, 0, 2, 0), existingBytes: Gb / 4), "Existing installation");
        r.Status.Should().Be(PrerequisiteStatus.Pass);
        r.Detail.Should().Contain("Agent 1.0.2.0").And.Contain("Lock Screen 1.0.2.0").And.Contain("installs 1.0.2.3").And.Contain("identity");
        Find(Pc(existing: existing, lockVersion: new Version(1, 0, 2, 0)), "Rollback readiness").Detail.Should().Contain("rollback snapshot");
    }

    [Fact]
    public void Mixed_or_incomplete_installations_warn()
    {
        var mixed = new InstallerService.ExistingInstallation(true, new Version(1, 0, 2, 0), true, true, true);
        Find(Pc(existing: mixed, lockVersion: new Version(1, 0, 1, 0)), "Existing installation").Status.Should().Be(PrerequisiteStatus.Warning);
        var noService = new InstallerService.ExistingInstallation(false, new Version(1, 0, 2, 0), true, true, true);
        Find(Pc(existing: noService, lockVersion: new Version(1, 0, 2, 0)), "Existing installation").Status.Should().Be(PrerequisiteStatus.Warning);
    }

    [Fact]
    public void Capture_reads_this_pc_without_throwing()
    {
        var snapshot = SetupPrerequisites.Capture();
        snapshot.Build.Should().BeGreaterThan(0);
        SetupPrerequisites.Evaluate(snapshot, Setup).Should().NotBeEmpty();
    }
}
