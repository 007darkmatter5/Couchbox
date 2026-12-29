using Couchbox.Apps.Steam;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Focus;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Fake Steam trees on disk: libraryfolders.vdf, appmanifest_*.acf, game folders and librarycache pictures.</summary>
public abstract class SteamTreeBase : IDisposable
{
    protected readonly DirectoryInfo Tmp = Directory.CreateTempSubdirectory("couchbox-steamtiles-");

    protected SteamTreeBase()
    {
        Apps = new AppsPaths { AppsDir = Path.Combine(Tmp.FullName, "apps") };
        Library = Path.Combine(Tmp.FullName, "mnt-steam-library");
        Directory.CreateDirectory(Path.Combine(Library, "steamapps", "common"));
        Directory.CreateDirectory(Path.Combine(SteamApp.SteamRoot(Apps), "config"));
        Prefs = new SteamPrefs(Apps);
    }

    protected AppsPaths Apps { get; }

    protected string Library { get; }

    internal SteamPrefs Prefs { get; }

    public virtual void Dispose() => Tmp.Delete(true);

    protected static string Acf(string appId, string name, long flags, string? installDir = null) =>
        "\"AppState\"\n{\n\t\"appid\"\t\t\"" + appId + "\"\n\t\"Universe\"\t\t\"1\"\n\t\"name\"\t\t\"" + name + "\"\n\t\"StateFlags\"\t\t\"" + flags + "\"\n\t\"installdir\"\t\t\""
        + (installDir ?? name) + "\"\n\t\"SizeOnDisk\"\t\t\"123456\"\n}\n";

    /// <summary>Writes a manifest (and by default the game's folder with a tiny stub binary) into a library folder.</summary>
    protected static void Game(string library, string appId, string name, long flags = 4, bool folder = true, string? installDir = null)
    {
        var steamApps = Path.Combine(library, "steamapps");
        Directory.CreateDirectory(steamApps);
        File.WriteAllText(Path.Combine(steamApps, $"appmanifest_{appId}.acf"), Acf(appId, name, flags, installDir));
        if (folder)
        {
            var dir = Path.Combine(steamApps, "common", installDir ?? name);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "run.sh"), "#!/bin/sh\nexit 0\n");
        }
    }

    protected void Art(string appId, string layout = "hash")
    {
        var cache = SteamLibrary.LibraryCacheDir(Apps);
        var path = layout switch
        {
            "hash" => Path.Combine(cache, appId, "0123456789abcdef0123456789abcdef01234567", "library_600x900.jpg"),
            "flat" => Path.Combine(cache, appId, "library_600x900.jpg"),
            _ => Path.Combine(cache, appId + "_library_600x900.jpg"),
        };
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4]);
    }

    protected void ListLibraries(params string[] extra)
    {
        var text = "\"libraryfolders\"\n{\n";
        var all = new[] { SteamApp.SteamRoot(Apps), Library }.Concat(extra).ToList();
        for (var i = 0; i < all.Count; i++)
        {
            text += $"\t\"{i}\"\n\t{{\n\t\t\"path\"\t\t\"{all[i]}\"\n\t\t\"label\"\t\t\"\"\n\t}}\n";
        }

        File.WriteAllText(SteamApp.LibraryFoldersFile(Apps), text + "}\n");
    }

    protected IReadOnlyList<SteamGame> Scan() => SteamLibrary.Scan(Apps, Library);
}

public class SteamLibraryTests : SteamTreeBase
{
    [Fact]
    public void A_fully_installed_game_is_found_with_its_name_and_library()
    {
        Game(Library, "620", "Portal 2");
        var game = Assert.Single(Scan());
        Assert.Equal("620", game.AppId);
        Assert.Equal("Portal 2", game.Name);
        Assert.Equal(Library, game.Library);
    }

    [Theory]
    [InlineData(1026L)]       // update started, never finished installing
    [InlineData(1048578L)]    // downloading, update required
    [InlineData(2L)]          // update required only
    [InlineData(1L)]          // uninstalled
    [InlineData(0L)]
    public void A_partly_downloaded_or_uninstalled_game_gets_no_tile(long flags)
    {
        Game(Library, "620", "Portal 2", flags);
        Assert.Empty(Scan());
    }

    [Theory]
    [InlineData(6L)]          // installed, update queued
    [InlineData(1048580L)]    // installed and updating right now
    [InlineData(1052676L)]
    public void An_installed_game_that_is_updating_keeps_its_tile(long flags)
    {
        Game(Library, "620", "Portal 2", flags);
        Assert.Single(Scan());
    }

    [Fact]
    public void A_manifest_whose_game_folder_is_already_gone_is_an_uninstall_in_progress()
    {
        Game(Library, "620", "Portal 2", folder: false);
        Assert.Empty(Scan());
    }

    [Fact]
    public void Proton_the_runtimes_redistributables_soundtracks_tools_and_servers_get_no_tile_but_demos_do()
    {
        Game(Library, "1493710", "Proton Experimental");
        Game(Library, "2805730", "Proton 9.0");
        Game(Library, "1628350", "Steam Linux Runtime 3.0 (sniper)");
        Game(Library, "1070560", "Steam Linux Runtime 1.0 (scout)");
        Game(Library, "228980", "Steamworks Common Redistributables");
        Game(Library, "1400000", "Some Game Soundtrack");
        Game(Library, "1400001", "Some Game - Dedicated Server");
        Game(Library, "1400002", "Some Game SDK");
        Game(Library, "1400003", "Steam Controller Configs");
        Game(Library, "1400004", "Half-Life Demo");
        Game(Library, "620", "Portal 2");
        Assert.Equal(["Half-Life Demo", "Portal 2"], Scan().Select(g => g.Name));
    }

    [Fact]
    public void Games_in_every_library_folder_are_found_once_even_when_two_folders_list_the_same_game()
    {
        var second = Path.Combine(Tmp.FullName, "second-drive");
        Game(Library, "620", "Portal 2");
        Game(second, "440", "Team Fortress 2");
        Game(Path.Combine(Tmp.FullName, "second-drive"), "620", "Portal 2");
        Game(SteamApp.SteamRoot(Apps), "730", "Counter-Strike 2");
        ListLibraries(second);
        Assert.Equal(["Counter-Strike 2", "Portal 2", "Team Fortress 2"], Scan().Select(g => g.Name));
    }

    [Fact]
    public void The_couchbox_library_is_scanned_even_when_libraryfolders_does_not_list_it_yet()
    {
        Game(Library, "620", "Portal 2");
        Assert.Single(Scan());
        File.WriteAllText(SteamApp.LibraryFoldersFile(Apps), "garbage {{{");
        Assert.Single(Scan());
    }

    [Fact]
    public void A_listed_folder_that_is_missing_is_skipped()
    {
        Game(Library, "620", "Portal 2");
        ListLibraries(Path.Combine(Tmp.FullName, "unplugged-drive"));
        Assert.Single(Scan());
    }

    [Fact]
    public void Junk_manifests_are_skipped_and_the_others_still_count()
    {
        var steamApps = Path.Combine(Library, "steamapps");
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_1.acf"), "not vdf");
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_2.acf"), new string('x', 70_000));
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_3.acf"), Acf("999", "Mismatched id", 4));
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_x.acf"), Acf("../etc", "Bad id", 4));
        Game(Library, "620", "Portal 2");
        Assert.Equal("620", Assert.Single(Scan()).AppId);
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("flat")]
    [InlineData("old")]
    public void Steams_own_library_cover_is_used_from_either_cache_layout(string layout)
    {
        Game(Library, "620", "Portal 2");
        Art("620", layout);
        var game = Assert.Single(Scan());
        Assert.NotNull(game.ArtFile);
        Assert.EndsWith("library_600x900.jpg", game.ArtFile);
    }

    [Fact]
    public void A_game_without_a_cover_has_no_art_and_nothing_else_is_used_in_its_place()
    {
        Game(Library, "620", "Portal 2");
        var cache = SteamLibrary.LibraryCacheDir(Apps);
        Directory.CreateDirectory(Path.Combine(cache, "620"));
        File.WriteAllBytes(Path.Combine(cache, "620", "header.jpg"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(cache, "620", "library_hero.jpg"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(cache, "620", "library_600x900.jpg"), []);
        Assert.Null(Assert.Single(Scan()).ArtFile);
    }

    [Fact]
    public void Art_lookups_refuse_ids_that_are_not_plain_numbers()
    {
        var cache = SteamLibrary.LibraryCacheDir(Apps);
        Directory.CreateDirectory(cache);
        Assert.Null(SteamLibrary.FindArt(cache, "../620"));
        Assert.Null(SteamLibrary.FindArt(cache, ""));
        Assert.Null(SteamLibrary.FindArt(cache, "62 0"));
    }
}

public class SteamGameTilesProviderTests : SteamTreeBase
{
    private SteamGameTiles NewTiles() => new(Apps, Prefs, libraryDir: Library, watch: false);

    [Fact]
    public void Each_installed_game_is_a_removable_tile_with_its_cover_and_a_plain_titled_tile_without_one()
    {
        Game(Library, "620", "Portal 2");
        Game(Library, "440", "Team Fortress 2");
        Art("620");
        using var tiles = NewTiles();
        var list = tiles.Tiles();
        Assert.Equal(["Portal 2", "Team Fortress 2"], list.Select(t => t.Name));
        Assert.All(list, t => Assert.True(t.Removable));
        Assert.All(list, t => Assert.Equal("steam", t.AppId));
        Assert.All(list, t => Assert.True(t.IsValid()));
        Assert.StartsWith("/steam/art/620?v=", list[0].ArtUrl);
        Assert.Null(list[1].ArtUrl);
        Assert.Equal("steam-game-620", list[0].Id);
    }

    [Fact]
    public void Removing_a_tile_hides_only_the_tile_the_game_stays_installed_and_it_survives_a_restart()
    {
        Game(Library, "620", "Portal 2");
        Game(Library, "440", "Team Fortress 2");
        using (var tiles = NewTiles())
        {
            var changed = 0;
            tiles.Changed += () => changed++;
            tiles.Remove("steam-game-620");
            Assert.Equal(["Team Fortress 2"], tiles.Tiles().Select(t => t.Name));
            Assert.Equal(1, changed);
            Assert.Equal(2, tiles.AllGames().Count);
            Assert.True(Directory.Exists(Path.Combine(Library, "steamapps", "common", "Portal 2")));
            Assert.True(File.Exists(Path.Combine(Library, "steamapps", "appmanifest_620.acf")));
        }

        using var again = new SteamGameTiles(Apps, new SteamPrefs(Apps), libraryDir: Library, watch: false);
        Assert.Equal(["Team Fortress 2"], again.Tiles().Select(t => t.Name));
        Assert.False(again.IsShown("620"));
    }

    [Fact]
    public void A_removed_tile_comes_back_with_Show_on_Home()
    {
        Game(Library, "620", "Portal 2");
        using var tiles = NewTiles();
        tiles.Remove("steam-game-620");
        Assert.Empty(tiles.Tiles());
        tiles.SetShown("620", true);
        Assert.Equal(["Portal 2"], tiles.Tiles().Select(t => t.Name));
        Assert.True(tiles.IsShown("620"));
    }

    [Fact]
    public void Uninstalling_a_game_in_Steam_removes_its_tile_by_itself()
    {
        Game(Library, "620", "Portal 2");
        Game(Library, "440", "Team Fortress 2");
        using var tiles = NewTiles();
        Assert.Equal(2, tiles.Tiles().Count);
        var changed = 0;
        tiles.Changed += () => changed++;
        File.Delete(Path.Combine(Library, "steamapps", "appmanifest_620.acf"));
        tiles.RefreshNow();
        Assert.Equal(["Team Fortress 2"], tiles.Tiles().Select(t => t.Name));
        Assert.Equal(1, changed);
        tiles.RefreshNow();
        Assert.Equal(1, changed);
    }

    [Fact]
    public void A_game_that_finishes_installing_gets_its_tile_and_one_that_is_still_downloading_does_not()
    {
        using var tiles = NewTiles();
        Game(Library, "620", "Portal 2", 1048578);
        tiles.RefreshNow();
        Assert.Empty(tiles.Tiles());
        Game(Library, "620", "Portal 2", 4);
        tiles.RefreshNow();
        Assert.Single(tiles.Tiles());
    }

    [Fact]
    public void A_game_installed_later_goes_last_even_when_its_name_sorts_first_and_the_order_survives_a_restart()
    {
        Game(Library, "620", "Portal 2");
        Game(Library, "730", "Counter-Strike 2");
        using (var tiles = NewTiles())
        {
            Assert.Equal(["Counter-Strike 2", "Portal 2"], tiles.Tiles().Select(t => t.Name));
            Game(Library, "777", "Alpha Game");
            tiles.RefreshNow();
            Assert.Equal(["Counter-Strike 2", "Portal 2", "Alpha Game"], tiles.Tiles().Select(t => t.Name));
            Assert.Equal(["Alpha Game", "Counter-Strike 2", "Portal 2"], tiles.AllGames().Select(g => g.Name));
        }

        using var again = new SteamGameTiles(Apps, new SteamPrefs(Apps), libraryDir: Library, watch: false);
        Assert.Equal(["Counter-Strike 2", "Portal 2", "Alpha Game"], again.Tiles().Select(t => t.Name));
        Assert.Equal(["730", "620", "777"], new SteamPrefs(Apps).GameOrder);
    }

    [Fact]
    public void A_game_uninstalled_and_installed_again_goes_last_and_saving_the_order_does_not_announce_a_change()
    {
        Game(Library, "620", "Portal 2");
        Game(Library, "730", "Counter-Strike 2");
        var announced = 0;
        Prefs.Changed += () => announced++;
        using var tiles = NewTiles();
        Assert.Equal(["Counter-Strike 2", "Portal 2"], tiles.Tiles().Select(t => t.Name));
        Assert.Equal(0, announced);
        File.Delete(Path.Combine(Library, "steamapps", "appmanifest_730.acf"));
        tiles.RefreshNow();
        Assert.Equal(["Portal 2"], tiles.Tiles().Select(t => t.Name));
        Game(Library, "730", "Counter-Strike 2");
        tiles.RefreshNow();
        Assert.Equal(["Portal 2", "Counter-Strike 2"], tiles.Tiles().Select(t => t.Name));
    }

    [Fact]
    public void A_removed_game_that_is_uninstalled_and_installed_again_stays_off_Home_until_shown()
    {
        Game(Library, "620", "Portal 2");
        using var tiles = NewTiles();
        tiles.Remove("steam-game-620");
        File.Delete(Path.Combine(Library, "steamapps", "appmanifest_620.acf"));
        tiles.RefreshNow();
        Game(Library, "620", "Portal 2");
        tiles.RefreshNow();
        Assert.Empty(tiles.Tiles());
        Assert.Single(tiles.AllGames());
    }

    [Fact]
    public void Pressing_a_tile_is_remembered_for_the_page_once_and_an_old_press_is_forgotten()
    {
        Game(Library, "620", "Portal 2");
        using var tiles = NewTiles();
        Assert.Null(tiles.TakePressedGame());
        tiles.Opened("steam-game-620");
        Assert.Equal("620", tiles.TakePressedGame()?.AppId);
        Assert.Equal("steam-game-620", tiles.TileToHighlight);
        Assert.Null(tiles.TakePressedGame());
        Assert.Null(tiles.TileToHighlight);
        tiles.Opened("steam-game-999");
        Assert.Null(tiles.TakePressedGame());
    }

    [Fact]
    public void A_tile_id_must_be_a_steam_game_id()
    {
        Assert.Equal("620", SteamGameTiles.AppIdOf("steam-game-620"));
        Assert.Null(SteamGameTiles.AppIdOf("steam-game-"));
        Assert.Null(SteamGameTiles.AppIdOf("steam-game-6;20"));
        Assert.Null(SteamGameTiles.AppIdOf("plex"));
        Assert.Null(SteamGameTiles.AppIdOf(null));
    }

    [Fact]
    public async Task The_folder_watcher_notices_a_new_manifest()
    {
        using var tiles = new SteamGameTiles(Apps, Prefs, libraryDir: Library, watch: true);
        Assert.Empty(tiles.Tiles());
        var changed = new TaskCompletionSource();
        tiles.Changed += () => changed.TrySetResult();
        Game(Library, "620", "Portal 2");
        var done = await Task.WhenAny(changed.Task, Task.Delay(8000));
        Assert.Same(changed.Task, done);
        Assert.Single(tiles.Tiles());
    }
}

public class SteamPrefsTests : SteamTreeBase
{
    [Fact]
    public void Keeping_Steam_running_is_off_by_default_and_the_choice_is_saved()
    {
        Assert.False(Prefs.KeepRunning);
        var changed = 0;
        Prefs.Changed += () => changed++;
        Prefs.SetKeepRunning(true);
        Assert.True(new SteamPrefs(Apps).KeepRunning);
        Prefs.SetKeepRunning(false);
        Assert.False(new SteamPrefs(Apps).KeepRunning);
        Assert.Equal(2, changed);
    }

    [Fact]
    public void Hidden_games_are_kept_without_repeats_and_junk_in_the_file_means_the_defaults()
    {
        Prefs.SetHidden("620", true);
        Prefs.SetHidden("620", true);
        Prefs.SetHidden("440", true);
        Prefs.SetHidden("440", false);
        Assert.Equal(["620"], new SteamPrefs(Apps).HiddenGames);
        File.WriteAllText(Prefs.File, "{ not json");
        Assert.False(Prefs.KeepRunning);
        Assert.Empty(Prefs.HiddenGames);
        File.WriteAllText(Prefs.File, "{\"keepRunning\":true,\"hiddenGames\":[\"12\",\"../x\",5,\"abc\"]}");
        Assert.True(Prefs.KeepRunning);
        Assert.Equal(["12"], Prefs.HiddenGames);
    }
}

public class SteamGameHomeNavigationTests
{
    private static readonly LauncherNavigation.PieceAppInfo SteamPiece = new("steam", "Steam", "/steam");

    private static LauncherNavigation.PieceAppInfo Weather => new("weather", "Weather", "/weather");

    private static LauncherNavigation NewNav(List<AppHomeTile> tiles, List<string> opened, List<string> removed, List<string>? saved = null)
    {
        var nav = new LauncherNavigation
        {
            PieceAppsSource = () => [Weather, SteamPiece],
            AppTilesSource = () => tiles,
            AppTileOpened = opened.Add,
            AppTileRemoved = id =>
            {
                removed.Add(id);
                tiles.RemoveAll(t => t.Id == id);
            },
            HomeOrderSource = () => saved ?? [],
            HomeOrderSink = order => saved?.Clear(),
        };
        nav.RefreshPieceApps();
        return nav;
    }

    private static AppHomeTile Tile(string appId, string name) => new("steam-game-" + appId, name, "steam", null, true);

    [Fact]
    public void Game_tiles_go_at_the_end_of_Home_after_everything_else()
    {
        var nav = NewNav([Tile("620", "Portal 2"), Tile("440", "Team Fortress 2")], [], []);
        Assert.Equal(["store", "weather", "steam", "settings", "steam-game-620", "steam-game-440"], nav.Tiles);
    }

    [Fact]
    public void Pressing_a_game_tile_tells_the_app_which_tile_and_opens_Steams_screen()
    {
        var opened = new List<string>();
        var nav = NewNav([Tile("620", "Portal 2")], opened, []);
        nav.FocusTile(4);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.PieceApp, nav.Screen);
        Assert.Equal("steam", nav.PieceAppId);
        Assert.Equal("/steam", nav.Path);
        Assert.Equal(["steam-game-620"], opened);
    }

    [Fact]
    public void Menu_on_a_game_tile_asks_to_remove_it_from_Home_and_Keep_is_the_first_choice()
    {
        var removed = new List<string>();
        var nav = NewNav([Tile("620", "Portal 2")], [], removed);
        nav.FocusTile(4);
        nav.Apply(NavCommand.OpenSettings);
        Assert.Equal("steam-game-620", nav.RemovePromptId);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        nav.Apply(NavCommand.Select);
        Assert.Null(nav.RemovePromptId);
        Assert.Empty(removed);
        Assert.Contains("steam-game-620", nav.Tiles);
    }

    [Fact]
    public void Choosing_Remove_takes_the_tile_off_Home_without_any_PIN_and_the_highlight_stays_in_range()
    {
        var removed = new List<string>();
        var nav = NewNav([Tile("620", "Portal 2")], [], removed);
        nav.FocusTile(4);
        nav.Apply(NavCommand.OpenSettings);
        nav.Apply(NavCommand.Left);
        Assert.Equal(0, nav.RemovePromptIndex);
        nav.Apply(NavCommand.Select);
        Assert.Equal(["steam-game-620"], removed);
        Assert.DoesNotContain("steam-game-620", nav.Tiles);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.False(nav.NeedsPin);
        Assert.InRange(nav.Index, 0, nav.Tiles.Count - 1);
    }

    [Fact]
    public void Back_and_Home_close_the_question_and_leave_the_tile()
    {
        var removed = new List<string>();
        var nav = NewNav([Tile("620", "Portal 2")], [], removed);
        nav.FocusTile(4);
        nav.Apply(NavCommand.OpenSettings);
        nav.Apply(NavCommand.Back);
        Assert.Null(nav.RemovePromptId);
        nav.Apply(NavCommand.OpenSettings);
        nav.Apply(NavCommand.Home);
        Assert.Null(nav.RemovePromptId);
        Assert.Empty(removed);
    }

    [Fact]
    public void The_Menu_key_on_any_other_tile_still_opens_Settings()
    {
        var nav = NewNav([Tile("620", "Portal 2")], [], []);
        nav.FocusTile(0);
        nav.Apply(NavCommand.OpenSettings);
        Assert.Null(nav.RemovePromptId);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
    }

    [Fact]
    public void Menu_while_moving_tiles_also_offers_Remove_for_a_game_tile()
    {
        var nav = NewNav([Tile("620", "Portal 2")], [], []);
        nav.FocusTile(4);
        nav.BeginReorder();
        Assert.True(nav.Reordering);
        nav.Apply(NavCommand.OpenSettings);
        Assert.False(nav.Reordering);
        Assert.Equal("steam-game-620", nav.RemovePromptId);
    }

    [Fact]
    public void A_game_tile_can_be_moved_like_any_tile_and_the_order_is_saved()
    {
        var saved = new List<string>();
        List<string>? sink = null;
        var tiles = new List<AppHomeTile> { Tile("620", "Portal 2") };
        var nav = new LauncherNavigation { PieceAppsSource = () => [SteamPiece], AppTilesSource = () => tiles, HomeOrderSource = () => saved, HomeOrderSink = o => sink = o.ToList() };
        nav.RefreshPieceApps();
        Assert.Equal(["store", "steam", "settings", "steam-game-620"], nav.Tiles);
        nav.FocusTile(3);
        nav.BeginReorder();
        nav.Apply(NavCommand.Left);
        nav.Apply(NavCommand.Back);
        Assert.Equal(["store", "steam", "steam-game-620", "settings"], sink);
        saved.AddRange(sink!);
        nav.RefreshPieceApps();
        Assert.Equal(["store", "steam", "steam-game-620", "settings"], nav.Tiles);
    }

    [Fact]
    public void A_new_game_lands_at_the_end_even_when_the_person_has_reordered_Home()
    {
        var tiles = new List<AppHomeTile> { Tile("620", "Portal 2") };
        var saved = new List<string> { "settings", "store", "weather", "steam", "steam-game-620" };
        var nav = NewNav(tiles, [], [], saved);
        tiles.Add(Tile("440", "Team Fortress 2"));
        nav.RefreshPieceApps();
        Assert.Equal(["settings", "store", "weather", "steam", "steam-game-620", "steam-game-440"], nav.Tiles);
    }

    [Fact]
    public void A_tile_with_a_bad_id_or_from_an_app_that_is_not_installed_is_ignored()
    {
        var nav = new LauncherNavigation
        {
            PieceAppsSource = () => [Weather],
            AppTilesSource = () => [Tile("620", "Portal 2"), new("Bad Id!", "x", "weather", null, true)],
        };
        nav.RefreshPieceApps();
        Assert.Equal(["store", "weather", "settings"], nav.Tiles);
    }

    [Fact]
    public void Coming_back_from_the_game_highlights_the_game_tile()
    {
        var nav = NewNav([Tile("620", "Portal 2"), Tile("440", "Team Fortress 2")], [], []);
        nav.FocusTile(5);
        nav.Apply(NavCommand.Select);
        nav.PieceAppClosed("steam", null, "steam-game-440");
        Assert.Equal("steam-game-440", nav.FocusId);
    }
}
