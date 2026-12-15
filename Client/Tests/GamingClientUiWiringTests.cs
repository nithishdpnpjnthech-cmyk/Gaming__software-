using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace GamingCafe.Agent.Tests;

/// <summary>
/// T04: the Gaming Client (dashboard, game library, session information, messages, extension requests) and the Recovery Center
/// are WPF windows in Client/LockScreen whose behaviour sits in code-behind. A button with no handler, a handler that nobody
/// subscribed to, or an overlay that takes keyboard focus away from a running game are all invisible to unit tests of the view
/// model, so this reads the XAML and code-behind and pins the structure: nothing is a dead control, every overlay event has a
/// subscriber, and the overlays that appear during play never activate.
/// </summary>
public class GamingClientUiWiringTests
{
    private static readonly string LockScreenDirectory = Path.Combine(FindRepoRoot(), "Client", "LockScreen");

    private static IEnumerable<string> Views() =>
        Directory.EnumerateFiles(LockScreenDirectory, "*.xaml").Where(f => File.Exists(f + ".cs"));

    [Fact]
    public void TheGamingClientHasTheViewsThisTestChecks()
    {
        Views().Select(Path.GetFileName).Should().Contain(new[]
        {
            "MainWindow.xaml", "RecoveryCenterWindow.xaml", "QuickHudWindow.xaml", "SessionNotificationWindow.xaml", "MaintenanceWindow.xaml",
        }, "the file names are how the Recovery Center, HUD and notification overlay are found");
    }

    [Fact]
    public void EveryButton_DoesSomething()
    {
        foreach (var view in Views())
        {
            var xaml = File.ReadAllText(view);
            foreach (Match button in Regex.Matches(xaml, @"<Button\b([^>]*)>", RegexOptions.Singleline))
            {
                var attributes = button.Groups[1].Value;
                (attributes.Contains("Click=\"") || attributes.Contains("Command=\"") || attributes.Contains("IsCancel=\"True\""))
                    .Should().BeTrue($"a button in {Path.GetFileName(view)} near line {xaml[..button.Index].Count(c => c == '\n') + 1} has no Click, Command or IsCancel");
            }
        }
    }

    [Fact]
    public void EveryClickHandler_IsDefined_AndNotAnEmptyStub()
    {
        foreach (var view in Views())
        {
            var code = File.ReadAllText(view + ".cs");
            foreach (var name in Regex.Matches(File.ReadAllText(view), "Click=\"(\\w+)\"").Select(m => m.Groups[1].Value).Distinct())
            {
                var definition = Regex.Match(code, @"void\s+" + name + @"\s*\([^)]*\)\s*(\{|=>)");
                definition.Success.Should().BeTrue($"{Path.GetFileName(view)} binds Click=\"{name}\" but the code-behind does not define it");

                if (definition.Groups[1].Value == "{")
                {
                    var body = BlockAfter(code, definition.Index + definition.Length);
                    body.Split('\n').Count(l => l.Trim().Length > 0 && !l.Trim().StartsWith("//")).Should()
                        .BeGreaterThan(0, $"{name} is an empty stub");
                    body.Should().NotContain("NotImplementedException", $"{name} is unfinished");
                }
            }
        }
    }

    [Fact]
    public void NoUnfinishedMarkersRemainInTheGamingClient()
    {
        var sources = Directory.EnumerateFiles(LockScreenDirectory, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml")) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
        foreach (var file in sources)
        {
            var text = File.ReadAllText(file);
            text.Should().NotContain("NotImplementedException", file);
            Regex.IsMatch(text, @"\b(TODO|FIXME)\b").Should().BeFalse($"{file} has an unfinished marker");
        }
    }

    [Theory]
    [InlineData("QuickHudWindow")]
    [InlineData("SessionNotificationWindow")]
    public void EveryEventTheOverlayRaises_HasASubscriberInTheMainWindow(string overlay)
    {
        var overlayCode = File.ReadAllText(Path.Combine(LockScreenDirectory, overlay + ".xaml.cs"));
        var mainCode = File.ReadAllText(Path.Combine(LockScreenDirectory, "MainWindow.xaml.cs"));

        var events = Regex.Matches(overlayCode, @"public event EventHandler\?\s+(\w+);").Select(m => m.Groups[1].Value).ToArray();
        events.Should().NotBeEmpty();
        foreach (var name in events)
        {
            Regex.IsMatch(mainCode, @"\.\s*" + name + @"\s*\+=").Should().BeTrue($"{overlay}.{name} is raised but nothing in MainWindow handles it, so its button would do nothing");
            overlayCode.Should().Contain(name + "?.Invoke", $"{overlay} declares {name} but never raises it");
        }
    }

    [Theory]
    [InlineData("QuickHudWindow")]
    [InlineData("SessionNotificationWindow")]
    [InlineData("SecondaryOverlayWindow")]
    public void OverlaysShownDuringPlay_NeverTakeFocusFromTheGame(string window)
    {
        var xaml = File.ReadAllText(Path.Combine(LockScreenDirectory, window + ".xaml"));
        xaml.Should().Contain("ShowActivated=\"False\"", $"{window} must not activate when it appears");

        if (window != "SecondaryOverlayWindow")
        {
            // The mouse must not activate it either: WM_MOUSEACTIVATE answered with MA_NOACTIVATE (3).
            var code = File.ReadAllText(Path.Combine(LockScreenDirectory, window + ".xaml.cs"));
            code.Should().Contain("MaNoActivate = 3", $"{window} must answer WM_MOUSEACTIVATE with MA_NOACTIVATE");
        }
    }

    private static string BlockAfter(string code, int openBraceEnd)
    {
        int depth = 1, i = openBraceEnd;
        while (depth > 0 && i < code.Length)
        {
            depth += (code[i] == '{' ? 1 : 0) - (code[i] == '}' ? 1 : 0);
            i++;
        }
        return code[openBraceEnd..(i - 1)];
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GamingCafe.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root (GamingCafe.slnx) not found.");
    }
}
