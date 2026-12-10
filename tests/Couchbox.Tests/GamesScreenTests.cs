using System.Net;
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

/// <summary>An HTTP handler that finds nothing: the art tests never touch the network.</summary>
internal sealed class NoNetwork : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
}

public abstract class GamesScreenBase : PlayerTestBase
{
    protected static FolderItem Folder() => new("games", "games", FolderTypes.Smb, FolderAccess.ReadOnly, "ROMs", FolderState.Online, null, true);

    protected void AddRom(string relative)
    {
        var path = Path.Combine(Tmp.FullName, "shares", "games", "ROMs", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }

    protected GameLibrary Library() =>
        new(new MockFolderClient(Folder()), new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") }, Games, () => TestCatalog.Build().Find("games")!.GameSystems);

    protected GameArtResolver NewResolver() =>
        new(Games, new ScreenScraperLoginStore(Path.Combine(Tmp.FullName, "ss", "login.json")), new HttpClient(new NoNetwork()), log: _ => { });

    // Zelda and Mario on SNES, Contra and Metroid on NES (sorted by title: Contra, Mario, Metroid, Zelda).
    protected void FourGames()
    {
        AddRom("Zelda.sfc");
        AddRom("Super Mario World.sfc");
        AddRom("Contra.nes");
        AddRom("Metroid.nes");
    }

    protected static async Task Idle(GameArtResolver art)
    {
        await Task.Delay(20);
        for (var i = 0; i < 500 && art.Pending > 0; i++)
        {
            await Task.Delay(10);
        }
    }
}

public class GamesViewModelTests : GamesScreenBase
{
    private async Task<GamesViewModel> Open()
    {
        FourGames();
        var vm = new GamesViewModel(Library(), Player);
        await vm.ScanAsync();
        return vm;
    }

    [Fact]
    public async Task The_bar_lists_only_the_systems_that_have_games_in_catalog_order()
    {
        var vm = await Open();
        Assert.Equal(["Search", "All", "NES", "SNES", "Controls", "View", "ROMs folder", "Games library"], vm.Bar.Select(b => b.Label));

        // Only SNES games: no NES chip.
        var snes = Directory.CreateTempSubdirectory("couchbox-snes-");
        try
        {
            File.WriteAllText(Path.Combine(snes.FullName, "Zelda.sfc"), "x");
            var paths = Games with { LocalGamesDir = snes.FullName };
            var lib = new GameLibrary(new MockFolderClient(), new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "none") }, paths, () => TestCatalog.Build().Find("games")!.GameSystems);
            var only = new GamesViewModel(lib, Player);
            await only.ScanAsync();
            Assert.Equal(["Search", "All", "SNES", "Controls", "View", "ROMs folder", "Games library"], only.Bar.Select(b => b.Label));
        }
        finally
        {
            snes.Delete(true);
        }
    }

    [Fact]
    public async Task The_bar_is_hidden_while_scanning_and_with_no_games()
    {
        FourGames();
        var vm = new GamesViewModel(Library(), Player);
        Assert.False(vm.ShowBar);
        await vm.ScanAsync();
        Assert.True(vm.ShowBar);

        var none = new GamesViewModel(new GameLibrary(new MockFolderClient(), new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "none") }, Games, () => TestCatalog.Build().Find("games")!.GameSystems), Player);
        await none.ScanAsync();
        Assert.False(none.ShowBar);
        Assert.NotNull(none.EmptyMessage);
    }

    [Fact]
    public async Task Up_from_the_top_row_goes_to_search_and_left_right_move_along_the_bar_then_down_returns()
    {
        var vm = await Open();
        Assert.Equal(["Contra", "Metroid", "Super Mario World", "Zelda"], vm.Games.Select(g => g.Title));
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Right);
        Assert.Equal(2, vm.Index);
        Assert.False(vm.InBar);

        Assert.True(vm.Handle(NavCommand.Up));
        Assert.True(vm.InBar);
        Assert.Equal(0, vm.BarIndex);
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Right);
        Assert.Equal(2, vm.BarIndex);
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Right);
        // ROMs folder is the second to last chip in the bar, View before it, then Controls (the gear).
        Assert.Equal(6, vm.BarIndex);
        Assert.Equal(GamesViewModel.RomsId, vm.Bar[vm.BarIndex].Id);
        vm.Handle(NavCommand.Left);
        Assert.Equal(GamesViewModel.ViewId, vm.Bar[vm.BarIndex].Id);
        vm.Handle(NavCommand.Left);
        Assert.Equal(GamesViewModel.ControllerMapId, vm.Bar[vm.BarIndex].Id);
        vm.Handle(NavCommand.Left);
        Assert.Equal(3, vm.BarIndex);
        vm.Handle(NavCommand.Left);
        Assert.Equal(2, vm.BarIndex);

        Assert.True(vm.Handle(NavCommand.Down));
        Assert.False(vm.InBar);
        Assert.Equal(2, vm.Index);
    }

    [Fact]
    public async Task Select_on_a_chip_filters_and_all_clears_the_filter()
    {
        var vm = await Open();
        vm.Handle(NavCommand.Up);
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Select);
        Assert.Equal("snes", vm.SystemFilter);
        Assert.Equal(["Super Mario World", "Zelda"], vm.Games.Select(g => g.Title));
        Assert.Equal("SNES · 2 games", vm.FilterLine);

        vm.Handle(NavCommand.Left);
        vm.Handle(NavCommand.Left);
        vm.Handle(NavCommand.Select);
        Assert.Null(vm.SystemFilter);
        Assert.Equal(4, vm.Games.Count);
        Assert.Null(vm.FilterLine);
    }

    [Fact]
    public async Task Search_filters_as_you_type_ignoring_case_and_extra_spaces()
    {
        var vm = await Open();
        vm.Handle(NavCommand.Up);
        vm.Handle(NavCommand.Select);
        Assert.NotNull(vm.Keyboard);
        Assert.Equal("Search your games", vm.Keyboard!.Label);

        Assert.True(vm.HandleText("z"));
        Assert.Equal(["Zelda"], vm.Games.Select(g => g.Title));
        Assert.True(vm.HandleText("Backspace"));
        Assert.Equal(4, vm.Games.Count);
        foreach (var c in "  MARIO  world")
        {
            vm.HandleText(c.ToString());
        }

        Assert.Equal(["Super Mario World"], vm.Games.Select(g => g.Title));
        Assert.Equal("Search: MARIO world", vm.SearchTileText);
    }

    [Fact]
    public async Task Done_and_Back_on_the_keyboard_both_keep_the_search()
    {
        var vm = await Open();
        vm.HandleText("z");
        Assert.NotNull(vm.Keyboard);
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Null(vm.Keyboard);
        Assert.Equal("z", vm.Search);
        Assert.Equal(["Zelda"], vm.Games.Select(g => g.Title));

        // Reopen (Select on the Search tile), pre-filled; press Done by moving to it on the bottom row.
        vm.Handle(NavCommand.Up);
        vm.Handle(NavCommand.Select);
        Assert.Equal("z", vm.Keyboard!.Text);
        for (var i = 0; i < 8 && vm.Keyboard is not null; i++)
        {
            vm.Handle(NavCommand.Down);
        }

        while (vm.Keyboard is not null && vm.Keyboard.Focused.Action != KeyAction.Done)
        {
            vm.Handle(NavCommand.Right);
        }

        vm.Handle(NavCommand.Select);
        Assert.Null(vm.Keyboard);
        Assert.Equal("Zelda", Assert.Single(vm.Games).Title);
    }

    [Fact]
    public async Task A_typed_key_on_the_page_opens_the_search_with_that_character()
    {
        var vm = await Open();
        Assert.False(vm.HandleText("\u0001"));
        Assert.True(vm.HandleText("m"));
        Assert.NotNull(vm.Keyboard);
        Assert.Equal("m", vm.Keyboard!.Text);
        Assert.Equal(["Metroid", "Super Mario World"], vm.Games.Select(g => g.Title));
    }

    [Fact]
    public async Task Back_clears_search_and_chip_and_highlights_the_first_game_then_goes_home()
    {
        var vm = await Open();
        vm.HandleText("o");
        vm.Handle(NavCommand.Back);
        vm.Handle(NavCommand.Up);
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Select);
        Assert.True(vm.Filtered);
        vm.Handle(NavCommand.Down);

        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal("", vm.Search);
        Assert.Null(vm.SystemFilter);
        Assert.Equal(4, vm.Games.Count);
        Assert.Equal(0, vm.Index);
        Assert.False(vm.InBar);
        Assert.False(vm.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task The_highlight_stays_on_the_same_game_when_the_filter_changes()
    {
        var vm = await Open();
        vm.Handle(NavCommand.Down);
        Assert.Equal(4, vm.Games.Count);
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Right);
        Assert.Equal("Zelda", vm.Games[vm.Index].Title);
        vm.HandleText("e");
        Assert.Equal("Zelda", vm.Games[vm.Index].Title);
        vm.HandleText("z");
        vm.HandleText("x");
        Assert.Empty(vm.Games);
        Assert.Equal("No games match \"ezx\".", vm.NoMatchLine);
    }

    [Fact]
    public async Task The_count_line_names_what_is_applied_and_nothing_matching_is_friendly()
    {
        var vm = await Open();
        vm.HandleText("e");
        Assert.Equal("Search \"e\" · 3 games", vm.FilterLine);
        vm.Handle(NavCommand.Back);
        vm.Handle(NavCommand.Right);
        Assert.Equal("Search \"e\" · 3 games", vm.FilterLine);
        vm.HandleText("x");
        vm.HandleText("y");
        Assert.Null(vm.FilterLine);
        Assert.Equal("No games match \"exy\".", vm.NoMatchLine);
        Assert.Equal("Press Back to see all your games.", GamesViewModel.BackHintText);
    }

    [Fact]
    public async Task Search_and_chip_combine()
    {
        var vm = await Open();
        vm.Handle(NavCommand.Up);
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Select);
        Assert.Equal("nes", vm.SystemFilter);
        vm.HandleText("m");
        Assert.Equal(["Metroid"], vm.Games.Select(g => g.Title));
        Assert.Equal("Search \"m\" · NES · 1 game", vm.FilterLine);
    }

    [Fact]
    public async Task Mouse_clicks_work_on_the_search_tile_a_chip_and_a_tile()
    {
        var vm = await Open();
        vm.ActivateBar(3);
        Assert.Equal("snes", vm.SystemFilter);
        Assert.Equal(2, vm.Games.Count);
        vm.ActivateBar(0);
        Assert.NotNull(vm.Keyboard);
        vm.ClickKey(1, 0);
        Assert.Equal(1, vm.Keyboard!.Text.Length);
        vm.Handle(NavCommand.Back);
        Assert.Null(vm.Keyboard);
        vm.Activate(0);
        await vm.Work;
    }

    [Fact]
    public async Task Playing_and_coming_back_keeps_the_search_and_the_highlight()
    {
        var vm = await Open();
        vm.HandleText("e");
        vm.Handle(NavCommand.Back);
        Assert.Equal(["Metroid", "Super Mario World", "Zelda"], vm.Games.Select(g => g.Title));
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Select);
        await vm.Work;
        Assert.True(vm.Playing);
        Time.Advance(TimeSpan.FromSeconds(60));
        Runner.Last!.Exit(0);
        await Until(() => !vm.Playing);
        Assert.Equal("e", vm.Search);
        Assert.Equal("Super Mario World", vm.Games[vm.Index].Title);
    }
}

public class GamesPageTests : GamesScreenBase, IDisposable
{
    private sealed class Host : TestContext
    {
    }

    private readonly Host _ctx = new();
    private GameArtResolver _art = null!;
    private LauncherNavigation _nav = null!;

    void IDisposable.Dispose()
    {
        _ctx.Dispose();
        base.Dispose();
    }

    private IRenderedComponent<MainLayout> Render()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddScoped<LauncherNavigation>();
        var paths = new AppsPaths { AppsDir = Apps.AppsDir, DataDir = Tmp.FullName, RunDir = Path.Combine(Tmp.FullName, "run") };
        Directory.CreateDirectory(paths.AppsDir);
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        pins.Create("1234");
        _art = NewResolver();
        _ctx.Services.AddSingleton(paths);
        _ctx.Services.AddSingleton(pins);
        _ctx.Services.AddSingleton(new PinSession());
        _ctx.Services.AddSingleton(Player);
        _ctx.Services.AddSingleton(Library());
        _ctx.Services.AddSingleton(_art);
        _nav = _ctx.Services.GetRequiredService<LauncherNavigation>();
        _ctx.Services.GetRequiredService<FakeNavigationManager>().NavigateTo("/games");
        var layout = _ctx.RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<Games>(0);
                b.CloseComponent();
            })));
        _nav.SyncFromPath("/games");
        return layout;
    }

    private async Task Loaded(IRenderedComponent<MainLayout> layout)
    {
        await Until(() => _nav.Page is GamesViewModel { Scanning: false });
        await Idle(_art);
        layout.Render();
    }

    private static Task Key(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    private static Task Text(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnText(key));

    [Fact]
    public async Task Tiles_show_a_title_card_when_there_is_no_art_and_never_the_word_missing()
    {
        FourGames();
        var layout = Render();
        await Loaded(layout);
        Assert.Empty(layout.FindAll("img.games-art"));
        var cards = layout.FindAll(".games-card");
        Assert.Equal(4, cards.Count);
        Assert.Contains("Contra", cards[0].TextContent);
        Assert.DoesNotContain("NES", cards[0].TextContent);
        Assert.Empty(layout.FindAll(".games-card-system"));
        Assert.All(layout.FindAll(".games-tile"), t => Assert.False(string.IsNullOrWhiteSpace(t.QuerySelector(".app-tile-line")?.TextContent)));
        Assert.Equal("NES", layout.FindAll(".games-tile")[0].QuerySelector(".app-tile-line")!.TextContent);
        Assert.DoesNotContain("missing", layout.Markup, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(4, layout.FindAll(".app-tile").Count);
        Assert.Contains("--cols:4", layout.Markup);
    }

    [Fact]
    public async Task A_tile_shows_the_picture_once_art_is_known_and_the_page_updates_by_itself()
    {
        FourGames();
        var layout = Render();
        await Loaded(layout);
        Assert.Empty(layout.FindAll("img.games-art"));

        // The picture is dropped next to the game; the next look finds it and the page re-renders.
        File.WriteAllBytes(Path.Combine(Tmp.FullName, "shares", "games", "ROMs", "Contra.png"), [0x89, 0x50, 0x4E, 0x47, 1, 2]);
        var vm = (GamesViewModel)_nav.Page!;
        _art.Request(vm.Games);
        await Idle(_art);
        layout.WaitForAssertion(() => Assert.Single(layout.FindAll("img.games-art")));
        var img = layout.Find("img.games-art");
        Assert.StartsWith("/games-art/", img.GetAttribute("src"));
        Assert.Equal("", img.GetAttribute("alt"));
        Assert.Equal(3, layout.FindAll(".games-card").Count);
    }

    [Fact]
    public async Task Keys_move_between_the_bar_and_the_grid_and_the_chip_looks_selected()
    {
        FourGames();
        var layout = Render();
        await Loaded(layout);
        await Key(layout, "ArrowUp");
        Assert.Equal("Search", layout.Find(".games-chip.focused").TextContent.Trim());
        await Key(layout, "ArrowRight");
        await Key(layout, "ArrowRight");
        await Key(layout, "ArrowRight");
        await Key(layout, "Enter");
        Assert.Equal("SNES", layout.Find(".games-chip.selected").TextContent.Trim());
        Assert.Equal("SNES", layout.Find(".games-chip.focused").TextContent.Trim());
        Assert.Equal(2, layout.FindAll(".app-tile").Count);
        Assert.Contains("SNES · 2 games", layout.Markup);
        await Key(layout, "ArrowDown");
        Assert.Empty(layout.FindAll(".games-chip.focused"));
        Assert.Single(layout.FindAll(".app-tile.focused"));
    }

    [Fact]
    public async Task A_physical_key_opens_the_search_and_the_grid_filters_live_and_back_clears_then_goes_home()
    {
        FourGames();
        var layout = Render();
        await Loaded(layout);
        await Text(layout, "z");
        Assert.Contains("Search your games", layout.Markup);
        Assert.Single(layout.FindAll(".app-tile"));
        await Key(layout, "Escape");
        Assert.Empty(layout.FindAll(".osk"));
        Assert.Contains("Search: z", layout.Find(".games-search").TextContent);
        Assert.Equal(LauncherScreen.Games, _nav.Screen);

        await Key(layout, "Escape");
        Assert.Equal(4, layout.FindAll(".app-tile").Count);
        Assert.Equal(LauncherScreen.Games, _nav.Screen);
        await Key(layout, "Escape");
        Assert.Equal(LauncherScreen.Home, _nav.Screen);
    }

    [Fact]
    public async Task Home_goes_home_even_with_the_keyboard_open_and_a_search_on()
    {
        FourGames();
        var layout = Render();
        await Loaded(layout);
        await Text(layout, "z");
        await Key(layout, "BrowserHome");
        Assert.Equal(LauncherScreen.Home, _nav.Screen);
    }

    [Fact]
    public async Task No_match_shows_the_friendly_lines()
    {
        FourGames();
        var layout = Render();
        await Loaded(layout);
        await Text(layout, "q");
        await Text(layout, "q");
        Assert.Equal(0, layout.FindAll(".app-tile").Count);
        Assert.Contains("No games match \"qq\".", layout.Markup);
        Assert.Contains("Press Back to see all your games.", layout.Markup);
    }

    [Fact]
    public async Task Clicking_a_chip_and_a_keyboard_key_works()
    {
        FourGames();
        var layout = Render();
        await Loaded(layout);
        layout.FindAll(".games-chip").First(c => c.TextContent.Trim() == "NES").Click();
        Assert.Equal(2, layout.FindAll(".app-tile").Count);
        layout.Find(".games-search").Click();
        Assert.NotEmpty(layout.FindAll(".osk"));
        layout.FindAll(".osk-key").First(k => k.TextContent.Trim() == "m").Click();
        Assert.Single(layout.FindAll(".app-tile"));
        Assert.Contains("Metroid", layout.Find(".games-title").TextContent);
    }
}

public class BoxArtSettingsTests : TestContext
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-boxart-");

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _tmp.Delete(true);
    }

    private LauncherNavigation _nav = null!;
    private PinSession _session = null!;
    private ScreenScraperLoginStore _store = null!;
    private FakeNavigationManager _fake = null!;

    private IRenderedComponent<MainLayout> Render(bool unlock = true, string path = "/settings/box-art")
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(_tmp.FullName, "pin") });
        pins.Create("1234");
        _session = new PinSession();
        _store = new ScreenScraperLoginStore(Path.Combine(_tmp.FullName, "ss", "login.json"));
        Services.AddSingleton(pins);
        Services.AddSingleton(_session);
        Services.AddSingleton(_store);
        _nav = Services.GetRequiredService<LauncherNavigation>();
        _fake = Services.GetRequiredService<FakeNavigationManager>();
        _fake.NavigateTo(path);
        var layout = RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<SettingsBoxArt>(0);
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

    private static async Task Type(IRenderedComponent<MainLayout> layout, string text)
    {
        await Key(layout, "Enter");
        foreach (var c in text)
        {
            await layout.InvokeAsync(() => layout.Instance.OnText(c.ToString()));
        }

        // Done is the last key of the bottom row; type with the keyboard then press Enter on Done via the mouse.
        layout.FindAll(".osk-key").First(k => k.TextContent.Trim() == "Done").Click();
    }

    private static string Focused(IRenderedComponent<MainLayout> layout) =>
        layout.Find(".setting-button.focused").TextContent.Trim();

    [Fact]
    public void The_settings_entry_and_route_exist_and_the_page_needs_the_pin()
    {
        var layout = Render(unlock: false);
        Assert.Contains("Enter your PIN", layout.Markup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Developer ID", layout.Markup);
        var nav = new LauncherNavigation(new PinSession());
        nav.SyncFromPath("/settings/box-art");
        Assert.Equal(LauncherScreen.BoxArt, nav.Screen);
        Assert.Equal(LauncherNavigation.BoxArtMenuIndex, nav.MenuIndex);
        Assert.Equal("/settings/box-art", nav.Path);
        Assert.True(nav.NeedsPin);
    }

    [Fact]
    public async Task Back_returns_to_the_menu_with_box_art_highlighted_and_home_goes_home()
    {
        var layout = Render();
        await Key(layout, "Escape");
        Assert.Equal(LauncherScreen.Settings, _nav.Screen);
        Assert.Equal(LauncherNavigation.BoxArtMenuId, _nav.MenuFocusId);
        _nav.SyncFromPath("/settings/box-art");
        _nav.Apply(NavCommand.Home);
        Assert.Equal(LauncherScreen.Home, _nav.Screen);
    }

    [Fact]
    public void The_page_says_what_it_is_for_in_short_plain_words()
    {
        var layout = Render();
        Assert.Contains("Couchbox finds box art by itself. ScreenScraper can find pictures for more games. It needs your own free ScreenScraper account.", layout.Markup);
        Assert.Contains("Your own pictures in the Games folder are always used first.", layout.Markup);
        Assert.Equal(["Developer ID", "Developer password", "User name (optional)", "User password (optional)"], layout.FindAll(".net-field-label").Select(l => l.TextContent.Trim()));
        Assert.DoesNotContain("Save", layout.FindAll(".setting-button").Select(b => b.TextContent.Trim()));
        Assert.DoesNotContain("Remove login", layout.Markup);
    }

    [Fact]
    public async Task Saving_remembers_the_login_and_never_draws_the_passwords()
    {
        var layout = Render();
        await Type(layout, "devname");
        await Key(layout, "ArrowDown");
        await Type(layout, "hunter2secret");
        await Key(layout, "ArrowDown");
        await Type(layout, "kid");
        await Key(layout, "ArrowDown");
        await Type(layout, "pa55word");
        Assert.DoesNotContain("hunter2secret", layout.Markup);
        Assert.DoesNotContain("pa55word", layout.Markup);

        layout.FindAll(".setting-button").First(b => b.TextContent.Trim() == "Save").Click();
        Assert.Contains("Saved. ScreenScraper will look for art Couchbox couldn't find.", layout.Markup);
        var saved = _store.Load();
        Assert.Equal("devname", saved!.DevId);
        Assert.Equal("hunter2secret", saved.DevPassword);
        Assert.Equal("kid", saved.User);
        Assert.Equal("pa55word", saved.UserPassword);
        Assert.DoesNotContain("hunter2secret", layout.Markup);
        Assert.DoesNotContain("pa55word", layout.Markup);
        Assert.Equal(2, layout.FindAll(".net-field-value").Count(v => v.TextContent.Trim() == "Saved"));
        Assert.Contains("Remove login", layout.Markup);

        // A fresh visit shows Saved too, still no passwords.
        var again = new BoxArtViewModel(_store);
        Assert.Equal("Saved", again.Value(BoxArtViewModel.DevPasswordId));
        Assert.DoesNotContain("hunter2secret", again.Value(BoxArtViewModel.DevPasswordId));
    }

    [Fact]
    public async Task Save_shows_only_when_the_developer_pair_is_filled_and_a_failure_is_plain()
    {
        var layout = Render();
        await Type(layout, "devname");
        Assert.DoesNotContain("Save", layout.FindAll(".setting-button").Select(b => b.TextContent.Trim()));
        await Key(layout, "ArrowDown");
        await Type(layout, "secret");
        Assert.Contains("Save", layout.FindAll(".setting-button").Select(b => b.TextContent.Trim()));

        // A user name with no password cannot be stored.
        await Key(layout, "ArrowDown");
        await Type(layout, "kid");
        layout.FindAll(".setting-button").First(b => b.TextContent.Trim() == "Save").Click();
        Assert.Contains("Couldn't save. Try again.", layout.Markup);
        Assert.Null(_store.Load());
    }

    [Fact]
    public async Task Esc_on_the_keyboard_cancels_that_fields_edit()
    {
        var layout = Render();
        await Key(layout, "Enter");
        await layout.InvokeAsync(() => layout.Instance.OnText("x"));
        await Key(layout, "Escape");
        Assert.Empty(layout.FindAll(".osk"));
        Assert.Equal("Not set", layout.FindAll(".net-field-value")[0].TextContent.Trim());
        Assert.Equal(LauncherScreen.BoxArt, _nav.Screen);
    }

    [Fact]
    public async Task Remove_login_asks_first_and_keep_it_leaves_everything_as_it_was()
    {
        _store = new ScreenScraperLoginStore(Path.Combine(_tmp.FullName, "ss", "login.json"));
        Assert.True(_store.Save("dev", "pw"));
        var layout = Render();
        Assert.Contains("Remove login", layout.Markup);
        layout.FindAll(".setting-button").First(b => b.TextContent.Trim() == "Remove login").Click();
        Assert.Contains("Remove the ScreenScraper login?", layout.Markup);
        Assert.Equal(["Remove", "Keep it"], layout.FindAll(".setting-button").Select(b => b.TextContent.Trim()));
        Assert.Equal("Keep it", Focused(layout));

        await Key(layout, "Escape");
        Assert.DoesNotContain("Remove the ScreenScraper login?", layout.Markup);
        Assert.NotNull(_store.Load());
        layout.FindAll(".setting-button").First(b => b.TextContent.Trim() == "Remove login").Click();
        layout.FindAll(".setting-button").First(b => b.TextContent.Trim() == "Keep it").Click();
        Assert.NotNull(_store.Load());

        layout.FindAll(".setting-button").First(b => b.TextContent.Trim() == "Remove login").Click();
        layout.FindAll(".setting-button").First(b => b.TextContent.Trim() == "Remove").Click();
        Assert.Null(_store.Load());
        Assert.Contains("Removed.", layout.Markup);
        Assert.DoesNotContain("Remove login", layout.Markup);
    }
}
