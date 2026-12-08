using System.Diagnostics;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Controls;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Mouse in the page: pointer, buttons, wheel, no clutter (input.js, app.css, MainLayout).</summary>
public class MouseInputTests
{
    private static string Read(string relative) =>
        File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    private static string Js() => Read("src/Couchbox.Launcher/wwwroot/js/input.js");

    private static string Css() => Read("src/Couchbox.Launcher/wwwroot/app.css");

    [Theory]
    [InlineData("pointerdown")]
    [InlineData("pointerup")]
    [InlineData("mousedown")]
    [InlineData("click")]
    [InlineData("auxclick")]
    [InlineData("contextmenu")]
    [InlineData("mousemove")]
    [InlineData("wheel")]
    [InlineData("dragstart")]
    [InlineData("selectstart")]
    public void Listener_present(string name) => Assert.Contains("\"" + name + "\"", Js());

    [Fact]
    public void Contextmenu_and_dragstart_are_prevented()
    {
        var js = Js();
        Assert.Contains("event.type === \"contextmenu\"", js);
        Assert.Contains("event.preventDefault(); // never a right-click menu", js);
        Assert.Contains("state.stopEvent = (event) => event.preventDefault();", js);
        Assert.Contains("addEventListener(\"dragstart\", state.stopEvent", js);
    }

    [Fact]
    public void Pointer_idles_out_after_three_seconds() => Assert.Contains("POINTER_IDLE_MS: 3000", Js());

    [Fact]
    public void Keys_and_pad_hide_the_pointer()
    {
        var js = Js();
        Assert.Contains("addEventListener(\"keydown\", state.onAnyKey", js);
        Assert.Contains("state.hidePointer();", js);
    }

    [Fact]
    public void Mouse_actions_go_to_dotnet_and_ignore_synthetic_clicks()
    {
        var js = Js();
        Assert.Contains("invokeMethodAsync(\"OnMouseAction\", action)", js);
        Assert.Contains("if (synthetic)", js);
    }

    [Fact]
    public void Pointer_element_is_drawn_by_the_page_and_ignores_the_mouse()
    {
        var layout = Read("src/Couchbox.Launcher/Components/Layout/MainLayout.razor");
        Assert.Contains("id=\"cbx-pointer\"", layout);
        Assert.Contains("<svg", layout);
        Assert.Contains("OnMouseAction", layout);
        var rule = Regex.Match(Css(), @"#cbx-pointer\s*\{[^}]*\}").Value;
        Assert.Contains("pointer-events: none;", rule);
        Assert.Contains("position: fixed;", rule);
        Assert.Matches(@"width:\s*[\d.]+vh", rule);
    }

    [Fact]
    public void System_pointer_stays_hidden_and_nothing_is_selectable()
    {
        var css = Css();
        var html = Regex.Match(css, @"html,\s*body\s*\{[^}]*\}").Value;
        Assert.Contains("cursor: none;", html);
        Assert.Contains("user-select: none;", html);
        Assert.Contains("-webkit-user-select: none;", html);
        Assert.Matches(@"img\s*\{[^}]*-webkit-user-drag:\s*none", css);
    }

    [Fact]
    public void Hover_never_changes_size_or_position()
    {
        foreach (Match m in Regex.Matches(Css(), @":hover[^{]*\{([^}]*)\}"))
        {
            Assert.DoesNotMatch(@"transform|scale|width|height|padding|margin|font-size|zoom", m.Groups[1].Value);
        }
    }

    [Theory]
    [InlineData("back", NavCommand.Back)]
    [InlineData("home", NavCommand.Home)]
    [InlineData("settings", NavCommand.OpenSettings)]
    public void Mouse_words_map_to_commands(string word, NavCommand expected) =>
        Assert.Equal(expected, ControlActions.FromMouseWord(word));

    [Theory]
    [InlineData("select")]
    [InlineData("nothing")]
    [InlineData("")]
    [InlineData(null)]
    public void Other_words_do_nothing(string? word) => Assert.Null(ControlActions.FromMouseWord(word));

    [Fact]
    public void Back_from_the_pin_pad_leaves_settings()
    {
        var nav = new LauncherNavigation(new PinSession());
        nav.Apply(NavCommand.OpenSettings);
        Assert.True(nav.NeedsPin);
        nav.Apply(ControlActions.FromMouseWord("back")!.Value);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    [Fact]
    public void Settings_from_the_tiles_asks_the_pin_once_and_inside_goes_to_the_menu()
    {
        var session = new PinSession();
        var nav = new LauncherNavigation(session);
        nav.Apply(ControlActions.FromMouseWord("settings")!.Value);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.True(nav.NeedsPin);

        nav.SyncFromPath("/settings");
        session.Unlock();
        nav.SyncFromPath("/settings/network");
        nav.Apply(ControlActions.FromMouseWord("settings")!.Value);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.True(session.IsUnlocked); // no second PIN
    }

    [Fact]
    public void Home_inside_settings_goes_to_the_tiles()
    {
        var session = new PinSession();
        var nav = new LauncherNavigation(session);
        nav.SyncFromPath("/settings");
        session.Unlock();
        nav.Apply(ControlActions.FromMouseWord("home")!.Value);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    // Runs the pure functions of input.js under node, if node is installed (skipped otherwise).
    [Fact]
    public void Pure_mapping_functions_under_node()
    {
        var script = """
            const fs = require('fs');
            const window = { };
            new Function('window', 'document', fs.readFileSync(process.argv[2], 'utf8'))(window, {});
            const c = window.couchboxInput;
            const eq = (a, b, m) => { if (a !== b) { console.log('FAIL ' + m + ': ' + a + ' != ' + b); process.exit(1); } };
            eq(c.mouseAction(0), 'select', 'left');
            eq(c.mouseAction(1), 'home', 'middle');
            eq(c.mouseAction(2), 'back', 'right');
            eq(c.mouseAction(3), 'back', 'side back');
            eq(c.mouseAction(4), 'nothing', 'side forward');
            eq(c.mouseAction(7), 'nothing', 'unknown');
            c.setMaps({ mouse: { left: 'back', right: 'select', middle: 'settings', back: 'nothing', forward: 'home' } });
            eq(c.mouseAction(0), 'back', 'pushed left');
            eq(c.mouseAction(2), 'select', 'pushed right');
            eq(c.mouseAction(4), 'home', 'pushed forward');
            eq(c.moved(1, 1), false, 'jitter');
            eq(c.moved(2, 0), true, 'move');
            eq(c.wheelPixels(10, 0, 500), 10, 'px');
            eq(c.wheelPixels(3, 1, 500), 120, 'lines');
            eq(c.wheelPixels(1, 2, 500), 500, 'pages');
            eq(c.POINTER_IDLE_MS, 3000, 'idle');
            console.log('OK');
            """;
        var dir = Path.Combine(Path.GetTempPath(), "cbx-mouse-js-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "check.js");
            File.WriteAllText(file, script);
            var jsPath = Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/wwwroot/js/input.js");
            var info = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true };
            info.ArgumentList.Add(file);
            info.ArgumentList.Add(jsPath);
            Process? p;
            try
            {
                p = Process.Start(info);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return; // no node here: the text checks above still run
            }

            var output = p!.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.True(p.ExitCode == 0 && output.Trim() == "OK", output);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
