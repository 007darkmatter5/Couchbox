using Bunit;
using Bunit.TestDoubles;
using Couchbox.Apps.Steam;
using SteamPage = Couchbox.Apps.Steam.Components.Pages.Steam;
using SteamSettingsPage = Couchbox.Apps.Steam.Components.Pages.SteamSettings;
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

/// <summary>The Steam pages rendered like the launcher does: the first-launch tip, the card behind Steam and Steam's own settings.</summary>
public class SteamUiTests : SteamTestBase
{
    private sealed class Host : TestContext
    {
    }

    private readonly Host _ctx = new();
    private SteamGameTiles? _tiles;
    private Action<LauncherNavigation>? _navSetup;
    private LauncherNavigation? _nav;

    private SteamGameTiles GameTiles => _tiles ??= new SteamGameTiles(Apps, Prefs, libraryDir: Library, watch: false);

    private void InstallGame(string id, string name)
    {
        var dir = Path.Combine(Library, "steamapps");
        Directory.CreateDirectory(Path.Combine(dir, "common", name));
        File.WriteAllText(Path.Combine(dir, $"appmanifest_{id}.acf"), $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{id}\"\n\t\"name\"\t\t\"{name}\"\n\t\"StateFlags\"\t\t\"4\"\n\t\"installdir\"\t\t\"{name}\"\n}}\n");
    }

    private readonly DirectoryInfo _home = Directory.CreateTempSubdirectory("couchbox-steamui-");

    private IRenderedComponent<MainLayout> Render<T>(string path)
        where T : IComponent
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddScoped(sp =>
        {
            var created = ActivatorUtilities.CreateInstance<LauncherNavigation>(sp);
            _navSetup?.Invoke(created);
            _nav = created;
            return created;
        });
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        pins.Create("1234");
        Couchbox.Tests.Look.HomeTestServices.Add(_ctx.Services, Path.Combine(_home.FullName, "home"));
        _ctx.Services.AddSingleton(Apps);
        _ctx.Services.AddSingleton(Couchbox.Launcher.Apps.Host.AppRegistry.Empty);
        _ctx.Services.AddSingleton(new Couchbox.Launcher.Apps.Host.AppState(Apps));
        _ctx.Services.AddSingleton(pins);
        _ctx.Services.AddSingleton(new PinSession());
        _ctx.Services.AddSingleton<ICatalogSource>(new FixedCatalogSource(Catalog.Load(Path.Combine(CollectorHarness.RepoRoot(), "store/catalog.json"))));
        _ctx.Services.AddSingleton<IAppsClient>(new MockAppsClient());
        _ctx.Services.AddSingleton(Player);
        _ctx.Services.AddSingleton(Prefs);
        _ctx.Services.AddSingleton(GameTiles);
        var folders = new MockFolderClient();
        _ctx.Services.AddSingleton<IFolderClient>(folders);
        _ctx.Services.AddSingleton(new GamePlayer(new FakeGameRunner(), new FakeInput(), Games, Apps, Time, _ => { }, TimeSpan.FromHours(1), fileExists: _ => true));
        _ctx.Services.GetRequiredService<FakeNavigationManager>().NavigateTo(path);
        return _ctx.RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<T>(0);
                b.CloseComponent();
            })));
    }

    private void SignIn()
    {
        var file = SteamApp.LoginUsersFile(Apps);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "\"users\"\n{\n\t\"7656\"\n\t{\n\t\t\"MostRecent\"\t\t\"1\"\n\t}\n}\n");
    }

    [Fact]
    public async Task Before_the_first_sign_in_the_tile_shows_the_short_tip_and_does_not_start_steam_yet()
    {
        var layout = Render<SteamPage>("/steam");
        layout.WaitForAssertion(() => Assert.Contains("scan the QR code with the Steam app on your phone", layout.Markup));
        Assert.Contains("family or child account", layout.Markup);
        Assert.Equal(["Open Steam", "Not now"], layout.FindAll(".setting-button").Select(b => b.TextContent.Trim()));
        Assert.Contains("focused", layout.FindAll(".setting-button")[0].ClassList);
        await Task.Delay(150);
        Assert.Empty(Runner.Started);
        Assert.False(Player.IsRunning);
    }

    [Fact]
    public void Open_Steam_on_the_tip_starts_steam_and_the_card_says_opening_steam()
    {
        var layout = Render<SteamPage>("/steam");
        layout.WaitForAssertion(() => Assert.Equal(2, layout.FindAll(".setting-button").Count));
        layout.FindAll(".setting-button")[0].Click();
        layout.WaitForAssertion(() => Assert.Single(Runner.Started));
        layout.WaitForAssertion(() => Assert.Equal("Opening Steam…", layout.Find(".app-playing").TextContent.Trim()));
        Assert.True(Player.IsInFront);
        Assert.Contains("-gamepadui", Runner.Started[0].Args);
    }

    [Fact]
    public void Not_now_goes_back_to_home_without_starting_steam()
    {
        var layout = Render<SteamPage>("/steam");
        layout.WaitForAssertion(() => Assert.Equal(2, layout.FindAll(".setting-button").Count));
        layout.FindAll(".setting-button")[1].Click();
        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll(".setting-button")));
        Assert.Empty(Runner.Started);
    }

    [Fact]
    public void Once_signed_in_the_tile_opens_steam_straight_away_with_no_tip()
    {
        SignIn();
        var layout = Render<SteamPage>("/steam");
        layout.WaitForAssertion(() => Assert.Single(Runner.Started));
        Assert.DoesNotContain("scan the QR code", layout.Markup);
        layout.WaitForAssertion(() => Assert.Equal("Opening Steam…", layout.Find(".app-playing").TextContent.Trim()));
    }

    [Fact]
    public async Task While_steam_runs_in_the_background_the_tile_brings_it_back_without_a_tip_or_a_second_steam()
    {
        await Player.LaunchAsync();
        Downloads = new SteamDownloadState(true, false, []);
        Input.Press();
        await Player.LastLeave;
        Assert.True(Player.IsHidden);
        var layout = Render<SteamPage>("/steam");
        layout.WaitForAssertion(() => Assert.True(Player.IsInFront));
        Assert.Single(Runner.Started);
        Assert.Equal(["hide :0", "show :0"], Windows.Calls);
        Assert.DoesNotContain("scan the QR code", layout.Markup);
    }

    [Fact]
    public void Steams_settings_show_free_space_what_steam_uses_the_library_and_the_updates_row_and_nothing_else()
    {
        var layout = Render<SteamSettingsPage>("/steam/settings");
        layout.WaitForAssertion(() => Assert.Contains("Steam settings", layout.Markup));
        layout.WaitForAssertion(() => Assert.Matches("Steam is using [0-9.]+ GB", layout.Markup));
        var text = layout.Markup;
        Assert.Contains("Free space:", text);
        Assert.Contains("Games are kept in /mnt/steam-library", text);
        // Updates (no piece copy is installed in this test, so the generic updates check says a version is waiting), the keep-running choice and the games list.
        var rows = layout.FindAll(".setting-button");
        Assert.Equal(3, rows.Count);
        Assert.StartsWith("Updates: ", rows[0].TextContent.Trim());
        Assert.Equal("Keep Steam running for faster game launches: Off", rows[1].TextContent.Trim());
        Assert.Equal("Games on Home", rows[2].TextContent.Trim());
    }

    [Fact]
    public void Pressing_a_game_tile_signed_in_starts_steam_without_a_window_for_that_game_and_the_card_names_the_game()
    {
        SignIn();
        InstallGame("620", "Portal 2");
        GameTiles.Opened("steam-game-620");
        var layout = Render<SteamPage>("/steam");
        layout.WaitForAssertion(() => Assert.Single(Runner.Started));
        Assert.Contains("steam://rungameid/620", Runner.Started[0].Args);
        Assert.DoesNotContain("-gamepadui", Runner.Started[0].Args);
        Assert.DoesNotContain("scan the QR code", layout.Markup);
        layout.WaitForAssertion(() => Assert.Equal("Opening Portal 2…", layout.Find(".app-playing").TextContent.Trim()));
    }

    [Fact]
    public async Task Pressing_a_game_tile_before_sign_in_falls_back_to_the_normal_Steam_tip_and_starts_nothing()
    {
        InstallGame("620", "Portal 2");
        GameTiles.Opened("steam-game-620");
        var layout = Render<SteamPage>("/steam");
        layout.WaitForAssertion(() => Assert.Contains("scan the QR code with the Steam app on your phone", layout.Markup));
        Assert.Equal(["Open Steam", "Not now"], layout.FindAll(".setting-button").Select(b => b.TextContent.Trim()));
        await Task.Delay(150);
        Assert.Empty(Runner.Started);
        // Open Steam on the tip is the ordinary Steam flow (Big Picture, for the sign-in).
        layout.FindAll(".setting-button")[0].Click();
        layout.WaitForAssertion(() => Assert.Single(Runner.Started));
        Assert.Contains("-gamepadui", Runner.Started[0].Args);
    }

    [Fact]
    public void The_Steam_tile_after_a_game_press_is_taken_starts_Big_Picture_not_the_old_game()
    {
        SignIn();
        InstallGame("620", "Portal 2");
        GameTiles.Opened("steam-game-620");
        Assert.NotNull(GameTiles.TakePressedGame());
        var layout = Render<SteamPage>("/steam");
        layout.WaitForAssertion(() => Assert.Single(Runner.Started));
        Assert.Contains("-gamepadui", Runner.Started[0].Args);
    }

    [Fact]
    public void Home_shows_a_game_tile_with_Steams_cover_a_plain_titled_tile_without_one_and_the_Menu_question()
    {
        InstallGame("620", "Portal 2");
        InstallGame("440", "Team Fortress 2");
        var cover = Path.Combine(SteamLibrary.LibraryCacheDir(Apps), "620", "library_600x900.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(cover)!);
        File.WriteAllBytes(cover, [0xFF, 0xD8, 0xFF, 0xE0, 1]);
        _navSetup = n =>
        {
            n.PieceAppsSource = () => [new("steam", "Steam", "/steam")];
            n.AppTilesSource = GameTiles.Tiles;
            n.AppTileRemoved = GameTiles.Remove;
        };
        var layout = Render<Home>("/");
        var nav = _nav!;
        layout.WaitForAssertion(() => Assert.Equal(5, layout.FindAll(".tile").Count));
        var tiles = layout.FindAll(".tile");
        Assert.Contains("Portal 2", tiles[3].TextContent);
        Assert.Contains("Team Fortress 2", tiles[4].TextContent);
        Assert.Contains("/steam/art/620?v=", tiles[3].InnerHtml);
        Assert.Contains("tile-art-cover", tiles[3].InnerHtml);
        Assert.Contains("tile-art-plain", tiles[4].InnerHtml);
        Assert.DoesNotContain("<img", tiles[4].InnerHtml);
        // Menu on a game tile asks; Remove takes the tile away and nothing else changes.
        nav.FocusTile(3);
        layout.InvokeAsync(() => nav.Apply(NavCommand.OpenSettings));
        layout.WaitForAssertion(() => Assert.Contains("Remove Portal 2 from Home?", layout.Markup));
        Assert.Contains("The game stays installed. You can put it back in Steam&#x27;s settings.", layout.Markup.Replace("'", "&#x27;"));
        layout.InvokeAsync(() => nav.Apply(NavCommand.Left));
        layout.InvokeAsync(() => nav.Apply(NavCommand.Select));
        layout.WaitForAssertion(() => Assert.Equal(4, layout.FindAll(".tile").Count));
        Assert.DoesNotContain("Portal 2", layout.FindAll(".tile").Select(t => t.TextContent).Aggregate(string.Concat));
        Assert.Single(GameTiles.AllGames().Where(g => g.AppId == "620"));
    }

    // The page redraws on its own once the library count is in; a click on an element of the old draw is simply tried again.
    private static void ClickWhenFresh<T>(IRenderedComponent<T> layout, int index)
        where T : IComponent
    {
        for (var i = 0; i < 20; i++)
        {
            try
            {
                layout.FindAll(".setting-button")[index].Click();
                return;
            }
            catch (Bunit.Rendering.UnknownEventHandlerIdException)
            {
                Thread.Sleep(25);
            }
        }

        Assert.Fail("could not click the row");
    }

    [Fact]
    public void Steams_settings_list_the_installed_games_and_Show_on_Home_puts_a_removed_tile_back()
    {
        InstallGame("620", "Portal 2");
        InstallGame("440", "Team Fortress 2");
        GameTiles.Remove("steam-game-620");
        var layout = Render<SteamSettingsPage>("/steam/settings");
        layout.WaitForAssertion(() => Assert.Equal(3, layout.FindAll(".setting-button").Count));
        layout.FindAll(".setting-button")[2].Click();
        layout.WaitForAssertion(() => Assert.Equal(2, layout.FindAll(".setting-button").Count));
        Assert.Equal(["Portal 2: Not on Home", "Team Fortress 2: On Home"], layout.FindAll(".setting-button").Select(b => b.TextContent.Trim()));
        layout.WaitForState(() => layout.FindAll(".setting-button").Count == 2);
        ClickWhenFresh(layout, 0);
        layout.WaitForAssertion(() => Assert.Equal("Portal 2: On Home", layout.FindAll(".setting-button")[0].TextContent.Trim()));
        Assert.Equal(["Portal 2", "Team Fortress 2"], GameTiles.Tiles().Select(t => t.Name));
    }

    [Fact]
    public void The_keep_running_choice_in_Steams_settings_is_off_to_start_and_toggles_the_saved_preference()
    {
        var layout = Render<SteamSettingsPage>("/steam/settings");
        layout.WaitForAssertion(() => Assert.Equal(3, layout.FindAll(".setting-button").Count));
        Assert.False(Prefs.KeepRunning);
        layout.FindAll(".setting-button")[1].Click();
        layout.WaitForAssertion(() => Assert.Equal("Keep Steam running for faster game launches: On", layout.FindAll(".setting-button")[1].TextContent.Trim()));
        Assert.True(Prefs.KeepRunning);
        layout.FindAll(".setting-button")[1].Click();
        layout.WaitForAssertion(() => Assert.Equal("Keep Steam running for faster game launches: Off", layout.FindAll(".setting-button")[1].TextContent.Trim()));
        Assert.False(Prefs.KeepRunning);
    }

    public override void Dispose()
    {
        _tiles?.Dispose();
        _ctx.Dispose();
        base.Dispose();
    }
}
