using Bunit;
using Couchbox.Launcher.Components;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Hosting;
using Couchbox.Launcher.Settings;
using Couchbox.Launcher.Themes;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Couchbox.Tests;

public class LauncherNavigationTests
{
    [Fact]
    public void Arrows_move_across_the_home_row_and_stop_at_the_ends()
    {
        var nav = new LauncherNavigation();
        Assert.Equal("plex", nav.FocusId);
        nav.Apply(NavCommand.Left);
        Assert.Equal("plex", nav.FocusId);
        nav.Apply(NavCommand.Right);
        Assert.Equal("games", nav.FocusId);
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Right);
        Assert.Equal("settings", nav.FocusId);
        nav.Apply(NavCommand.Right);
        Assert.Equal("settings", nav.FocusId);
        nav.Apply(NavCommand.Down);
        Assert.Equal("settings", nav.FocusId);
    }

    [Fact]
    public void Enter_opens_a_tile_and_back_returns_to_it()
    {
        var nav = new LauncherNavigation();
        nav.Apply(NavCommand.Right);
        Assert.Null(nav.Apply(NavCommand.Select));
        Assert.Equal(LauncherScreen.Games, nav.Screen);
        Assert.Equal("back", nav.FocusId);
        nav.Apply(NavCommand.Down);
        Assert.Equal("back", nav.FocusId);
        Assert.Null(nav.Apply(NavCommand.Back));
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal("games", nav.FocusId);
    }

    [Fact]
    public void Esc_backspace_f12_and_homepage_map_to_back_and_home()
    {
        Assert.Equal(NavCommand.Back, KeyMap.From("Escape", "Escape"));
        Assert.Equal(NavCommand.Back, KeyMap.From("Backspace", "Backspace"));
        Assert.Equal(NavCommand.Select, KeyMap.From("Enter", "Enter"));
        Assert.Equal(NavCommand.Home, KeyMap.From("F12", "F12"));
        Assert.Equal(NavCommand.Home, KeyMap.From("GoHome", "BrowserHome"));
        Assert.Equal(NavCommand.Home, KeyMap.From("BrowserHome", "BrowserHome"));
        Assert.Null(KeyMap.From("Home", "Home"));
    }

    [Fact]
    public void Home_from_a_page_returns_to_the_tile_that_opened_it()
    {
        var nav = new LauncherNavigation();
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Status, nav.Screen);
        Assert.Equal("home", nav.Apply(NavCommand.Home));
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal("status", nav.FocusId);
    }

    [Fact]
    public void Settings_list_moves_up_and_down()
    {
        var nav = new LauncherNavigation();
        nav.SetTargets(
        [
            new FocusTarget("settings-check", "Check for updates", 0, 0),
            new FocusTarget("settings-reboot", "Reboot", 1, 0),
            new FocusTarget("back", "Back", 2, 0),
        ],
        "settings-check");
        nav.Apply(NavCommand.Down);
        Assert.Equal("settings-reboot", nav.FocusId);
        nav.Apply(NavCommand.Up);
        Assert.Equal("settings-check", nav.FocusId);
        nav.Apply(NavCommand.Left);
        Assert.Equal("settings-check", nav.FocusId);
    }
}

public class UpdateScreenTests
{
    [Fact]
    public void A_failed_refresh_keeps_the_progress_and_done_asks_for_a_reboot()
    {
        var view = UpdateView.Idle("Installing the update.");
        var stuck = UpdateScreen.Reduce(view, null, DateTimeOffset.Parse("2026-11-29T15:00:00Z"));
        Assert.Equal("Installing the update.", stuck.Message);
        Assert.Equal("Could not refresh the status.", stuck.Warning);
        Assert.False(stuck.StopPolling);

        var done = UpdateScreen.Reduce(
            view,
            new UpdateBody("done", "0.3.1", "finished", "tail"),
            DateTimeOffset.Parse("2026-11-29T15:04:00Z"));
        Assert.Equal("Installed 0.3.1. Reboot to start it.", done.Message);
        Assert.True(done.ShowReboot);
        Assert.True(done.FocusReboot);
        Assert.False(done.ShowApply);
        Assert.True(done.StopPolling);
    }
}

public class LauncherChoiceTests
{
    [Fact]
    public void A_missing_file_means_the_new_launcher_and_classic_survives()
    {
        var path = Path.Combine(Path.GetTempPath(), "couchbox-launcher-" + Guid.NewGuid().ToString("N"));
        var choice = new LauncherChoice(path);
        Assert.Equal(LauncherChoice.Blazor, choice.Read());
        choice.Write("classic");
        Assert.Equal("classic\n", File.ReadAllText(path));
        Assert.Equal(LauncherChoice.Classic, choice.Read());
        choice.Write("nope");
        Assert.Equal(LauncherChoice.Blazor, choice.Read());
        File.Delete(path);
    }
}

public class ThemeCatalogTests
{
    [Fact]
    public void The_tv_theme_is_the_only_registered_look_and_pages_do_not_own_its_colors()
    {
        var catalog = new ThemeCatalog();
        Assert.Equal("tv", catalog.Active.Id);
        Assert.Equal("TV", catalog.Active.DisplayName);
        Assert.Equal("#f0b429", catalog.Active.Focus);
        Assert.Single(catalog.All);
        var root = RepoRoot();
        var css = File.ReadAllText(Path.Combine(root, "src/Couchbox.Launcher/wwwroot/couchbox-launcher.css"));
        Assert.DoesNotContain("#f0b429", css);
        Assert.Contains("var(--cb-focus)", css);
        var shell = File.ReadAllText(Path.Combine(root, "src/Couchbox.Launcher/Components/LauncherShell.razor"));
        Assert.DoesNotContain("#f0b429", shell);
        Assert.Contains("Plex", shell);
        Assert.Contains("Games", shell);
        Assert.Contains("Status", shell);
        Assert.Contains("Settings", shell);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VERSION")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not find the repository root.");
    }
}

public class LauncherShellTests : BunitContext
{
    private readonly FakeHost _host = new();

    public LauncherShellTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<ILauncherHost>(_host);
        Services.AddSingleton<IThemeCatalog>(new ThemeCatalog());
    }

    [Fact]
    public async Task Right_arrow_moves_the_focus_ring_to_games()
    {
        var cut = Render<LauncherShell>();
        Assert.Equal("plex", cut.Find(".cb-tile.is-focused").GetAttribute("data-id"));
        await cut.Find(".cb-shell").KeyDownAsync(new KeyboardEventArgs { Key = "ArrowRight", Code = "ArrowRight" });
        Assert.Equal("games", cut.Find(".cb-tile.is-focused").GetAttribute("data-id"));
        Assert.Equal("games", cut.Find(".cb-shell").GetAttribute("data-focus"));
    }

    [Fact]
    public async Task Enter_then_escape_returns_to_the_same_tile()
    {
        var cut = Render<LauncherShell>();
        await Press(cut, "ArrowRight");
        await Press(cut, "Enter");
        Assert.Equal("Games", cut.Find(".cb-shell").GetAttribute("data-screen"));
        Assert.Contains("placeholder", cut.Find(".cb-panel").TextContent, StringComparison.OrdinalIgnoreCase);
        await Press(cut, "Escape");
        Assert.Equal("Home", cut.Find(".cb-shell").GetAttribute("data-screen"));
        Assert.Equal("games", cut.Find(".cb-tile.is-focused").GetAttribute("data-id"));
    }

    [Fact]
    public async Task A_finished_install_focuses_reboot_and_says_so()
    {
        _host.Update = new UpdateBody("done", "0.3.1", "finished", "wrote the slot");
        var cut = Render<LauncherShell>();
        await Press(cut, "ArrowRight");
        await Press(cut, "ArrowRight");
        await Press(cut, "ArrowRight");
        await Press(cut, "Enter");
        Assert.Equal("Settings", cut.Find(".cb-shell").GetAttribute("data-screen"));
        Assert.Contains("Installed 0.3.1. Reboot to start it.", cut.Markup);
        Assert.Equal("settings-reboot", cut.Find(".cb-choice.is-focused").GetAttribute("data-id"));
        Assert.Contains("reboot-ready", cut.Find(".cb-choice.is-focused").GetAttribute("class"));
        Assert.Contains("wrote the slot", cut.Find(".cb-log").TextContent);
        Assert.DoesNotContain("Update now", cut.Markup);
    }

    [Fact]
    public async Task F12_and_the_homepage_key_return_home()
    {
        var cut = Render<LauncherShell>();
        await Press(cut, "Enter");
        Assert.Equal("Plex", cut.Find(".cb-shell").GetAttribute("data-screen"));
        await cut.Find(".cb-shell").KeyDownAsync(new KeyboardEventArgs { Key = "GoHome", Code = "BrowserHome" });
        Assert.Equal("Home", cut.Find(".cb-shell").GetAttribute("data-screen"));
        Assert.Contains("home", _host.Actions);
        await Press(cut, "Enter");
        await Press(cut, "F12");
        Assert.Equal("Home", cut.Find(".cb-shell").GetAttribute("data-screen"));
    }

    private static async Task Press(IRenderedComponent<LauncherShell> cut, string key)
    {
        await cut.Find(".cb-shell").KeyDownAsync(new KeyboardEventArgs { Key = key, Code = key });
    }

    private sealed class FakeHost : ILauncherHost
    {
        public List<string> Actions { get; } = [];

        public UpdateBody? Update { get; set; } = new("idle", "", "", "");

        public Task<string> VersionAsync() => Task.FromResult("0.3.0");

        public Task<string> LauncherModeAsync() => Task.FromResult(LauncherChoice.Blazor);

        public Task SetLauncherModeAsync(string mode)
        {
            Actions.Add(mode);
            return Task.CompletedTask;
        }

        public Task<string> OpenPlexAsync()
        {
            Actions.Add("plex");
            return Task.FromResult("Plex HTPC is not installed yet. Download it, or open Plex Web.");
        }

        public Task<string> OpenPlexWebAsync() => Task.FromResult("Opening Plex Web.");

        public Task InstallPlexAsync() => Task.CompletedTask;

        public Task<(string State, string Message)> PlexInstallStatusAsync() =>
            Task.FromResult(("idle", ""));

        public Task<string> DiagnosticsAsync(bool refresh) =>
            Task.FromResult("Video path: software");

        public Task<UpdateBody?> UpdateStatusAsync() => Task.FromResult(Update);

        public Task<(string? Available, string Message)> CheckUpdateAsync() =>
            Task.FromResult<(string?, string)>((null, "This is the newest one this box can see."));

        public Task StartUpdateAsync() => Task.CompletedTask;

        public Task RebootAsync() => Task.CompletedTask;

        public Task HomeAsync()
        {
            Actions.Add("home");
            return Task.CompletedTask;
        }
    }
}
