using System.IO;
using System.Text.RegularExpressions;
using FluentAssertions;
using GamingCafe.AgentSetup.Services;

namespace GamingCafe.Agent.Tests;

/// <summary>A partial installation must never be reported as complete, shown in green, or logged under the wrong version.</summary>
public sealed class InstallCompletionTests
{
    private static readonly ProtectionState Staged = new(false, false, "NeverEnabled", CredentialReadable: true, RecoveryVerified: false);
    private static readonly ProtectionState Active = new(true, true, "Healthy", CredentialReadable: true, RecoveryVerified: true);

    private static ClientHealthState Health(ProtectionState? protection, bool service = true, bool agent = true,
        bool lockScreen = true, bool identity = true) =>
        new(service, agent, lockScreen, LockScreenRunning: false, protection?.CredentialReadable ?? false,
            protection?.RecoveryVerified ?? false, protection?.Healthy ?? false, identity, "1.0.2.12", protection);

    [Fact]
    public void AStagedOrActiveInstallationWithEverythingInPlace_Passes()
    {
        InstallerService.FailedMandatoryChecks(Health(Staged)).Should().BeEmpty();
        InstallerService.FailedMandatoryChecks(Health(Active)).Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, true, true, true, "service is not running")]
    [InlineData(true, false, true, true, "Client Agent is not installed")]
    [InlineData(true, true, false, true, "Lock Screen is not installed")]
    [InlineData(true, true, true, false, "identity.bin")]
    public void EveryMissingPiece_StopsSetupFromReportingSuccess(bool service, bool agent, bool lockScreen, bool identity,
        string expected)
    {
        foreach (var protection in new[] { Staged, Active })
            InstallerService.FailedMandatoryChecks(Health(protection, service, agent, lockScreen, identity))
                .Should().ContainSingle().Which.Should().Contain(expected);
    }

    [Fact]
    public void AnUnreportedState_AMissingCredential_AndProtectionNeedingRecovery_AllFail()
    {
        InstallerService.FailedMandatoryChecks(Health(null)).Should().ContainSingle().Which.Should().Contain("did not report");
        InstallerService.FailedMandatoryChecks(Health(Staged with { CredentialReadable = false }))
            .Should().ContainSingle().Which.Should().Contain("password");
        InstallerService.FailedMandatoryChecks(Health(new ProtectionState(true, false, "StorageUntrusted", true, false)))
            .Should().ContainSingle().Which.Should().Contain("StorageUntrusted");
    }

    [Fact]
    public void TheCompletionPage_IsOnlyReachedThroughTheHealthCheck()
    {
        var viewModel = File.ReadAllText(Source("Client", "Setup", "ViewModels", "MainViewModel.cs"));

        Regex.Matches(viewModel, @"InstallSucceeded = true;").Should().ContainSingle();
        Regex.Matches(viewModel, @"CurrentStep = 4;").Should().ContainSingle();
        viewModel.Should().MatchRegex(@"(?s)void CompleteInstall\(.*?FailedMandatoryChecks\(health\).*?InstallSucceeded = true;");
    }

    [Fact]
    public void AFailedInstallation_IsShownInRed()
    {
        var window = File.ReadAllText(Source("Client", "Setup", "MainWindow.xaml"));

        window.Should().MatchRegex(
            @"(?s)\{Binding InstallProgressText\}.*?\{Binding InstallFailed\}"" Value=""True"">\s*<Setter Property=""Foreground"" Value=""#EF4444""/>");
    }

    [Fact]
    public void TheSetupVersion_IsTheProductVersion_NotThePinnedAssemblyVersion()
    {
        var assembly = typeof(InstallerService).Assembly;
        var file = System.Diagnostics.FileVersionInfo.GetVersionInfo(assembly.Location).FileVersion;

        InstallerService.ProductVersion.Should().Be(file);
    }

    private static string Source(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine([dir.FullName, .. parts]);
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException(Path.Combine(parts));
    }
}
