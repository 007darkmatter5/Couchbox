using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Pin;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The Settings tile and the real page: remote keys, controller buttons, Back, Esc and Home, with the PIN in front.</summary>
public class GamesLibraryScreenTests : TidyTestBase
{
    private sealed class Host : TestContext
    {
    }

    private readonly Host _ctx = new();
    private LauncherNavigation _nav = null!;
    private PinSession _session = null!;
    private TidyJobs _jobs = null!;

    public override void Dispose()
    {
        _ctx.Dispose();
        base.Dispose();
    }

    private void Install() =>
        InstalledStore.Write(Apps, [new InstalledApp("games", "1.0", "flatpak", "r", "c", [], DateTimeOffset.UtcNow)]);

    private IRenderedComponent<MainLayout> Render<T>(string path, bool unlock = true)
        where T : IComponent
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddScoped<LauncherNavigation>();
        Couchbox.Tests.Look.HomeTestServices.Add(_ctx.Services, Path.Combine(Tmp.FullName, "home"));
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        pins.Create("1234");
        _session = new PinSession();
        _jobs = new TidyJobs(Svc);
        _ctx.Services.AddSingleton(Apps);
        _ctx.Services.AddSingleton(pins);
        _ctx.Services.AddSingleton(_session);
        _ctx.Services.AddSingleton(_jobs);
        _nav = _ctx.Services.GetRequiredService<LauncherNavigation>();
        _ctx.Services.GetRequiredService<FakeNavigationManager>().NavigateTo(path);
        var layout = _ctx.RenderComponent<MainLayout>(p => p.Add(l => l.Body, (RenderFragment)(b =>
        {
            b.OpenComponent<T>(0);
            b.CloseComponent();
        })));
        _nav.SyncFromPath(path);
        if (unlock)
        {
            _session.Unlock();
            layout.Render();
        }

        return layout;
    }

    private static Task Key(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    private static Task Pad(IRenderedComponent<MainLayout> layout, int button) =>
        layout.InvokeAsync(() => layout.Instance.OnPadButton(button));

    private static string[] Buttons(IRenderedComponent<MainLayout> layout) =>
        layout.FindAll(".net-list .setting-button").Select(b => b.TextContent.Trim()).ToArray();

    private static string[] Labels(IRenderedComponent<MainLayout> layout) =>
        layout.FindAll(".settings-tile").Select(b => b.TextContent.Trim()).ToArray();

    // ---- the tile ----

    [Fact]
    public async Task The_tile_is_right_after_Box_art_only_while_Games_is_installed_and_has_its_own_picture()
    {
        Install();
        var layout = Render<Settings>("/settings");
        Assert.Equal(["Status", "Updates", "Network", "Network folders", "Bluetooth", "Controls", "ROMs folder", "Retro Games"], Labels(layout));
        await Key(layout, "PageDown");
        Assert.Equal(["Box art", "Games library", "Background", "Help improve Couchbox", "Parental PIN", "Diagnostic mode", "Web settings"], Labels(layout));
        Assert.Equal("Box art", layout.Find(".settings-tile.focused").TextContent.Trim());
        Assert.Single(layout.FindAll(".settings-tile svg.settings-icon path"), p => p.GetAttribute("d")!.StartsWith("M3 5.5h6.5", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_Games_there_is_no_tile()
    {
        var layout = Render<Settings>("/settings");
        Assert.DoesNotContain("Games library", Labels(layout));
        Assert.DoesNotContain(LauncherNavigation.GamesLibraryMenuId, _nav.Menu);
        Assert.Equal(12, _nav.Menu.Count);
    }

    [Fact]
    public void The_tile_is_in_the_menu_order_and_opens_the_screen_behind_the_PIN()
    {
        var nav = new LauncherNavigation();
        nav.SetGamesAppInstalled(true);
        var menu = nav.Menu.ToList();
        Assert.Equal(menu.IndexOf(LauncherNavigation.BoxArtMenuId) + 1, menu.IndexOf(LauncherNavigation.GamesLibraryMenuId));
        Assert.Equal(LauncherNavigation.BackgroundMenuId, menu[menu.IndexOf(LauncherNavigation.GamesLibraryMenuId) + 1]);

        nav.SyncFromPath("/settings");
        nav.FocusMenu(nav.MenuIndexOf(LauncherNavigation.GamesLibraryMenuId));
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.GamesLibrary, nav.Screen);
        Assert.Equal("/settings/games-library", nav.Path);
        Assert.False(new LauncherNavigation(new PinSession()).NeedsPin);
        var withPin = new LauncherNavigation(new PinSession());
        withPin.SetGamesAppInstalled(true);
        withPin.SyncFromPath("/settings/games-library");
        Assert.True(withPin.NeedsPin);
        Assert.Equal(LauncherNavigation.GamesLibraryMenuId, withPin.MenuFocusId);
    }

    [Fact]
    public void The_page_shows_only_the_PIN_pad_until_the_PIN_is_in()
    {
        Install();
        var layout = Render<SettingsGamesLibrary>("/settings/games-library", unlock: false);
        Assert.Empty(layout.FindAll(".net-card"));
        Assert.NotEmpty(layout.FindAll(".pin-pad, .pinpad, .pin"));
    }

    // ---- keys ----

    [Fact]
    public async Task Remote_keys_walk_through_the_screens_and_Esc_goes_one_level_up_each_time_ending_at_the_Settings_tile()
    {
        Install();
        Put("a.nes", Rom("nes", BoxBoy));
        var layout = Render<SettingsGamesLibrary>("/settings/games-library");
        Assert.Equal(["Tidy up my library", "Style: Couchbox style", "Prefer compressed copies: On"], Buttons(layout));

        await Key(layout, "Enter");
        layout.WaitForAssertion(() => Assert.Contains("1 game will be moved or renamed", layout.Markup));
        Assert.Equal(["See the list", "Tidy up", "Cancel"], Buttons(layout));

        await Key(layout, "Enter");
        Assert.Contains("Will be moved or renamed (1)", layout.Find(".gl-list").TextContent);
        await Key(layout, "Escape");
        Assert.Equal(["See the list", "Tidy up", "Cancel"], Buttons(layout));
        Assert.Equal("See the list", layout.Find(".setting-button.focused").TextContent.Trim());

        await Key(layout, "ArrowDown");
        await Key(layout, "Enter");
        Assert.Contains("Move 1 game?", layout.Markup);
        await Key(layout, "Escape");
        Assert.Equal("Tidy up", layout.Find(".setting-button.focused").TextContent.Trim());
        await Key(layout, "Escape");
        Assert.Equal("Tidy up my library", layout.Find(".setting-button.focused").TextContent.Trim());
        Assert.True(Has("a.nes"));

        // Esc from the main screen leaves to Settings with the tile highlighted.
        await Key(layout, "Escape");
        Assert.Equal(LauncherScreen.Settings, _nav.Screen);
        Assert.Equal(LauncherNavigation.GamesLibraryMenuId, _nav.MenuFocusId);
    }

    [Fact]
    public async Task Controller_buttons_do_the_same_A_selects_B_goes_back_and_the_pad_moves()
    {
        Install();
        Put("a.nes", Rom("nes", BoxBoy));
        var layout = Render<SettingsGamesLibrary>("/settings/games-library");
        await Pad(layout, 13);
        Assert.Equal("Style: Couchbox style", layout.Find(".setting-button.focused").TextContent.Trim());
        await Pad(layout, 12);
        await Pad(layout, 0);
        layout.WaitForAssertion(() => Assert.Contains("1 game will be moved or renamed", layout.Markup));
        await Pad(layout, 0);
        Assert.NotEmpty(layout.FindAll(".gl-list"));
        await Pad(layout, 1);
        Assert.Empty(layout.FindAll(".gl-list"));
        await Pad(layout, 1);
        await Pad(layout, 1);
        Assert.Equal(LauncherScreen.Settings, _nav.Screen);
    }

    [Fact]
    public async Task Home_from_a_deep_screen_always_goes_Home_with_the_remote_and_with_the_pad_Guide_button()
    {
        Install();
        Put("a.nes", Rom("nes", BoxBoy));
        var layout = Render<SettingsGamesLibrary>("/settings/games-library");
        await Key(layout, "Enter");
        layout.WaitForAssertion(() => Assert.Contains("will be moved or renamed", layout.Markup));
        await Key(layout, "ArrowDown");
        await Key(layout, "Enter");
        Assert.Contains("Move 1 game?", layout.Markup);
        await Key(layout, "BrowserHome");
        Assert.Equal(LauncherScreen.Home, _nav.Screen);
        // Nothing moved: leaving a confirm is a cancel.
        Assert.True(Has("a.nes"));
        Assert.Null(_jobs.Preview);

        var again = new LauncherNavigation();
        again.SyncFromPath("/settings/games-library");
        Assert.Equal(LauncherScreen.GamesLibrary, again.Screen);
    }

    [Fact]
    public async Task Home_while_a_run_works_goes_Home_and_the_run_finishes_in_the_service()
    {
        Install();
        Put("a.nes", Rom("nes", BoxBoy));
        Put("b.nes", Rom("nes", Memory));
        var layout = Render<SettingsGamesLibrary>("/settings/games-library");
        await Key(layout, "Enter");
        layout.WaitForAssertion(() => Assert.Contains("will be moved or renamed", layout.Markup));
        await Key(layout, "ArrowDown");
        await Key(layout, "Enter");
        await Key(layout, "Enter");
        await Key(layout, "BrowserHome");
        Assert.Equal(LauncherScreen.Home, _nav.Screen);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (_jobs.State != TidyJobState.Idle && clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            await Task.Delay(10);
        }

        Assert.True(_jobs.State == TidyJobState.Idle, "timed out after 30 s waiting for: the tidy-up job to go Idle");

        Assert.True(Has("NES/" + BoxBoy + ".nes"));
        Assert.True(Has("NES/" + Memory + ".nes"));
        Assert.NotNull(_jobs.Result);
    }
}
