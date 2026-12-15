using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.AgentSetup.Services;
using Xunit;

namespace GamingCafe.Agent.Tests;

/// <summary>
/// The setup wizard runs the same Install-ClientSuite.ps1 as an administrator would. Regression for "the graphical installer
/// failed while the PowerShell installer succeeded": the wizard redirected both output streams but read only standard error,
/// and only after the script exited, so a script that wrote more than a pipe buffer of output never finished.
/// These tests run real Windows PowerShell processes against throw-away scripts; nothing is installed.
/// </summary>
public sealed class InstallerScriptRunnerTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("gcms-installer-runner-");

    public void Dispose()
    {
        try { _dir.Delete(recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string Script(string body)
    {
        var path = Path.Combine(_dir.FullName, Guid.NewGuid().ToString("N") + ".ps1");
        File.WriteAllText(path, body);
        return path;
    }

    private Task<InstallerService.ScriptRunResult> RunAsync(string script, TimeSpan? timeout = null, List<string>? progress = null) =>
        InstallerService.RunInstallerScriptAsync(script, [], line => { lock (_dir) progress?.Add(line); },
            timeout ?? TimeSpan.FromMinutes(2), logDirectory: Path.Combine(_dir.FullName, "logs"));

    [Fact]
    public async Task LargeOutputOnBothStreams_DoesNotDeadlock_AndIsLogged()
    {
        // ~400 KB on standard output and ~200 KB on standard error: far beyond any pipe buffer.
        var script = Script("""
            1..4000 | ForEach-Object { Write-Host ("[OK] step $_ " + ('x' * 80)) }
            1..2000 | ForEach-Object { [Console]::Error.WriteLine("diagnostic $_ " + ('y' * 80)) }
            Write-Host 'Installation mode: Upgrade (installed: 1.0.1.0, package: 1.0.2.0)'
            exit 0
            """);
        var progress = new List<string>();
        var stopwatch = Stopwatch.StartNew();

        var result = await RunAsync(script, progress: progress);

        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(2));
        result.Succeeded.Should().BeTrue();
        result.Output.Should().Contain("step 4000").And.Contain("diagnostic 2000");
        result.LogPath.Should().NotBeNull();
        File.ReadAllText(result.LogPath!).Should().Contain("Installation mode: Upgrade")
            .And.StartWith($"GamingCafe Client setup {InstallerService.ProductVersion}\r\n");
        lock (_dir) progress.Should().Contain(line => line.StartsWith("Installation mode:"));
    }

    [Fact]
    public async Task AFailingScript_ReportsItsOwnReason_NotAGenericMessage()
    {
        var script = Script("""
            Write-Host 'Client package version: 1.0.2.0'
            throw 'A newer Client (1.0.3.0) is installed than this package (1.0.2.0). Nothing was changed.'
            """);

        var result = await RunAsync(script);

        result.Succeeded.Should().BeFalse();
        result.ExitCode.Should().NotBe(0);
        result.Summary.Should().Contain("A newer Client (1.0.3.0) is installed").And.NotContain("CategoryInfo");
    }

    [Fact]
    public async Task AScriptWaitingForConsoleInput_FailsInsteadOfHanging()
    {
        var script = Script("""
            $answer = Read-Host 'Type ENABLE'
            if ($answer -ne 'ENABLE') { throw 'No confirmation was given.' }
            """);

        var result = await RunAsync(script, TimeSpan.FromSeconds(60));

        result.Succeeded.Should().BeFalse();
        result.Summary.Should().NotContain("did not finish within");
    }

    [Fact]
    public async Task AHungScript_IsStoppedAtTheTimeout()
    {
        var script = Script("Start-Sleep -Seconds 300");

        var result = await RunAsync(script, TimeSpan.FromSeconds(3));

        result.Succeeded.Should().BeFalse();
        result.Summary.Should().Contain("did not finish within");
    }

    [Fact]
    public void SummarizeFailure_StripsWindowsPowerShellDecoration()
    {
        var lines = new[]
        {
            @"C:\Program Files\GamingCafe\SetupStaging\abc\Scripts\Install-ClientSuite.ps1 : The Client package is inconsistent.",
            "At line:1 char:1",
            "+ throw 'x'",
            "    + CategoryInfo          : OperationStopped: (:) [], RuntimeException",
        };

        InstallerService.SummarizeFailure(lines).Should().Be("The Client package is inconsistent.");
        InstallerService.SummarizeFailure(["+ CategoryInfo : x", "At line:2"]).Should().BeEmpty();
    }

    [Fact]
    public void EndpointMigrationOutcome_IsReportedToTheOperator()
    {
        InstallerService.DescribeEndpointMigration("[out] ENDPOINT-MIGRATION: OK https://cafe-server:5022\n").Should().Contain("existing device identity");
        InstallerService.DescribeEndpointMigration("[err] WARNING: ENDPOINT-MIGRATION: FAILED (the new server certificate is not trusted on this PC). The PC still uses old:5022")
            .Should().Contain("NOT changed").And.Contain("not trusted");
        InstallerService.DescribeEndpointMigration("[out] [OK] Deployment verified").Should().BeNull();
    }

    [Fact]
    public void StagingAndLogs_LiveUnderProgramFiles_NotTheSharedProgramDataFolder()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        InstallerService.StagingParentDir.Should().StartWith(programFiles);
        InstallerService.SetupLogDir.Should().StartWith(programFiles);
    }
}
