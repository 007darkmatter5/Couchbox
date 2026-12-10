using System.IO.Compression;
using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Pin;
using Couchbox.Tests.Look;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The ROMs folder (0.6.22): the saved pick, the path rules, and what the Games scan looks at.</summary>
public class RomsFolderLogicTests : PlayerTestBase
{
    private readonly FolderPaths _folderPaths;

    public RomsFolderLogicTests()
    {
        _folderPaths = new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") };
    }

    private static FolderItem Folder(string id, string? usedFor = "ROMs", FolderState state = FolderState.Online, string access = FolderAccess.ReadWrite) =>
        new(id, id, FolderTypes.Smb, access, usedFor, state, null, true);

    private GameLibrary Library(params FolderItem[] folders) =>
        new(new MockFolderClient(folders), _folderPaths, Games, () => TestCatalog.Build().Find("games")!.GameSystems, log: Log.Add);

    private void Rom(string relative)
    {
        var path = Path.Combine(Tmp.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }

    // ---- the store ----

    [Fact]
    public void The_pick_is_saved_and_loaded_and_leaves_no_temp_file()
    {
        var store = new RomsFolderStore(Games);
        Assert.Null(store.Load());
        Assert.True(store.Save(new RomsPick("games", "ROMs/nes")));
        Assert.Equal(new RomsPick("games", "ROMs/nes"), store.Load());
        Assert.Equal(["roms.json"], Directory.GetFiles(Games.ConfigDir).Select(Path.GetFileName));
        Assert.Contains("\"folderId\"", File.ReadAllText(Games.RomsFile));
        Assert.Contains("\"path\"", File.ReadAllText(Games.RomsFile));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{}")]
    [InlineData("{\"folderId\":\"games\"}")]
    [InlineData("{\"folderId\":\"games\",\"path\":\"../etc\"}")]
    [InlineData("{\"folderId\":\"\",\"path\":\"ROMs\"}")]
    public void A_damaged_file_means_not_chosen_yet(string content)
    {
        Directory.CreateDirectory(Games.ConfigDir);
        File.WriteAllText(Games.RomsFile, content);
        Assert.Null(new RomsFolderStore(Games).Load());
    }

    [Fact]
    public void An_unsafe_path_is_never_saved()
    {
        var store = new RomsFolderStore(Games);
        Assert.False(store.Save(new RomsPick("games", "../x")));
        Assert.False(store.Save(new RomsPick("games", "")));
        Assert.False(File.Exists(Games.RomsFile));
    }

    // ---- path safety ----

    [Theory]
    [InlineData("..")]
    [InlineData("ROMs/../..")]
    [InlineData("../ROMs")]
    [InlineData("/etc")]
    [InlineData("ROMs//nes")]
    [InlineData("ROMs/")]
    [InlineData("ROMs\\nes")]
    [InlineData(".hidden")]
    [InlineData("ROMs/.hidden/x")]
    [InlineData(".")]
    [InlineData("ROMs/nes\n")]
    public void Unsafe_paths_are_refused(string path)
    {
        Assert.False(RomsPath.IsSafeRelative(path));
        Assert.Null(RomsPath.Resolve(Path.Combine(Tmp.FullName, "shares", "games"), path));
    }

    [Fact]
    public void Normal_nested_paths_are_fine_and_the_root_only_when_asked()
    {
        Assert.True(RomsPath.IsSafeRelative("ROMs"));
        Assert.True(RomsPath.IsSafeRelative("ROMs/Nintendo games/nes"));
        Assert.False(RomsPath.IsSafeRelative(""));
        Assert.True(RomsPath.IsSafeRelative("", allowRoot: true));
        Assert.False(RomsPath.IsSafeRelative(null));
        var mount = Path.Combine(Tmp.FullName, "shares", "games");
        Directory.CreateDirectory(Path.Combine(mount, "ROMs", "nes"));
        Assert.Equal(Path.Combine(mount, "ROMs", "nes"), RomsPath.Resolve(mount, "ROMs/nes"));
        Assert.Equal(Path.GetFullPath(mount), RomsPath.Resolve(mount, "", allowRoot: true));
        // A folder that isn't there yet still resolves (Create uses it).
        Assert.NotNull(RomsPath.Resolve(mount, "New"));
    }

    [Fact]
    public void A_link_that_leaves_the_mount_is_refused_even_in_the_middle_of_a_path()
    {
        var mount = Path.Combine(Tmp.FullName, "shares", "games");
        var outside = Path.Combine(Tmp.FullName, "outside");
        Directory.CreateDirectory(Path.Combine(outside, "deep"));
        Directory.CreateDirectory(mount);
        Directory.CreateSymbolicLink(Path.Combine(mount, "Link"), outside);
        Assert.Null(RomsPath.Resolve(mount, "Link"));
        Assert.Null(RomsPath.Resolve(mount, "Link/deep"));
        Assert.DoesNotContain("Link", RomsPath.SubfolderNames(mount));
    }

    // ---- the scan ----

    [Fact]
    public async Task Only_the_picked_ROMs_folder_is_scanned_and_local_games_still_come()
    {
        Rom("shares/games/ROMs/nes/Mario.nes");
        Rom("shares/games/Top.nes");
        Rom("shares/games/Other/Side.sfc");
        Rom("local/Alpha.smc");
        var library = Library(Folder("games"));
        Assert.True(library.Roms.Save(new RomsPick("games", "ROMs")));
        var result = await library.ScanAsync();
        Assert.Equal(LibraryState.Found, result.State);
        Assert.Equal(["Alpha", "Mario"], result.Games.Select(g => g.Title));
    }

    [Theory]
    [InlineData("ROMs")]
    [InlineData("roms")]
    public async Task One_ROMs_folder_is_picked_saved_and_scanned_with_one_plain_log_line(string name)
    {
        Rom($"shares/games/{name}/nes/Mario.nes");
        Rom("shares/games/Other/Side.sfc");
        var library = Library(Folder("games"));
        var result = await library.ScanAsync();
        Assert.Equal(LibraryState.Found, result.State);
        Assert.Equal(["Mario"], result.Games.Select(g => g.Title));
        Assert.Equal(new RomsPick("games", name), library.Roms.Load());
        Assert.Equal(["couchbox-games: ROMs folder chosen automatically"], Log);
    }

    [Fact]
    public async Task Two_Games_folders_with_a_ROMs_folder_each_ask_for_a_choice_and_save_nothing()
    {
        Rom("shares/a/ROMs/Mario.nes");
        Rom("shares/b/ROMs/Zelda.sfc");
        var library = Library(Folder("a"), Folder("b"));
        var result = await library.ScanAsync();
        Assert.Equal(LibraryState.ChooseRomsFolder, result.State);
        Assert.Empty(result.Games);
        Assert.Null(library.Roms.Load());
        Assert.Empty(Log);
    }

    [Fact]
    public async Task No_ROMs_folder_asks_for_a_choice_and_local_games_stay_shown_below_the_prompt()
    {
        Rom("shares/games/Other/Side.sfc");
        Rom("local/Alpha.smc");
        var result = await Library(Folder("games")).ScanAsync();
        Assert.Equal(LibraryState.ChooseRomsFolder, result.State);
        Assert.Equal(["Alpha"], result.Games.Select(g => g.Title));
    }

    [Fact]
    public async Task A_pick_on_a_removed_network_folder_is_chosen_again()
    {
        Rom("shares/games/ROMs/Mario.nes");
        var library = Library(Folder("games"));
        Assert.True(library.Roms.Save(new RomsPick("gone", "ROMs")));
        var result = await library.ScanAsync();
        Assert.Equal(["Mario"], result.Games.Select(g => g.Title));
        Assert.Equal(new RomsPick("games", "ROMs"), library.Roms.Load());

        Directory.Delete(Path.Combine(Tmp.FullName, "shares/games/ROMs"), true);
        Assert.True(library.Roms.Save(new RomsPick("media", "ROMs")));
        Assert.Equal(LibraryState.ChooseRomsFolder, (await Library(Folder("games"), Folder("media", "Movies, shows and music")).ScanAsync()).State);
    }

    [Fact]
    public async Task A_deleted_ROMs_subfolder_says_it_is_missing_and_an_offline_folder_says_offline()
    {
        Rom("shares/games/Other/Side.sfc");
        var library = Library(Folder("games"));
        Assert.True(library.Roms.Save(new RomsPick("games", "ROMs/nes")));
        Assert.Equal(LibraryState.RomsFolderMissing, (await library.ScanAsync()).State);

        var offline = Library(Folder("games", state: FolderState.Offline));
        Assert.Equal(LibraryState.Offline, (await offline.ScanAsync()).State);

        // Online in the list but the share does not answer.
        Assert.True(library.Roms.Save(new RomsPick("games", "ROMs")));
        var gone = new GameLibrary(new MockFolderClient(Folder("other")), new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "nowhere") }, Games, () => [], log: Log.Add);
        Assert.Equal(LibraryState.Offline, (await gone.ScanAsync()).State);
    }

    [Fact]
    public async Task No_Games_folder_is_still_no_folder()
    {
        Assert.Equal(LibraryState.NoFolder, (await Library(Folder("media", "Movies, shows and music")).ScanAsync()).State);
    }

    [Fact]
    public async Task A_folder_of_arcade_zips_with_no_game_inside_does_not_break_or_stall_the_scan()
    {
        var arcade = Path.Combine(Tmp.FullName, "shares/games/ROMs/Arcade");
        Directory.CreateDirectory(arcade);
        for (var i = 0; i < 60; i++)
        {
            using var zip = ZipFile.Open(Path.Combine(arcade, $"game{i}.zip"), ZipArchiveMode.Create);
            var entry = zip.CreateEntry("rom.bin");
            await using var stream = entry.Open();
            await stream.WriteAsync(new byte[2048]);
        }

        Rom("shares/games/ROMs/Mario.nes");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await Library(Folder("games")).ScanAsync();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20));
        Assert.Equal(LibraryState.Found, result.State);
        Assert.Equal(["Mario"], result.Games.Select(g => g.Title));
    }

    // ---- the service the picker and the web page share ----

    [Fact]
    public async Task The_service_saves_only_real_subfolders_of_online_Games_folders_and_makes_ROMs_only_where_it_may()
    {
        Directory.CreateDirectory(Path.Combine(Tmp.FullName, "shares/games/ROMs/nes"));
        Directory.CreateDirectory(Path.Combine(Tmp.FullName, "shares/ro"));
        var client = new MockFolderClient(Folder("games"), Folder("ro", access: FolderAccess.ReadOnly), Folder("media", "Movies, shows and music"));
        var service = new RomsFolderService(client, _folderPaths, new RomsFolderStore(Games), Apps);

        Assert.True(await service.UseAsync("games", "ROMs/nes"));
        Assert.Equal("games / ROMs / nes", await service.CurrentAsync());
        Assert.False(await service.UseAsync("games", ".."));
        Assert.False(await service.UseAsync("games", ""));
        Assert.False(await service.UseAsync("games", "ROMs/missing"));
        Assert.False(await service.UseAsync("media", "ROMs"));
        Assert.False(await service.UseAsync("nope", "ROMs"));

        Assert.Equal(RomsOutcome.ReadOnly, await service.CreateAsync("ro"));
        Assert.False(Directory.Exists(Path.Combine(Tmp.FullName, "shares/ro/ROMs")));
        Assert.Equal(RomsOutcome.Failed, await service.CreateAsync("media"));
        Directory.Delete(Path.Combine(Tmp.FullName, "shares/games/ROMs"), true);
        Assert.Equal(RomsOutcome.Ok, await service.CreateAsync("games"));
        Assert.True(Directory.Exists(Path.Combine(Tmp.FullName, "shares/games/ROMs")));
    }
}

/// <summary>The TV: the Settings entry, the ROMs folder page and its browser, and the Games prompt.</summary>
public class RomsFolderScreenTests : PlayerTestBase, IDisposable
{
    private sealed class Host : TestContext
    {
    }

    private readonly Host _ctx = new();
    private readonly FolderPaths _folderPaths;
    private MockFolderClient _client = null!;
    private LauncherNavigation _nav = null!;
    private PinSession _session = null!;
    private FakeNavigationManager _fake = null!;
    private RomsFolderService _service = null!;

    public RomsFolderScreenTests()
    {
        _folderPaths = new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") };
    }

    void IDisposable.Dispose()
    {
        _ctx.Dispose();
        base.Dispose();
    }

    private static FolderItem Folder(string id, string? usedFor = "ROMs", FolderState state = FolderState.Online, string access = FolderAccess.ReadWrite) =>
        new(id, id, FolderTypes.Smb, access, usedFor, state, null, true);

    private void Dir(string relative) => Directory.CreateDirectory(Path.Combine(Tmp.FullName, relative));

    private void Install()
    {
        Directory.CreateDirectory(Apps.AppsDir);
        InstalledStore.Write(Apps, [new InstalledApp("games", "1.0", "flatpak", "r", "c", [], DateTimeOffset.UtcNow)]);
    }

    private IRenderedComponent<MainLayout> Render<T>(string path, bool unlock = true, params FolderItem[] folders)
        where T : IComponent
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddScoped<LauncherNavigation>();
        HomeTestServices.Add(_ctx.Services, Path.Combine(Tmp.FullName, "home"));
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        pins.Create("1234");
        _session = new PinSession();
        _client = new MockFolderClient(folders);
        _service = new RomsFolderService(_client, _folderPaths, new RomsFolderStore(Games), Apps) { Timeout = TimeSpan.FromSeconds(5) };
        _ctx.Services.AddSingleton(Apps);
        _ctx.Services.AddSingleton(pins);
        _ctx.Services.AddSingleton(_session);
        _ctx.Services.AddSingleton<IFolderClient>(_client);
        _ctx.Services.AddSingleton(_service);
        _ctx.Services.AddSingleton(Player);
        _ctx.Services.AddSingleton(new GameLibrary(_client, _folderPaths, Games, () => TestCatalog.Build().Find("games")!.GameSystems, log: _ => { }));
        _nav = _ctx.Services.GetRequiredService<LauncherNavigation>();
        _fake = _ctx.Services.GetRequiredService<FakeNavigationManager>();
        _fake.NavigateTo(path);
        var layout = _ctx.RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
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

    private static string Focused(IRenderedComponent<MainLayout> layout) =>
        layout.Find(".setting-button.focused").TextContent.Trim();

    private static string[] Rows(IRenderedComponent<MainLayout> layout) =>
        [.. layout.FindAll(".net-list .setting-button > span:first-child").Select(b => b.TextContent.Trim())];

    private static string[] Buttons(IRenderedComponent<MainLayout> layout) =>
        [.. layout.FindAll(".setting-button").Select(b => b.TextContent.Trim())];

    private static async Task Until(IRenderedComponent<MainLayout> layout, Func<bool> done)
    {
        for (var i = 0; i < 300 && !done(); i++)
        {
            await Task.Delay(10);
            layout.Render();
        }

        Assert.True(done());
    }

    // Presses Enter and waits for the page to show the given rows.
    private static async Task Open(IRenderedComponent<MainLayout> layout, params string[] rows)
    {
        await Key(layout, "Enter");
        await Until(layout, () => Rows(layout).SequenceEqual(rows));
    }

    // ---- Settings entry ----

    [Fact]
    public void The_settings_entry_is_not_there_while_Games_is_not_installed()
    {
        var without = Render<Settings>("/settings");
        Assert.DoesNotContain("ROMs folder", without.FindAll(".settings-tile").Select(b => b.TextContent.Trim()));
    }

    [Fact]
    public async Task The_settings_entry_shows_right_before_Box_art_while_Games_is_installed_and_opens()
    {
        Install();
        var layout = Render<Settings>("/settings");
        // ROMs folder, then Games (0.6.24), then Box art (the first tile of page 2 now), in the menu order.
        var menu = _nav.Menu.ToList();
        Assert.Equal(menu.IndexOf(LauncherNavigation.BoxArtMenuId) - 2, menu.IndexOf(LauncherNavigation.RomsFolderMenuId));
        Assert.Equal(menu.IndexOf(LauncherNavigation.BoxArtMenuId) - 1, menu.IndexOf(LauncherNavigation.GameSettingsMenuId));
        Assert.Contains("ROMs folder", layout.FindAll(".settings-tile").Select(b => b.TextContent.Trim()));

        // The grid is four across: Down is the second row (Bluetooth), two Rights more is ROMs folder.
        await Key(layout, "ArrowDown");
        await Key(layout, "ArrowRight");
        await Key(layout, "ArrowRight");

        Assert.Equal("ROMs folder", layout.Find(".settings-tile.focused").TextContent.Trim());
        await Key(layout, "Enter");
        Assert.EndsWith("/settings/roms-folder", _fake.Uri);
        Assert.Equal(LauncherScreen.RomsFolder, _nav.Screen);
    }

    [Fact]
    public void Clicking_the_entry_opens_it_and_the_route_needs_the_pin()
    {
        Install();
        var layout = Render<Settings>("/settings");
        layout.FindAll(".settings-tile").First(b => b.TextContent.Trim() == "ROMs folder").Click();
        Assert.EndsWith("/settings/roms-folder", _fake.Uri);

        var nav = new LauncherNavigation(new PinSession());
        nav.SyncFromPath("/settings/roms-folder");
        Assert.Equal(LauncherScreen.RomsFolder, nav.Screen);
        Assert.Equal("/settings/roms-folder", nav.Path);
        Assert.True(nav.NeedsPin);
        Assert.Equal(LauncherNavigation.RomsFolderMenuId, nav.MenuFocusId);
    }

    // ---- The page and its browser ----

    [Fact]
    public void The_page_shows_not_chosen_yet_and_one_button()
    {
        var layout = Render<SettingsRomsFolder>("/settings/roms-folder", true, Folder("games"));
        Assert.Contains("Pick the folder inside your Games folder that holds your games.", layout.Markup);
        Assert.Contains("Not chosen yet", layout.Markup);
        Assert.Equal(["Choose ROMs folder"], Buttons(layout));
        Assert.Equal("Choose ROMs folder", Focused(layout));
    }

    [Fact]
    public async Task The_page_shows_the_current_choice_as_network_folder_slash_path()
    {
        Dir("shares/games/ROMs");
        new RomsFolderStore(Games).Save(new RomsPick("games", "ROMs"));
        var layout = Render<SettingsRomsFolder>("/settings/roms-folder", true, Folder("games"));
        await Until(layout, () => layout.Markup.Contains("games / ROMs"));
    }

    [Fact]
    public async Task The_browser_lists_only_online_Games_folders_then_only_subfolders_and_Use_this_folder_saves()
    {
        Dir("shares/games/ROMs/nes");
        Dir("shares/games/ROMs/.trash");
        Dir("shares/games/Other");
        File.WriteAllText(Path.Combine(Tmp.FullName, "shares/games/readme.txt"), "x");
        Dir("shares/media/Pictures");
        Dir("shares/off/ROMs");
        var layout = Render<SettingsRomsFolder>("/settings/roms-folder", true,
            Folder("games"), Folder("media", "Movies, shows and music"), Folder("off", state: FolderState.Offline));
        await Open(layout, "games");
        Assert.Contains("Games folders", layout.Markup);

        // The Games folder's top: no "Use this folder", and ROMs exists so no Create.
        await Open(layout, "Other", "ROMs");
        await Key(layout, "ArrowDown");
        await Open(layout, "Use this folder", "nes");

        // Back goes up one level.
        await Key(layout, "Escape");
        await Until(layout, () => Rows(layout).SequenceEqual(["Other", "ROMs"]));

        await Open(layout, "Use this folder", "nes");
        Assert.Equal("Use this folder", Focused(layout));
        await Key(layout, "Enter");
        await Until(layout, () => layout.Markup.Contains("ROMs folder saved."));
        Assert.Contains("games / ROMs", layout.Markup);
        Assert.Equal(new RomsPick("games", "ROMs"), new RomsFolderStore(Games).Load());
        Assert.Equal(["Choose ROMs folder"], Buttons(layout));
    }

    [Fact]
    public async Task Back_from_the_first_level_returns_to_the_page_and_from_there_to_Settings()
    {
        Dir("shares/games");
        var layout = Render<SettingsRomsFolder>("/settings/roms-folder", true, Folder("games"));
        await Open(layout, "games");
        await Key(layout, "Escape");
        await Until(layout, () => Buttons(layout).SequenceEqual(["Choose ROMs folder"]));
        await Key(layout, "Escape");
        Assert.Equal(LauncherScreen.Settings, _nav.Screen);
    }

    [Fact]
    public async Task Create_ROMs_folder_makes_it_opens_it_and_the_next_row_is_Use_this_folder()
    {
        Dir("shares/games/Other");
        var layout = Render<SettingsRomsFolder>("/settings/roms-folder", true, Folder("games"));
        await Open(layout, "games");
        await Open(layout, "Create ROMs folder", "Other");
        Assert.Equal("Create ROMs folder", Focused(layout));
        await Key(layout, "Enter");
        await Until(layout, () => Rows(layout).SequenceEqual(["Use this folder"]));
        Assert.True(Directory.Exists(Path.Combine(Tmp.FullName, "shares/games/ROMs")));
        Assert.Contains("ROMs", layout.Find("h1").TextContent);
        await Key(layout, "Enter");
        await Until(layout, () => layout.Markup.Contains("ROMs folder saved."));
        Assert.Equal(new RomsPick("games", "ROMs"), new RomsFolderStore(Games).Load());
    }

    [Fact]
    public async Task Back_after_Create_shows_the_parent_again_without_Create_and_with_ROMs_focused()
    {
        Dir("shares/games/Other");
        var layout = Render<SettingsRomsFolder>("/settings/roms-folder", true, Folder("games"));
        await Open(layout, "games");
        await Open(layout, "Create ROMs folder", "Other");
        await Key(layout, "Enter");
        await Until(layout, () => Rows(layout).SequenceEqual(["Use this folder"]));
        await Key(layout, "Escape");
        await Until(layout, () => Rows(layout).SequenceEqual(["Other", "ROMs"]));
        Assert.DoesNotContain("Create ROMs folder", layout.Markup);
        Assert.StartsWith("ROMs", Focused(layout));
    }

    [Fact]
    public async Task A_read_only_folder_without_ROMs_says_why_and_offers_no_Create()
    {
        Dir("shares/games/Other");
        var layout = Render<SettingsRomsFolder>("/settings/roms-folder", true, Folder("games", access: FolderAccess.ReadOnly));
        await Open(layout, "games");
        await Open(layout, "Other");
        Assert.Contains(RomsFolderService.ReadOnlyText, layout.Markup);
        Assert.DoesNotContain("Create ROMs folder", layout.Markup);
        Assert.False(Directory.Exists(Path.Combine(Tmp.FullName, "shares/games/ROMs")));
    }

    [Fact]
    public async Task No_Games_folder_says_to_add_one()
    {
        var layout = Render<SettingsRomsFolder>("/settings/roms-folder", true, Folder("media", "Movies, shows and music"));
        await Key(layout, "Enter");
        await Until(layout, () => layout.Markup.Contains(RomsFolderService.NoGamesFolderText));
        Assert.Empty(Rows(layout));
    }

    [Fact]
    public async Task A_folder_that_will_not_open_says_so_and_the_mouse_drives_the_browser()
    {
        Dir("shares/games/ROMs");
        var layout = Render<SettingsRomsFolder>("/settings/roms-folder", true, Folder("games"), Folder("bad"));
        layout.Find(".setting-button").Click();
        await Until(layout, () => Rows(layout).Length == 2);
        Assert.Equal(["games", "bad"], Rows(layout));
        layout.FindAll(".net-list .setting-button")[1].Click();
        await Until(layout, () => layout.Markup.Contains("Couldn't open that folder."));
        layout.FindAll(".net-list .setting-button")[0].Click();
        await Until(layout, () => Rows(layout).SequenceEqual(["ROMs"]));
    }

    // ---- The Games prompt ----

    private async Task<(IRenderedComponent<MainLayout> Layout, GamesViewModel Vm)> GamesPage(bool unlock, params FolderItem[] folders)
    {
        Install();
        var layout = Render<Games>("/games", unlock, folders);
        await Until(layout, () => _nav.Page is GamesViewModel { Scanning: false });
        layout.Render();
        return (layout, (GamesViewModel)_nav.Page!);
    }

    [Fact]
    public async Task With_no_ROMs_folder_the_grid_asks_for_one_with_a_focused_button_that_opens_the_picker_behind_the_pin()
    {
        Dir("shares/games/Other");
        var (layout, vm) = await GamesPage(false, Folder("games"));
        Assert.Equal(LibraryState.ChooseRomsFolder, vm.State);
        Assert.Contains("Choose your ROMs folder", layout.Markup);
        Assert.Contains("Pick the folder inside your Games folder that holds your games.", layout.Markup);
        Assert.Equal("Choose ROMs folder", Focused(layout));

        await Key(layout, "Enter");
        Assert.EndsWith("/settings/roms-folder", _fake.Uri);
        Assert.Equal(LauncherScreen.RomsFolder, _nav.Screen);
        Assert.True(_nav.NeedsPin);
        Assert.Contains("Enter your PIN", layout.Markup);
    }

    [Fact]
    public async Task A_missing_ROMs_folder_says_so_and_the_mouse_opens_the_picker()
    {
        Dir("shares/games/Other");
        new RomsFolderStore(Games).Save(new RomsPick("games", "ROMs"));
        var (layout, vm) = await GamesPage(true, Folder("games"));
        Assert.Equal(LibraryState.RomsFolderMissing, vm.State);
        Assert.Contains("Couldn't find your ROMs folder.", layout.Markup);
        layout.Find(".setting-button").Click();
        Assert.EndsWith("/settings/roms-folder", _fake.Uri);
    }

    [Fact]
    public async Task Local_games_stay_shown_under_the_prompt_and_Down_moves_to_them_Up_comes_back()
    {
        Dir("shares/games/Other");
        Directory.CreateDirectory(Games.LocalGamesDir);
        File.WriteAllText(Path.Combine(Games.LocalGamesDir, "Alpha.smc"), "x");
        var (layout, vm) = await GamesPage(true, Folder("games"));
        Assert.Contains("Choose your ROMs folder", layout.Markup);
        Assert.Single(vm.Games);
        Assert.True(vm.InPrompt);
        Assert.Contains("Alpha", layout.Markup);

        await Key(layout, "ArrowDown");
        Assert.False(vm.InPrompt);
        Assert.True(vm.InBar);
        await Key(layout, "ArrowUp");
        Assert.True(vm.InPrompt);
    }

    [Fact]
    public async Task Back_on_the_prompt_goes_home_like_the_other_Games_states()
    {
        Dir("shares/games/Other");
        var (_, vm) = await GamesPage(true, Folder("games"));
        Assert.False(vm.Handle(NavCommand.Back));
    }
}
