using Bunit;
using Couchbox.Launcher.Components;
using Couchbox.Launcher.Games;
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
    public void A_Pi_4_home_row_has_no_Plex_tile()
    {
        var nav = new LauncherNavigation();
        nav.UseBoard("rpi4");
        Assert.Equal("games", nav.FocusId);
        Assert.DoesNotContain(nav.Targets, target => target.Id == "plex");
        nav.Apply(NavCommand.Right);
        Assert.Equal("status", nav.FocusId);
    }

    [Fact]
    public void Enter_opens_a_tile_and_back_returns_to_it()
    {
        var nav = new LauncherNavigation();
        nav.Apply(NavCommand.Right);
        Assert.Null(nav.Apply(NavCommand.Select));
        Assert.Equal(LauncherScreen.Games, nav.Screen);
        Assert.Equal("search", nav.FocusId);
        nav.Apply(NavCommand.Down);
        Assert.Equal("search", nav.FocusId);
        Assert.Null(nav.Apply(NavCommand.Back));
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal("games", nav.FocusId);
    }

    [Fact]
    public void Esc_backspace_f12_and_homepage_map_to_back_and_home()
    {
        Assert.Equal(NavCommand.Back, KeyMap.From("Escape", "Escape"));
        Assert.Equal(NavCommand.Back, KeyMap.From("Backspace", "Backspace"));
        Assert.Equal(NavCommand.Back, KeyMap.From("BrowserBack", "BrowserBack"));
        Assert.Equal(NavCommand.Back, KeyMap.From("GoBack", "GoBack"));
        Assert.Equal(NavCommand.Select, KeyMap.From("Enter", "Enter"));
        Assert.Equal(NavCommand.Home, KeyMap.From("F12", "F12"));
        Assert.Equal(NavCommand.Home, KeyMap.From("GoHome", "BrowserHome"));
        Assert.Equal(NavCommand.Home, KeyMap.From("BrowserHome", "BrowserHome"));
        Assert.Null(KeyMap.From("Home", "Home"));
        Assert.True(KeyMap.HeldSelect(true, "Enter", "Enter"));
        Assert.False(KeyMap.HeldSelect(false, "Enter", "Enter"));
        Assert.False(KeyMap.HeldSelect(true, "ArrowDown", "ArrowDown"));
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

    [Theory]
    [InlineData("games", 1)]
    [InlineData("status", 2)]
    [InlineData("settings", 3)]
    [InlineData("plex", 0)]
    public void Esc_from_a_first_level_page_returns_to_that_tile(string tile, int stepsRight)
    {
        var nav = new LauncherNavigation();
        for (var i = 0; i < stepsRight; i++)
        {
            nav.Apply(NavCommand.Right);
        }

        nav.Apply(NavCommand.Select);
        Assert.NotEqual(LauncherScreen.Home, nav.Screen);
        Assert.Equal(1, nav.Depth);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal(0, nav.Depth);
        Assert.Equal(tile, nav.FocusId);
        Assert.Equal(LauncherNavigation.HomeTargets, nav.Targets);
    }

    [Fact]
    public void Esc_from_system_returns_to_settings_then_to_the_tiles()
    {
        var nav = new LauncherNavigation();
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal("cat-system", nav.FocusId);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal("cat-system", nav.FocusId);
        Assert.Equal(1, nav.Depth);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal("settings", nav.FocusId);
        Assert.Equal(0, nav.Depth);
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
        Assert.Equal(100, done.Percent);
        Assert.Equal("Ready to restart", done.Stage);
        Assert.False(done.ShowCheck);
        Assert.True(done.ShowReboot);
        Assert.True(done.FocusReboot);
        Assert.False(done.ShowApply);
        Assert.True(done.StopPolling);
    }
}

public class BoxClockTests
{
    [Fact]
    public void A_named_zone_converts_utc_and_a_missing_file_uses_the_system_zone()
    {
        var instant = new DateTimeOffset(2026, 11, 29, 17, 40, 28, TimeSpan.Zero);
        var eastern = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        Assert.Equal("12:40:28 America/New_York", BoxClock.Format(instant, eastern));
        Assert.Equal("17:40:28 UTC", BoxClock.Format(instant, TimeZoneInfo.Utc));

        var path = Path.Combine(Path.GetTempPath(), "couchbox-tz-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(TimeZoneInfo.Utc.Id, BoxClock.Resolve(path, TimeZoneInfo.Utc).Id);
        File.WriteAllText(path, "America/New_York\n");
        Assert.Equal("America/New_York", BoxClock.Resolve(path, TimeZoneInfo.Utc).Id);
        File.WriteAllText(path, "Not/AZone\n");
        Assert.Equal(TimeZoneInfo.Utc.Id, BoxClock.Resolve(path, TimeZoneInfo.Utc).Id);
        File.Delete(path);
        Assert.Equal("UTC", TimeZones.CurrentId("", TimeZoneInfo.Utc));
        Assert.Equal("UTC", TimeZones.CurrentId("Etc/UTC", TimeZoneInfo.Utc));
        Assert.Equal("America/Chicago", TimeZones.CurrentId("America/Chicago", TimeZoneInfo.Utc));
        Assert.True(TimeZones.IsCurrent("America/Chicago", TimeZones.Find("central")!.Value, TimeZoneInfo.Utc));

        var css = File.ReadAllText(Path.Combine(FindRepo(), "src/Couchbox.Launcher/wwwroot/couchbox-launcher.css"));
        Assert.Contains(".cb-panel", css);
        Assert.Contains("overflow: hidden;", css);
        Assert.DoesNotContain("overflow: auto;\n}", css);
        Assert.Contains("padding: 18px 16px;", css);
        Assert.Contains("border-left-color: var(--cb-focus);", css);
    }

    private static string FindRepo()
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
        choice.Write("classic");
        choice.MigrateClassicOnce();
        Assert.Equal(LauncherChoice.Blazor, choice.Read());
        choice.Write("classic");
        choice.MigrateClassicOnce();
        Assert.Equal(LauncherChoice.Classic, choice.Read());
        File.Delete(path);
    }
}

public class ThemeCatalogTests
{
    [Fact]
    public void The_default_look_is_tv_and_pages_do_not_own_its_colors()
    {
        var catalog = new ThemeCatalog();
        Assert.Equal("tv", catalog.Active.Id);
        Assert.Equal("TV", catalog.Active.DisplayName);
        Assert.Equal("#f0b429", catalog.Active.Focus);
        Assert.Equal(["tv", "lcars"], catalog.All.Select(theme => theme.Id).Take(2));
        Assert.Equal("#ff9900", catalog.Get("lcars").Focus);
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
    public async Task Gamepad_actions_open_games_and_come_back()
    {
        _host.Pad = new Queue<string>(["Right", "Select", "Back"]);
        try
        {
            var cut = Render<LauncherShell>();
            cut.WaitForAssertion(() => Assert.Equal("Games", cut.Find(".cb-shell").GetAttribute("data-screen")), TimeSpan.FromSeconds(3));
            cut.WaitForAssertion(() => Assert.Equal("Home", cut.Find(".cb-shell").GetAttribute("data-screen")), TimeSpan.FromSeconds(3));
            Assert.Equal("games", cut.Find(".cb-tile.is-focused").GetAttribute("data-id"));
        }
        finally
        {
            _host.Pad = null;
        }
    }

    [Fact]
    public void Pad_names_use_the_same_keys_as_the_keyboard()
    {
        Assert.Equal("ArrowLeft", LauncherInput.KeyFor("Left")!.Key);
        Assert.Equal("Enter", LauncherInput.KeyFor("Select")!.Key);
        Assert.Equal("Escape", LauncherInput.KeyFor("Back")!.Key);
        Assert.Equal("F12", LauncherInput.KeyFor("Home")!.Key);
        Assert.Null(LauncherInput.KeyFor("Menu"));
        Assert.Equal("Favorite", LauncherInput.KeyFor("Favorite")!.Key);
    }

    [Fact]
    public async Task A_cached_thumbnail_is_the_card_and_a_miss_stays_a_title_card()
    {
        _host.Games =
        [
            new GameTile("quest", "snes", "Super Nintendo", "Quest", 1995, 1, false, false, false, true, null, null, false, "/api/games/quest/art"),
            new GameTile("saga", "psx", "PlayStation", "Saga", 1997, 1, false, false, false, false, null),
        ];
        var cut = Render<LauncherShell>();
        await Press(cut, "ArrowRight");
        await Press(cut, "Enter");
        Assert.Contains("/api/games/quest/art", cut.Markup);
        Assert.Contains("cb-art", cut.Markup);
        Assert.Contains("Saga", cut.Markup);
    }

    [Fact]
    public async Task The_games_grid_opens_a_detail_page_and_play_stays_put()
    {
        _host.Games =
        [
            new GameTile("quest", "snes", "Super Nintendo", "Quest", 1995, 1, false, false, false, true, "2026-11-02"),
            new GameTile("saga", "psx", "PlayStation", "Saga", 1997, 1, false, true, true, false, null),
        ];
        var cut = Render<LauncherShell>();
        await Press(cut, "ArrowRight");
        await Press(cut, "Enter");
        Assert.Contains("Quest", cut.Markup);
        Assert.Contains("Recently played", cut.Markup);
        Assert.Contains("shelf online", cut.Markup);
        Assert.DoesNotContain("Favorites", cut.Markup);
        await Press(cut, "ArrowDown");
        await Press(cut, "Enter");
        Assert.Equal("detail", cut.Find(".cb-games").GetAttribute("data-games"));
        Assert.Contains("Play", cut.Markup);
        Assert.Contains("On this box", cut.Markup);
        Assert.Contains("is-focused", cut.Find("[data-id=play]").GetAttribute("class"));
        await Press(cut, "Enter");
        Assert.Equal("detail", cut.Find(".cb-games").GetAttribute("data-games"));
        Assert.Contains("play:quest:False", _host.Actions);
        await Press(cut, "Favorite");
        Assert.Contains("favorite:quest:True", _host.Actions);
        await Press(cut, "Escape");
        Assert.Equal("grid", cut.Find(".cb-games").GetAttribute("data-games"));
        Assert.Contains("Favorites", cut.Markup);
        await Press(cut, "Escape");
        Assert.Equal("Home", cut.Find(".cb-shell").GetAttribute("data-screen"));
        Assert.Equal("games", cut.Find(".cb-tile.is-focused").GetAttribute("data-id"));
        await Press(cut, "Enter");
        Assert.Equal("grid", cut.Find(".cb-games").GetAttribute("data-games"));
    }

    [Fact]
    public async Task Enter_then_escape_returns_to_the_same_tile()
    {
        var cut = Render<LauncherShell>();
        await Press(cut, "ArrowRight");
        await Press(cut, "Enter");
        Assert.Equal("Games", cut.Find(".cb-shell").GetAttribute("data-screen"));
        Assert.Contains("Search", cut.Markup);
        Assert.Contains("The shelf is empty.", cut.Markup);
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
        cut.WaitForAssertion(() => Assert.Contains("Restart now", cut.Markup));
        Assert.Equal("settings-reboot", cut.Find(".cb-choice.is-focused").GetAttribute("data-id"));
        Assert.Contains("reboot-ready", cut.Find(".cb-choice.is-focused").GetAttribute("class"));
        Assert.DoesNotContain("wrote the slot", cut.Markup);
        Assert.DoesNotContain("Update now", cut.Markup);
        Assert.DoesNotContain("Check for updates", cut.Markup);
        await Press(cut, "ArrowDown");
        await Press(cut, "ArrowRight");
        Assert.Equal("settings-reboot", cut.Find(".cb-choice.is-focused").GetAttribute("data-id"));
        Assert.Contains("Restart now", cut.Markup);
        Assert.DoesNotContain("Check for updates", cut.Markup);
    }

    [Theory]
    [InlineData(0, "plex")]
    [InlineData(1, "games")]
    [InlineData(2, "status")]
    [InlineData(3, "settings")]
    public async Task Esc_from_each_tile_returns_to_that_tile(int steps, string tile)
    {
        var cut = Render<LauncherShell>();
        Assert.Empty(cut.FindAll(".home-button"));
        for (var i = 0; i < steps; i++)
        {
            await Press(cut, "ArrowRight");
        }

        await Press(cut, "Enter");
        Assert.NotEqual("Home", cut.Find(".cb-shell").GetAttribute("data-screen"));
        Assert.NotEmpty(cut.FindAll(".home-button"));
        await Press(cut, "Escape");
        Assert.Equal("Home", cut.Find(".cb-shell").GetAttribute("data-screen"));
        Assert.Equal("0", cut.Find(".cb-shell").GetAttribute("data-depth"));
        Assert.Equal(tile, cut.Find(".cb-tile.is-focused").GetAttribute("data-id"));
        Assert.Empty(cut.FindAll(".home-button"));
    }

    [Fact]
    public async Task Switching_category_replaces_the_option_labels()
    {
        var cut = Render<LauncherShell>();
        await Press(cut, "ArrowRight");
        await Press(cut, "ArrowRight");
        await Press(cut, "ArrowRight");
        await Press(cut, "Enter");
        await UnlockSettings(cut);
        await Press(cut, "ArrowDown");
        Assert.Contains("New launcher", cut.Markup);
        Assert.Contains("Classic tiles", cut.Markup);
        await Press(cut, "ArrowDown");
        Assert.Contains("● TV · Current", cut.Markup);
        Assert.Contains("LCARS", cut.Markup);
        Assert.DoesNotContain("New launcher", cut.Markup);
        Assert.DoesNotContain("Classic tiles", cut.Markup);
    }

    [Fact]
    public async Task The_current_time_zone_is_labeled_and_the_category_is_not_a_second_ring()
    {
        _host.Zone = "America/Chicago";
        var cut = Render<LauncherShell>();
        await Press(cut, "ArrowRight");
        await Press(cut, "ArrowRight");
        await Press(cut, "ArrowRight");
        await Press(cut, "Enter");
        await UnlockSettings(cut);
        Assert.Contains("● Central · Current", cut.Markup);
        Assert.DoesNotContain("● UTC", cut.Markup);
        Assert.Contains("Time zone", cut.Markup);
        await Press(cut, "ArrowRight");
        Assert.Equal("settings-check", cut.Find(".cb-choice.is-focused").GetAttribute("data-id"));
        var category = cut.Find("[data-id=cat-system]").GetAttribute("class") ?? "";
        Assert.Contains("is-selected", category);
        Assert.DoesNotContain("is-focused", category);
    }

    [Fact]
    public async Task Esc_from_system_returns_to_settings_then_the_tiles()
    {
        var cut = Render<LauncherShell>();
        await Press(cut, "ArrowRight");
        await Press(cut, "ArrowRight");
        await Press(cut, "ArrowRight");
        await Press(cut, "Enter");
        await UnlockSettings(cut);
        Assert.Equal("Settings", cut.Find(".cb-shell").GetAttribute("data-screen"));
        Assert.Equal("cat-system", cut.Find(".cb-choice.is-focused").GetAttribute("data-id"));
        await Press(cut, "Escape");
        Assert.Equal("Home", cut.Find(".cb-shell").GetAttribute("data-screen"));
        Assert.Equal("settings", cut.Find(".cb-tile.is-focused").GetAttribute("data-id"));
    }

    [Fact]
    public async Task A_late_system_load_cannot_paint_over_the_tiles()
    {
        var gate = new TaskCompletionSource<UpdateBody?>();
        _host.PendingUpdate = gate.Task;
        var cut = Render<LauncherShell>();
        await Press(cut, "ArrowRight");
        await Press(cut, "ArrowRight");
        await Press(cut, "ArrowRight");
        var opening = Press(cut, "Enter");
        gate.SetResult(new UpdateBody("done", "0.3.2", "finished", "LOG BLEED"));
        await opening;
        Assert.DoesNotContain("LOG BLEED", cut.Markup);
        await Press(cut, "Escape");
        Assert.Equal("Home", cut.Find(".cb-shell").GetAttribute("data-screen"));
        Assert.Equal("settings", cut.Find(".cb-tile.is-focused").GetAttribute("data-id"));
        Assert.DoesNotContain("LOG BLEED", cut.Markup);
        Assert.DoesNotContain("Check for updates", cut.Markup);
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

    [Fact]
    public async Task Lcars_can_be_chosen_and_a_package_can_register_another_look()
    {
        ThemeRegistry.Register(new LauncherTheme
        {
            Id = "navy",
            DisplayName = "Navy",
            Background = "#000814",
            Glow = "#001233",
            Surface = "#001233",
            Tile = "#001233",
            TileFocus = "#002855",
            Text = "#ffffff",
            Muted = "#8ecae6",
            Line = "#0077b6",
            Focus = "#90e0ef",
            FocusText = "#001233",
            FontFamily = "sans-serif",
            Radius = "28px",
            FocusScale = "1.04",
            BodyPx = 28,
            TileAccents = new Dictionary<string, string>(),
        });
        var cut = Render<LauncherShell>();
        await Press(cut, "ArrowRight");
        await Press(cut, "ArrowRight");
        await Press(cut, "ArrowRight");
        await Press(cut, "Enter");
        await UnlockSettings(cut);
        await Press(cut, "ArrowDown");
        await Press(cut, "ArrowDown");
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-id=theme-navy]")));
        await cut.Find("[data-id=theme-lcars]").ClickAsync();
        Assert.Equal("lcars", cut.Find(".cb-shell").GetAttribute("data-theme"));
        Assert.Contains("theme:lcars", _host.Actions);
        Assert.Contains("#ff9900", cut.Markup);
    }

    [Fact]
    public async Task One_settings_pin_opens_games_and_screenscraper_stays_behind_it()
    {
        var cut = Render<LauncherShell>();
        await Press(cut, "ArrowRight");
        await Press(cut, "ArrowRight");
        await Press(cut, "ArrowRight");
        await Press(cut, "Enter");
        Assert.Equal("pin", cut.Find(".cb-settings").GetAttribute("data-settings"));
        Assert.Contains("This PIN locks Settings. It is not a Plex PIN.", cut.Markup);
        Assert.DoesNotContain("Library folder", cut.Markup);
        await UnlockSettings(cut);
        await Press(cut, "ArrowDown");
        await Press(cut, "ArrowDown");
        await Press(cut, "ArrowDown");
        Assert.Contains("Optional. Art comes from libretro-thumbnails.", cut.Markup);
        Assert.Contains("Enter credentials", cut.Markup);
        Assert.DoesNotContain("Choose a PIN", cut.Markup);
    }

    private static async Task UnlockSettings(IRenderedComponent<LauncherShell> cut)
    {
        await Press(cut, "ArrowDown");
        await Press(cut, "Enter");
        await Press(cut, "Enter");
        await Press(cut, "Enter");
        await Press(cut, "Enter");
    }

    [Fact]
    public async Task Play_and_start_over_both_show_a_focus_ring()
    {
        _host.Games =
        [
            new GameTile("quest", "snes", "Super Nintendo", "Quest", 1995, 1, false, false, false, true, "2026-11-02", CanResume: true),
        ];
        var cut = Render<LauncherShell>();
        await Press(cut, "ArrowRight");
        await Press(cut, "Enter");
        await Press(cut, "ArrowDown");
        await Press(cut, "Enter");
        Assert.Contains("is-focused", cut.Find("[data-id=play]").GetAttribute("class"));
        await Press(cut, "ArrowDown");
        Assert.Contains("is-focused", cut.Find("[data-id=fresh]").GetAttribute("class"));
    }

    [Fact]
    public async Task A_held_enter_does_not_press_the_button_the_new_page_focused()
    {
        var cut = Render<LauncherShell>();
        Assert.Equal("plex", cut.Find(".cb-tile.is-focused").GetAttribute("data-id"));
        await Press(cut, "Enter");
        Assert.Equal("Plex", cut.Find(".cb-shell").GetAttribute("data-screen"));
        Assert.Contains("Plex HTPC is not installed yet", cut.Markup);
        await cut.Find(".cb-shell").KeyDownAsync(new KeyboardEventArgs { Key = "Enter", Code = "Enter", Repeat = true });
        Assert.Contains("Plex HTPC is not installed yet", cut.Markup);
        Assert.DoesNotContain("The download did not finish", cut.Markup);
    }

    private static async Task Press(IRenderedComponent<LauncherShell> cut, string key)
    {
        await cut.Find(".cb-shell").KeyDownAsync(new KeyboardEventArgs { Key = key, Code = key });
    }

    private sealed class FakeHost : ILauncherHost
    {
        public List<string> Actions { get; } = [];

        public UpdateBody? Update { get; set; } = new("idle", "", "", "");

        public Task<UpdateBody?>? PendingUpdate { get; set; }

        public Task<string> VersionAsync() => Task.FromResult("0.3.1");

        public Task<string> LauncherModeAsync() => Task.FromResult(LauncherChoice.Blazor);

        public Task SetLauncherModeAsync(string mode)
        {
            Actions.Add(mode);
            return Task.CompletedTask;
        }

        public string Theme { get; set; } = "tv";

        public Task<string> ThemeAsync() => Task.FromResult(Theme);

        public Task SetThemeAsync(string id)
        {
            Theme = id;
            Actions.Add("theme:" + id);
            return Task.CompletedTask;
        }

        public string Zone { get; set; } = "";

        public Task<string> TimeZoneAsync() => Task.FromResult(Zone);

        public Task SetTimeZoneAsync(string iana)
        {
            Zone = iana;
            Actions.Add("zone:" + iana);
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

        public Task<UpdateBody?> UpdateStatusAsync() => PendingUpdate ?? Task.FromResult(Update);

        public Task<(string? Available, string Message)> CheckUpdateAsync() =>
            Task.FromResult<(string?, string)>((null, "This is the newest one this box can see."));

        public Task StartUpdateAsync() => Task.CompletedTask;

        public Task RebootAsync() => Task.CompletedTask;

        public Task HomeAsync()
        {
            Actions.Add("home");
            return Task.CompletedTask;
        }

        public Task<bool> TakePlayReturnAsync() => Task.FromResult(false);

        public Queue<string>? Pad { get; set; }

        public List<GameTile> Games { get; set; } = [];

        public Task<GamesPage> GamesAsync() =>
            Task.FromResult(new GamesPage(Games, Games.Count == 0 ? "No games yet" : "shelf online"));

        public Task<IReadOnlyList<DiscoveredServer>> DiscoverServersAsync() =>
            Task.FromResult<IReadOnlyList<DiscoveredServer>>([]);

        public Task<ShareListing> ListSharesAsync(DiscoveredServer server, string? user, string? password, bool guest) =>
            Task.FromResult(new ShareListing(false, [], ""));

        public Task<FolderListing> ListFoldersAsync(DiscoveredServer server, string share, string? relative, string? user, string? password, bool guest) =>
            Task.FromResult(new FolderListing([], ""));

        public Task<LibraryInfo> LibraryAsync() =>
            Task.FromResult(new LibraryInfo("", false));

        public Task<string> SaveLibraryAsync(string unc, string? username, string? password, bool guest) =>
            Task.FromResult("");

        public Task<string> RescanAsync() => Task.FromResult("Reading the shelf.");

        public bool ScraperSaved { get; set; }

        public Task<bool> ScreenScraperSavedAsync() => Task.FromResult(ScraperSaved);

        public Task<string> SaveScreenScraperAsync(string devId, string devPassword, string user, string userPassword, bool clear)
        {
            ScraperSaved = !clear && devId.Length > 0;
            Actions.Add(clear ? "scraper:clear" : "scraper:save");
            return Task.FromResult(clear || devId.Length > 0 ? "" : "Enter the developer id.");
        }

        public Task<bool> HasPinAsync() => Task.FromResult(true);

        public Task<string> UnlockPinAsync(string pin) =>
            Task.FromResult(pin == "1111" ? "" : "That PIN is not right.");

        public Task SetFavoriteAsync(string id, bool favorite)
        {
            Games = Games.Select(game => game.Id == id ? game with { Favorite = favorite } : game).ToList();
            Actions.Add("favorite:" + id + ":" + favorite);
            return Task.CompletedTask;
        }

        public Task<string> PlayAsync(string id, bool resume)
        {
            Actions.Add("play:" + id + ":" + resume);
            return Task.FromResult("");
        }

        public string Board { get; set; } = "";

        public Task<string> BoardAsync() => Task.FromResult(Board);

        public Task<string?> UsbInstallOfferAsync() => Task.FromResult<string?>(null);

        public Task<string> InstallUsbAsync() => Task.FromResult("");

        public Task<IReadOnlyList<string>?> DrainActionsAsync()
        {
            if (Pad is null)
            {
                return Task.FromResult<IReadOnlyList<string>?>(null);
            }

            if (Pad.Count == 0)
            {
                return Task.FromResult<IReadOnlyList<string>?>(Array.Empty<string>());
            }

            return Task.FromResult<IReadOnlyList<string>?>(new[] { Pad.Dequeue() });
        }
    }
}
