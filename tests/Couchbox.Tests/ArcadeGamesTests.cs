using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Web;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The Games page with arcade games: chip, tiles, search, and the line when the core isn't on the box yet.</summary>
public class ArcadeGamesPageTests : GamesScreenBase
{
    private string MameFolder => Path.Combine(Tmp.FullName, "shares", "games", "ROMs", "mame");

    private GameLibrary ArcadeLibrary(bool arcadeInList = true) =>
        new(new MockFolderClient(Folder()), new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") }, Games,
            () => TestCatalog.Build().Find("games")!.GameSystems, arcade: arcadeInList ? () => ArcadeKit.Arcade : null, apps: Apps);

    private void CoreIsThere() => File.WriteAllText(Path.Combine(Apps.CoresDir, "mame2010_libretro.so"), "core");

    private void ArcadeGames()
    {
        ArcadeKit.Set(MameFolder, "altbeast");
        ArcadeKit.Set(MameFolder, "tmnt2");
        ArcadeKit.Set(MameFolder, "goldnaxe");
    }

    private async Task<GamesViewModel> Open(bool arcadeInList = true)
    {
        var vm = new GamesViewModel(ArcadeLibrary(arcadeInList), Player);
        await vm.ScanAsync();
        return vm;
    }

    [Fact]
    public async Task The_arcade_chip_comes_after_NES_and_SNES_and_shows_only_when_arcade_games_are_there()
    {
        CoreIsThere();
        FourGames();
        Assert.Equal(["Search", "All", "NES", "SNES", "Controls", "View", "ROMs folder", "Games library", "Settings"], (await Open()).Bar.Select(b => b.Label));

        ArcadeGames();
        var vm = await Open();
        Assert.Equal(["Search", "All", "NES", "SNES", "Arcade", "Controls", "View", "ROMs folder", "Games library", "Settings"], vm.Bar.Select(b => b.Label));
        Assert.Equal(7, vm.Games.Count);
        Assert.Null(vm.ArcadeUpdateLine);
    }

    [Fact]
    public async Task Only_arcade_games_give_only_the_arcade_chip()
    {
        CoreIsThere();
        ArcadeGames();
        var vm = await Open();
        Assert.Equal(["Search", "All", "Arcade", "Controls", "View", "ROMs folder", "Games library", "Settings"], vm.Bar.Select(b => b.Label));
        Assert.Equal(["Altered Beast", "Golden Axe", "Teenage Mutant Ninja Turtles - Turtles in Time"], vm.Games.Select(g => g.Title));
        Assert.All(vm.Games, g => Assert.Equal(("arcade", "Arcade"), (g.SystemId, g.SystemName)));
    }

    [Fact]
    public async Task The_arcade_chip_filters_and_search_finds_arcade_titles_beside_the_others()
    {
        CoreIsThere();
        FourGames();
        ArcadeGames();
        var vm = await Open();
        vm.Handle(NavCommand.Up);
        for (var i = 0; i < 4; i++)
        {
            vm.Handle(NavCommand.Right);
        }

        Assert.Equal("arcade", vm.Bar[vm.BarIndex].Id);
        vm.Handle(NavCommand.Select);
        Assert.Equal("arcade", vm.SystemFilter);
        Assert.Equal(["Altered Beast", "Golden Axe", "Teenage Mutant Ninja Turtles - Turtles in Time"], vm.Games.Select(g => g.Title));
        Assert.Equal("Arcade · 3 games", vm.FilterLine);

        var all = await Open();
        all.Handle(NavCommand.Up);
        all.Handle(NavCommand.Select);
        foreach (var c in "turtles")
        {
            all.HandleText(c.ToString());
        }

        Assert.Equal(["Teenage Mutant Ninja Turtles - Turtles in Time"], all.Games.Select(g => g.Title));
    }

    [Fact]
    public async Task Without_arcade_in_the_list_arcade_zips_are_not_games()
    {
        CoreIsThere();
        FourGames();
        ArcadeGames();
        var vm = await Open(arcadeInList: false);
        Assert.Equal(["Search", "All", "NES", "SNES", "Controls", "View", "ROMs folder", "Games library", "Settings"], vm.Bar.Select(b => b.Label));
        Assert.Equal(4, vm.Games.Count);
        Assert.Null(vm.ArcadeUpdateLine);
    }

    [Fact]
    public async Task With_the_core_missing_no_arcade_tile_shows_and_one_short_line_says_what_to_do()
    {
        FourGames();
        ArcadeGames();
        var vm = await Open();
        Assert.Equal(["Search", "All", "NES", "SNES", "Controls", "View", "ROMs folder", "Games library", "Settings"], vm.Bar.Select(b => b.Label));
        Assert.Equal(4, vm.Games.Count);
        Assert.True(vm.ArcadeNeedsUpdate);
        Assert.Equal("Arcade games need an update: open Store, Retro Games, then Update.", vm.ArcadeUpdateLine);
        Assert.Null(vm.EmptyMessage);

        // Only arcade games and no core: the line takes the place of "No NES or SNES games".
        var only = TestFolder("arcade-only");
        ArcadeKit.Set(Path.Combine(only, "ROMs", "Arcade"), "altbeast");
        var lone = new GamesViewModel(new GameLibrary(new MockFolderClient(), new FolderPaths { SharesDir = Path.Combine(only, "none") }, Games with { LocalGamesDir = Path.Combine(only, "ROMs") },
            () => TestCatalog.Build().Find("games")!.GameSystems, arcade: () => ArcadeKit.Arcade, apps: Apps), Player);
        await lone.ScanAsync();
        Assert.Empty(lone.Games);
        Assert.Equal(GamesViewModel.ArcadeUpdateText, lone.EmptyMessage);
    }

    [Fact]
    public async Task Once_the_core_is_there_the_line_goes_and_the_tiles_come()
    {
        ArcadeGames();
        var vm = await Open();
        Assert.True(vm.ArcadeNeedsUpdate);
        CoreIsThere();
        await vm.ScanAsync();
        Assert.False(vm.ArcadeNeedsUpdate);
        Assert.Null(vm.ArcadeUpdateLine);
        Assert.Equal(3, vm.Games.Count);
    }

    [Fact]
    public async Task A_games_folder_with_no_arcade_files_never_shows_the_line_even_with_the_core_missing()
    {
        FourGames();
        var vm = await Open();
        Assert.False(vm.ArcadeNeedsUpdate);
        Assert.Null(vm.ArcadeUpdateLine);
    }

    private string TestFolder(string name)
    {
        var path = Path.Combine(Tmp.FullName, name);
        Directory.CreateDirectory(path);
        return path;
    }
}

public class ArcadeGamesPageRenderTests : GamesScreenBase, IDisposable
{
    private sealed class Host : TestContext
    {
    }

    private readonly Host _ctx = new();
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
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        pins.Create("1234");
        var art = NewResolver();
        _ctx.Services.AddSingleton(paths);
        _ctx.Services.AddSingleton(pins);
        _ctx.Services.AddSingleton(new PinSession());
        _ctx.Services.AddSingleton(Player);
        _ctx.Services.AddSingleton(new GameLibrary(new MockFolderClient(Folder()), new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") }, Games,
            () => TestCatalog.Build().Find("games")!.GameSystems, arcade: () => ArcadeKit.Arcade, apps: Apps));
        _ctx.Services.AddSingleton(art);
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

    [Fact]
    public async Task The_page_shows_the_update_line_when_arcade_games_need_the_core_and_arcade_tiles_when_it_is_there()
    {
        FourGames();
        ArcadeKit.Set(Path.Combine(Tmp.FullName, "shares", "games", "ROMs", "mame"), "altbeast");
        var layout = Render();
        await Until(() => _nav.Page is GamesViewModel { Scanning: false });
        layout.Render();
        Assert.Contains("Arcade games need an update: open Store, Retro Games, then Update.", layout.Markup);
        Assert.DoesNotContain("Altered Beast", layout.Markup);
        Assert.DoesNotContain("Arcade</button>", layout.Markup);

        File.WriteAllText(Path.Combine(Apps.CoresDir, "mame2010_libretro.so"), "core");
        await ((GamesViewModel)_nav.Page!).ScanAsync();
        layout.Render();
        Assert.DoesNotContain("need an update", layout.Markup);
        Assert.Contains("Altered Beast", layout.Markup);
        Assert.Contains("Arcade", layout.FindAll(".games-chip").Select(c => c.TextContent.Trim()));
    }
}

/// <summary>Needs attention lists the arcade zips that can't be played, as listed-only items after tidy-up's own.</summary>
public class ArcadeNeedsAttentionTests : TidyTestBase
{
    protected override GameSystem? ArcadeForTests => ArcadeKit.Arcade;

    private string Mame(string rel = "") => P("mame" + (rel.Length == 0 ? "" : "/" + rel));

    private async Task<List<AttentionItem>> ItemsAsync() => (await Svc.GetNeedsAttentionAsync()).ToList();

    [Fact]
    public async Task Hidden_arcade_zips_are_listed_with_their_reason_no_actions_and_where_they_still_are()
    {
        ArcadeKit.Set(Mame(), "tmnt");
        ArcadeKit.Set(Mame(), "tmntua");   // fine: its parent is here
        ArcadeKit.Set(Mame(), "aliensu");  // needs aliens.zip
        ArcadeKit.WebPage(Mame(), "xmen");
        ArcadeKit.Set(Mame(), "mslug6");
        var items = (await ItemsAsync()).ToDictionary(i => i.FileName);
        Assert.Equal(["aliensu.zip", "mslug6.zip", "xmen.zip"], items.Keys.Order().ToArray());

        var needs = items["aliensu.zip"];
        Assert.Equal("Needs aliens.zip, which isn't in your library", needs.Reason);
        Assert.Equal(Reasons.NeedsParent, needs.ReasonCode);
        Assert.Equal("Media, still in mame/", needs.Where);
        Assert.Empty(needs.Actions);
        Assert.Null(needs.Blocked);
        Assert.Null(needs.SuggestedName);
        Assert.Equal("Not a game Couchbox can play", items["mslug6.zip"].Reason);
        Assert.Equal("Not a game file", items["xmen.zip"].Reason);
        Assert.All(items.Values, i => Assert.Empty(i.Actions));
        Assert.Equal(3, items.Values.Select(i => i.Id).Distinct().Count());
    }

    [Fact]
    public async Task The_real_needs_attention_files_come_first_and_stay_as_they_were()
    {
        Put("Needs attention/zzz nothing.nes", new byte[40]);
        PutText("Needs attention/page.zip", "<html>");
        ArcadeKit.Set(Mame(), "aliensu");
        ArcadeKit.Set(Mame("Capcom"), "ddtodu");
        var items = await ItemsAsync();
        Assert.Equal(["page.zip", "zzz nothing.nes", "ddtodu.zip", "aliensu.zip"], items.Select(i => i.FileName));
        Assert.Equal([AttentionAction.Identify], items[1].Actions);
        Assert.Equal("Media, still in mame/Capcom/", items[2].Where);
        Assert.Equal(4, items.Select(i => i.Id).Distinct().Count());

        // Without arcade in the list nothing is added.
        var legacy = new GameTidyService(RootList, Games, Apps, () => Systems, Gate, () => GameRunning, "test", Logged.Add, null);
        Assert.Equal(["page.zip", "zzz nothing.nes"], (await legacy.GetNeedsAttentionAsync()).Select(i => i.FileName));
    }

    [Fact]
    public async Task Files_already_in_Needs_attention_are_not_listed_twice_and_a_box_folder_is_looked_at_too()
    {
        ArcadeKit.Set(Path.Combine(Roms, "Needs attention", "mame"), "aliensu");
        ArcadeKit.WebPage(BoxDir + "/Arcade", "xmen");
        RootList.List.Add(new TidyRoot(TidyRoot.BoxId, "This box", BoxDir, true));
        var items = await ItemsAsync();
        // The one in Needs attention is tidy-up's own item (no record: could not identify); the box one is listed only.
        Assert.Equal(["aliensu.zip", "xmen.zip"], items.Select(i => i.FileName));
        Assert.Equal("Couldn't identify", items[0].Reason);
        Assert.Equal("This box, still in Arcade/", items[1].Where);
        Assert.Empty(items[1].Actions);
    }

    [Fact]
    public async Task No_tidy_action_can_resolve_a_listed_only_item_and_nothing_moves()
    {
        var zip = ArcadeKit.Set(Mame(), "aliensu");
        var item = Assert.Single(await ItemsAsync());
        foreach (var result in new[] { await Svc.PutBackAsync(item.Id), await Svc.ConfirmAsync(item.Id), await Svc.KeepThisCopyAsync(item.Id) })
        {
            Assert.False(result.Ok);
            Assert.Equal("That file isn't in Needs attention any more.", result.Message);
        }

        Assert.True(File.Exists(zip));
        Assert.False(Directory.Exists(P("Needs attention")));
        Assert.Empty(Directory.GetFiles(Mame(), "*", SearchOption.AllDirectories).Where(f => !f.EndsWith("aliensu.zip")));
    }

    [Fact]
    public async Task The_web_page_lists_them_with_the_reason_and_no_buttons()
    {
        ArcadeKit.Set(Mame(), "aliensu");
        Put("Needs attention/zzz nothing.nes", new byte[40]);
        var html = WebGamesLibrary.NeedsHtml(await ItemsAsync(), "<input>");
        Assert.Contains("aliensu.zip", html);
        Assert.Contains("Needs aliens.zip, which isn&#39;t in your library", html.Replace("&#x27;", "&#39;"));
        var arcadeRow = html[html.IndexOf("aliensu.zip", StringComparison.Ordinal)..];
        Assert.DoesNotContain("<form", arcadeRow);
        Assert.DoesNotContain("Identify", arcadeRow);
        Assert.DoesNotContain("Put back", arcadeRow);
    }

    [Fact]
    public async Task The_TV_list_shows_them_and_opening_one_offers_only_Back()
    {
        ArcadeKit.Set(Mame(), "aliensu");
        var jobs = new TidyJobs(Svc);
        var vm = new GamesLibraryViewModel(jobs);
        await vm.Work;
        Select(vm, "needs");
        await Until(() => vm.Busy is null && vm.View == GlView.Attention);
        var row = Assert.Single(vm.Items, i => i.Label == "aliensu.zip");
        Assert.Equal("Needs aliens.zip, which isn't in your library", row.Detail);
        Select(vm, row.Id);
        Assert.Equal(GlView.AttentionItem, vm.View);
        Assert.Equal(["Back"], vm.Items.Select(i => i.Label));
        vm.Handle(NavCommand.Back);
        Assert.Equal(GlView.Attention, vm.View);
    }

    private static async Task Until(Func<bool> done)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            await Task.Delay(10);
        }

        Assert.True(done(), "timed out");
    }

    private static void Select(GamesLibraryViewModel vm, string id)
    {
        for (var i = 0; i < 400 && vm.FocusId != id; i++)
        {
            var items = vm.Items.Select(x => x.Id).ToList();
            vm.Handle(items.IndexOf(id) < items.IndexOf(vm.FocusId) ? NavCommand.Up : NavCommand.Down);
        }

        Assert.Equal(id, vm.FocusId);
        vm.Handle(NavCommand.Select);
    }
}

/// <summary>Box art: own picture, libretro MAME by description, ScreenScraper system 75, else a title card.</summary>
public class ArcadeArtTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-arcade-art-");
    private readonly List<GameArtResolver> _resolvers = [];

    public ArcadeArtTests()
    {
        Paths = new GamesPaths { ArtDir = Path.Combine(_tmp.FullName, "art") };
        Login = new ScreenScraperLoginStore(Path.Combine(_tmp.FullName, "ss", "login.json"));
        Folder = Path.Combine(_tmp.FullName, "ROMs", "mame");
    }

    private GamesPaths Paths { get; }

    private ScreenScraperLoginStore Login { get; }

    private string Folder { get; }

    public void Dispose()
    {
        foreach (var r in _resolvers)
        {
            r.Dispose();
        }

        _tmp.Delete(true);
    }

    private GameEntry Game(string set)
    {
        var path = ArcadeKit.Set(Folder, set);
        var s = ArcadeLists.Arcade.Find(set)!;
        return new GameEntry(ArcadeFolders.FriendlyName(s), "arcade", "Arcade", "mame2010_libretro.so", path, ArtName: s.Description);
    }

    private async Task<(GameArtResolver, FakeHandler)> Run(GameEntry game, Func<HttpRequestMessage, HttpResponseMessage>? respond = null)
    {
        var handler = new FakeHandler(respond ?? (_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var r = new GameArtResolver(Paths, Login, new HttpClient(handler), new FakeNow(), _ => { }, new GameArtOptions { FileTimeout = TimeSpan.FromSeconds(5) });
        _resolvers.Add(r);
        r.Request([game]);
        var until = DateTime.UtcNow.AddSeconds(15);
        await Task.Delay(20);
        while (r.Pending > 0 && DateTime.UtcNow < until)
        {
            await Task.Delay(10);
        }

        Assert.Equal(0, r.Pending);
        return (r, handler);
    }

    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    [Fact]
    public async Task The_shipped_arcade_names_load_and_arcade_has_its_repo_and_screenscraper_system()
    {
        var art = ArtSystems.Find("arcade")!;
        Assert.Equal(("MAME", 75), (art.Repo, art.ScreenScraperId));
        var names = ArtNameLists.For("arcade")!;
        Assert.True(names.Count > 5000);
        Assert.Equal("Altered Beast (set 8, 8751 317-0078)", names.Match("Altered Beast (set 8, 8751 317-0078)"));
    }

    [Fact]
    public async Task Your_own_picture_by_the_zips_name_comes_first_and_nothing_is_downloaded()
    {
        var game = Game("altbeast");
        Directory.CreateDirectory(Path.Combine(Folder, "boxart"));
        File.WriteAllBytes(Path.Combine(Folder, "boxart", "altbeast.png"), Png);
        var (r, handler) = await Run(game);
        Assert.True(r.TryGet(GameArtResolver.KeyFor(game), out var file));
        Assert.Equal(Path.Combine(Folder, "boxart", "altbeast.png"), file.Path);
        Assert.Empty(handler.Urls);
    }

    [Fact]
    public async Task Libretro_is_asked_for_the_full_mame_description_and_the_picture_is_saved_beside_the_games()
    {
        var game = Game("altbeast");
        var (r, handler) = await Run(game, _ => Ok(Png));
        var url = Assert.Single(handler.Urls);
        Assert.Equal("https://raw.githubusercontent.com/libretro-thumbnails/MAME/HEAD/Named_Boxarts/Altered%20Beast%20%28set%208%2C%208751%20317-0078%29.png", url);
        var saved = Path.Combine(Folder, "boxart", "altbeast.png");
        Assert.Equal(Png, File.ReadAllBytes(saved));
        Assert.True(r.TryGet(GameArtResolver.KeyFor(game), out var file));
        Assert.Equal(saved, file.Path);
        Assert.False(Directory.Exists(Paths.ArtDir));
    }

    [Fact]
    public async Task When_the_folder_cannot_take_it_the_picture_goes_to_the_box_cache_under_arcade()
    {
        var game = Game("altbeast");
        File.WriteAllText(Path.Combine(Folder, "boxart"), "a file, so no folder can be made");
        var (r, _) = await Run(game, _ => Ok(Png));
        Assert.True(r.TryGet(GameArtResolver.KeyFor(game), out var file));
        Assert.Equal(Path.Combine(Paths.ArtDir, "arcade", "altbeast.png"), file.Path);
    }

    [Fact]
    public async Task Screenscraper_is_asked_with_system_75_and_the_zip_file_name_when_a_login_is_saved()
    {
        Assert.True(Login.Save("devid-XYZ", "devpassword-ABC"));
        var game = Game("altbeast");
        var (_, handler) = await Run(game);
        var api = Assert.Single(handler.Urls, u => u.Contains("jeuInfos"));
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(api).Query);
        Assert.Equal("75", query["systemeid"]);
        Assert.Equal("altbeast.zip", query["romnom"]);
        Assert.Null(query["crc"]);
        Assert.Null(query["romtaille"]);
        Assert.Contains(handler.Urls, u => u.Contains("/MAME/HEAD/Named_Boxarts/"));
    }

    [Fact]
    public async Task With_nothing_found_and_no_login_there_is_no_picture_and_the_tile_draws_a_title_card()
    {
        var game = Game("altbeast");
        var (r, handler) = await Run(game);
        Assert.False(r.TryGet(GameArtResolver.KeyFor(game), out _));
        Assert.Null(r.ArtUrl(game));
        Assert.DoesNotContain(handler.Urls, u => u.Contains("jeuInfos"));
        Assert.False(Directory.Exists(Path.Combine(Folder, "boxart")));
    }

    [Fact]
    public async Task A_clone_without_an_exact_picture_name_still_finds_its_titles_picture()
    {
        // tmntua's description is not in the thumbnail list as written, but its title is: the closest name is asked for.
        var game = Game("tmntua");
        var (_, handler) = await Run(game, _ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var url = Assert.Single(handler.Urls);
        Assert.Contains("/MAME/HEAD/Named_Boxarts/", url);
        Assert.Contains("Teenage%20Mutant%20Ninja%20Turtles", url);
    }
}
