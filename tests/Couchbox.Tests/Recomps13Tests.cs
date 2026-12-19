using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Folders;
using System.Text.Json;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Recomps 1.3: a folder named after the game ("ActRaiser") is matched to the catalog by its game name; RecompLauncher's library uses the catalog id.</summary>
public class Recomps13MatchTests
{
    private const string Cover = "https://recompstore.com/media/pc-ar-recomp-cover-eea9f421.jpg";

    private static List<RecompCatalogEntry> List() =>
    [
        new("ar-recomp", "ActRaiser Recompiled", "someone/actraiser-recomp-src", "ActRaiser", Cover, "snes"),
        new("zelda64recomp", "Zelda 64: Recompiled", "Zelda64Recomp/Zelda64Recomp", "Majora's Mask", "https://recompstore.com/c.jpg", "n64"),
        new("sm64", "SM64", "x/sm64ex", null, null, "n64"),
    ];

    private static RecompGame G(string folder) => new("own-" + RecompsScanner.Normalize(folder), folder, "/x/" + folder, "game", folder);

    [Fact]
    public void A_folder_named_after_the_game_is_matched_through_the_game_name_and_gets_the_catalog_title_id_and_cover()
    {
        Assert.Equal("ar-recomp", RecompsCatalog.Match(G("ActRaiser"), List())?.Id);

        var apps = new AppsPaths { AppsDir = Path.Combine(Path.GetTempPath(), "rc13-" + Guid.NewGuid().ToString("N")) };
        try
        {
            Directory.CreateDirectory(apps.RecompsArtDir);
            File.WriteAllText(Path.Combine(apps.RecompsArtDir, "catalog-index.json"), JsonSerializer.Serialize(List()));
            var known = new RecompsCatalog(apps).Identify(G("ActRaiser"));
            Assert.Equal("ActRaiser Recompiled", known.Title);
            Assert.Equal("ar-recomp", known.CatalogId);
            Assert.Equal(Cover, known.CoverUrl);
            Assert.Equal("snes", known.Origin);
            Assert.Equal("own-actraiser", known.Id);
            Assert.Equal("ar-recomp", known.LibraryId);
        }
        finally
        {
            Directory.Delete(apps.AppsDir, true);
        }
    }

    [Fact]
    public void Id_name_and_repository_names_win_over_a_game_name()
    {
        var list = new List<RecompCatalogEntry>
        {
            new("other", "Other Thing", "a/b", "Foo Bar", null),
            new("foobar", "Foo Bar Recompiled", "a/c", "Something", null),
            new("n1", "Named Thing", "a/d", "NamedThing2", null),
            new("n2", "Different", "a/e", "Named Thing", null),
            new("r1", "Repo One", "a/ReposGame", "Zed", null),
            new("r2", "Repo Two", "a/other", "ReposGame", null),
        };
        Assert.Equal("foobar", RecompsCatalog.Match(G("FooBar"), list)?.Id); // id beats the game name of "other"
        Assert.Equal("n1", RecompsCatalog.Match(G("Named Thing"), list)?.Id); // name beats the game name of n2
        Assert.Equal("r1", RecompsCatalog.Match(G("ReposGame"), list)?.Id); // repository name beats the game name of r2
    }

    [Fact]
    public void A_game_name_is_also_matched_as_a_prefix_from_eight_letters_and_the_longest_wins_and_short_ones_never_do()
    {
        var list = new List<RecompCatalogEntry>
        {
            new("ar", "Act Raiser Remake", "a/ar", "ActRaiser", null),
            new("ar2", "Zzz Other", "a/ar2", "ActRaiser Legends", null),
            new("short", "Shortie Remake", "a/s", "Short", null),
            new("seven", "Seven Remake", "a/7", "Sevenxx", null),
        };
        Assert.Equal("ar", RecompsCatalog.Match(G("ActRaiser (USA) v1.0"), list)?.Id);
        Assert.Equal("ar2", RecompsCatalog.Match(G("ActRaiser Legends Deluxe"), list)?.Id);
        Assert.Null(RecompsCatalog.Match(G("Short Edition"), list)); // game name under 8 letters: no prefix guess
        Assert.Null(RecompsCatalog.Match(G("Sevenxx Edition"), list)); // 7 letters: no prefix guess
        Assert.Equal("seven", RecompsCatalog.Match(G("Sevenxx"), list)?.Id); // but exact still works
    }

    [Fact]
    public void An_entry_with_no_game_name_never_matches_an_empty_game_and_the_old_guards_stay()
    {
        var list = new List<RecompCatalogEntry> { new("x", "Name", "a/b", "", null), new("y", "Name Two", "a/c", null, null) };
        Assert.Null(RecompsCatalog.Match(G("zz"), list));
        Assert.Null(RecompsCatalog.Match(G("ActRaiser"), []));
    }
}

/// <summary>RecompLauncher's library.json is written under the catalog id, and 1.2's own-... entries are cleaned up without touching anything else.</summary>
public class Recomps13RegistryTests : PlayerTestBase
{
    private string Lib(string name = "lib")
    {
        var folder = Path.Combine(Tmp.FullName, name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static JsonElement Read(string folder) => JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "library.json"))).RootElement.Clone();

    private const string Old =
        """{"installed":{"own-actraiser":{"id":"own-actraiser","name":"ActRaiser","tag":"couchbox","path":"/old","exe":"a","played_secs":99},"own-gone":{"id":"own-gone","name":"Gone","tag":"couchbox","path":"/g","exe":"g"},"own-mine":{"id":"own-mine","name":"Mine","tag":"user","path":"/m","exe":"m","played_secs":5},"plain":{"id":"plain","name":"Plain","path":"/p","exe":"p"},"ar-other":{"id":"ar-other","tag":"couchbox","name":"Another","path":"/o","exe":"o"}},"settings":{"ui":{"zoom":2},"library_dir":"/old"}}""";

    [Fact]
    public void RecompLauncher_view_registers_a_matched_game_under_its_catalog_id_and_prunes_stale_Couchbox_entries_only()
    {
        var lib = Lib();
        File.WriteAllText(Path.Combine(lib, "library.json"), Old);
        RecompsRegistry.RegisterLibrary(lib, "/share/Recomps", "/share/Recomps",
        [
            new("ar-recomp", "ActRaiser Recompiled", "/run/own-actraiser", "ActRaiserRecomp", "own-actraiser", "/share/Recomps/ActRaiser"),
            new("own-other", "Other", "/share/Recomps/Other", "o.x86_64", "own-other", "/share/Recomps/Other"),
        ]);
        var root = Read(lib);
        var installed = root.GetProperty("installed");
        Assert.False(installed.TryGetProperty("own-actraiser", out _));
        Assert.False(installed.TryGetProperty("own-gone", out _));
        Assert.False(installed.TryGetProperty("ar-other", out _)); // a Couchbox-tagged entry not in the list any more
        Assert.True(installed.TryGetProperty("own-mine", out var mine)); // the user's own entry stays, even with an own- id
        Assert.Equal(5, mine.GetProperty("played_secs").GetInt32());
        Assert.True(installed.TryGetProperty("plain", out _)); // no tag: stays
        var ar = installed.GetProperty("ar-recomp");
        Assert.Equal("couchbox", ar.GetProperty("tag").GetString());
        Assert.Equal("/run/own-actraiser", ar.GetProperty("path").GetString());
        Assert.Equal("ActRaiserRecomp", ar.GetProperty("exe").GetString());
        Assert.Equal(99, ar.GetProperty("played_secs").GetInt32()); // play time moved over from the old entry
        Assert.True(installed.TryGetProperty("own-other", out _));
        Assert.Equal(2, root.GetProperty("settings").GetProperty("ui").GetProperty("zoom").GetInt32());
        Assert.Equal("/share/Recomps", root.GetProperty("settings").GetProperty("library_dir").GetString());
    }

    [Fact]
    public void An_unmatched_game_keeps_its_own_id_and_a_second_write_changes_nothing_more()
    {
        var lib = Lib("lib2");
        RecompsRegistry.RegisterLibrary(lib, "/r", "/r", [new("own-x", "X", "/r/X", "x", "own-x", "/r/X")]);
        var first = File.ReadAllText(Path.Combine(lib, "library.json"));
        RecompsRegistry.RegisterLibrary(lib, "/r", "/r", [new("own-x", "X", "/r/X", "x", "own-x", "/r/X")]);
        Assert.Equal(first, File.ReadAllText(Path.Combine(lib, "library.json")));
        Assert.True(Read(lib).GetProperty("installed").TryGetProperty("own-x", out _));
    }

    [Fact]
    public void Couchbox_view_registers_one_game_under_the_catalog_id_and_keeps_the_other_Couchbox_games()
    {
        var lib = Lib("lib3");
        File.WriteAllText(Path.Combine(lib, "library.json"), Old);
        RecompsRegistry.Register(lib, "ar-recomp", "ActRaiser Recompiled", "/run/own-actraiser", "ActRaiserRecomp", replaces: "own-actraiser");
        var installed = Read(lib).GetProperty("installed");
        Assert.False(installed.TryGetProperty("own-actraiser", out _));
        Assert.Equal(99, installed.GetProperty("ar-recomp").GetProperty("played_secs").GetInt32());
        // Not in the list being written, but registered by Couchbox earlier: untouched in this view.
        Assert.True(installed.TryGetProperty("own-gone", out _));
        Assert.True(installed.TryGetProperty("ar-other", out _));
        Assert.True(installed.TryGetProperty("own-mine", out _));
        Assert.True(installed.TryGetProperty("plain", out _));
    }

    [Fact]
    public void A_replaced_entry_that_the_user_added_in_RecompLauncher_is_never_removed()
    {
        var lib = Lib("lib4");
        File.WriteAllText(Path.Combine(lib, "library.json"), """{"installed":{"own-actraiser":{"id":"own-actraiser","name":"Mine","tag":"user","path":"/u","exe":"u","played_secs":7}}}""");
        RecompsRegistry.Register(lib, "ar-recomp", "ActRaiser Recompiled", "/run/x", "e", replaces: "own-actraiser");
        var installed = Read(lib).GetProperty("installed");
        Assert.True(installed.TryGetProperty("own-actraiser", out _));
        Assert.False(installed.GetProperty("ar-recomp").TryGetProperty("played_secs", out _));
    }

    [Fact]
    public void Every_entry_that_points_into_the_recomps_folder_and_is_not_staged_is_pruned_whoever_added_it_and_its_play_time_moves_to_the_staged_entry()
    {
        var lib = Lib("lib5");
        File.WriteAllText(Path.Combine(lib, "library.json"),
            """{"installed":{"actraiser":{"id":"actraiser","name":"ActRaiser","path":"/mnt/share/Recomps/ActRaiser","exe":"ActRaiserRecomp","played_secs":321,"launch_args":"-x"},"deep":{"id":"deep","tag":"user","path":"/mnt/share/Recomps/Other/sub","exe":"d"},"sibling":{"id":"sibling","path":"/mnt/share/Recomps2/Z","exe":"z"},"local":{"id":"local","path":"/opt/games/L","exe":"l","played_secs":4}}}""");
        RecompsRegistry.RegisterLibrary(lib, "/mnt/share/Recomps", "/data/run",
            [new("ar-recomp", "ActRaiser Recompiled", "/data/run/own-actraiser", "ActRaiserRecomp", "own-actraiser", "/mnt/share/Recomps/ActRaiser")]);
        var installed = Read(lib).GetProperty("installed");
        Assert.False(installed.TryGetProperty("actraiser", out _));
        Assert.False(installed.TryGetProperty("deep", out _));
        Assert.True(installed.TryGetProperty("sibling", out _)); // another folder whose name merely starts the same
        Assert.True(installed.TryGetProperty("local", out _)); // local and not the recomps folder's
        var ar = installed.GetProperty("ar-recomp");
        Assert.Equal(321, ar.GetProperty("played_secs").GetInt32());
        Assert.Equal("-x", ar.GetProperty("launch_args").GetString());
        Assert.Equal("/data/run/own-actraiser", ar.GetProperty("path").GetString());
        Assert.Equal("/data/run", Read(lib).GetProperty("settings").GetProperty("library_dir").GetString());
        Assert.DoesNotContain("/mnt/share/Recomps/", File.ReadAllText(Path.Combine(lib, "library.json")).Replace("/mnt/share/Recomps2", ""));
    }

    [Fact]
    public void When_both_the_1_2_entry_and_one_RecompLauncher_made_exist_its_settings_and_the_longest_play_time_win()
    {
        var lib = Lib("lib7");
        File.WriteAllText(Path.Combine(lib, "library.json"),
            """{"installed":{"own-actraiser":{"id":"own-actraiser","tag":"couchbox","path":"/data/run/own-actraiser","exe":"a","played_secs":0,"args":""},"actraiser":{"id":"actraiser","path":"/mnt/share/Recomps/ActRaiser","exe":"a","played_secs":321,"args":"--mine"}}}""");
        RecompsRegistry.RegisterLibrary(lib, "/mnt/share/Recomps", "/data/run",
            [new("ar-recomp", "ActRaiser Recompiled", "/data/run/own-actraiser", "a", "own-actraiser", "/mnt/share/Recomps/ActRaiser")]);
        var installed = Read(lib).GetProperty("installed");
        Assert.Single(installed.EnumerateObject());
        Assert.Equal(321, installed.GetProperty("ar-recomp").GetProperty("played_secs").GetInt32());
        Assert.Equal("--mine", installed.GetProperty("ar-recomp").GetProperty("args").GetString());
    }

    [Fact]
    public void An_entry_RecompLauncher_made_under_the_catalog_id_for_the_share_is_pointed_at_the_staged_copy_and_keeps_its_play_time_and_settings()
    {
        var lib = Lib("lib8");
        File.WriteAllText(Path.Combine(lib, "library.json"),
            """{"installed":{"ar-recomp":{"id":"ar-recomp","name":"ActRaiser Recompiled","repo":"x/y","tag":"v1.0.0","path":"/mnt/share/Recomps/ActRaiser","exe":"ActRaiserRecomp","played_secs":321,"args":"--mine"}}}""");
        RecompsRegistry.RegisterLibrary(lib, "/mnt/share/Recomps", "/data/run",
            [new("ar-recomp", "ActRaiser Recompiled", "/data/run/own-actraiser", "ActRaiserRecomp", "own-actraiser", "/mnt/share/Recomps/ActRaiser")]);
        var ar = Read(lib).GetProperty("installed").GetProperty("ar-recomp");
        Assert.Equal("/data/run/own-actraiser", ar.GetProperty("path").GetString());
        Assert.Equal(321, ar.GetProperty("played_secs").GetInt32());
        Assert.Equal("--mine", ar.GetProperty("args").GetString());
        Assert.Equal("x/y", ar.GetProperty("repo").GetString());
    }

    [Fact]
    public void Couchbox_view_drops_a_stale_entry_for_a_program_on_the_share_that_cannot_run_but_keeps_one_that_can()
    {
        var share = Path.Combine(Tmp.FullName, "sh", "Recomps");
        Directory.CreateDirectory(Path.Combine(share, "A"));
        Directory.CreateDirectory(Path.Combine(share, "B"));
        File.WriteAllText(Path.Combine(share, "A", "a"), "x");
        File.SetUnixFileMode(Path.Combine(share, "A", "a"), (UnixFileMode)0b110_110_100);
        File.WriteAllText(Path.Combine(share, "B", "b"), "x");
        File.SetUnixFileMode(Path.Combine(share, "B", "b"), (UnixFileMode)0b111_101_101);
        var lib = Lib("lib6");
        File.WriteAllText(Path.Combine(lib, "library.json"),
            "{\"installed\":{\"a\":{\"id\":\"a\",\"path\":\"" + Path.Combine(share, "A") + "\",\"exe\":\"a\"},\"b\":{\"id\":\"b\",\"path\":\"" + Path.Combine(share, "B") + "\",\"exe\":\"b\"}}}");
        RecompsRegistry.Register(lib, "ar-recomp", "AR", "/run/own-ar", "e", "own-ar", Path.Combine(share, "C"));
        var installed = Read(lib).GetProperty("installed");
        Assert.False(installed.TryGetProperty("a", out _));
        Assert.True(installed.TryGetProperty("b", out _));
    }

    [Fact]
    public void RecompLauncher_is_told_the_staged_folder_is_the_library_when_any_game_runs_from_a_copy_else_the_recomps_folder()
    {
        RecompsRegistry.Registration Staged = new("a", "A", "/d/run/own-a", "a", null, "/s/A");
        RecompsRegistry.Registration InPlace = new("b", "B", "/s/B", "b", null, "/s/B");
        Assert.Equal("/d/run", RecompsRegistry.LibraryDirFor("/s", "/d/run", [Staged, InPlace]));
        Assert.Equal("/s", RecompsRegistry.LibraryDirFor("/s", "/d/run", [InPlace]));
        Assert.Equal("/s", RecompsRegistry.LibraryDirFor("/s", "/d/run", []));
        Assert.Equal("/s", RecompsRegistry.LibraryDirFor("/s", "/d/run2", [new("c", "C", "/d/run2x/c", "c")]));
    }

    // ---- the engines ----

    private const string Cover = "https://recompstore.com/media/pc-ar-recomp-cover-eea9f421.jpg";

    private void InstallProgram()
    {
        var run = Apps.EmulatorDir(RecompsEngine.EmulatorId);
        Directory.CreateDirectory(run);
        File.WriteAllText(Path.Combine(run, "AppRun"), "#!/bin/sh\n");
    }

    private void SeedCatalog()
    {
        Directory.CreateDirectory(Apps.RecompsArtDir);
        File.WriteAllText(Path.Combine(Apps.RecompsArtDir, "catalog-index.json"),
            JsonSerializer.Serialize(new List<RecompCatalogEntry> { new("ar-recomp", "ActRaiser Recompiled", "x/ar", "ActRaiser", Cover, "snes") }));
    }

    private string SeedOldLibrary()
    {
        var lib = Path.Combine(Apps.RecompsDataDir, "data", RecompsEngine.LibraryDirName);
        Directory.CreateDirectory(lib);
        File.WriteAllText(Path.Combine(lib, "library.json"), Old);
        return lib;
    }

    private GameLaunchRequest Request(GameEntry e) => new(e, Games, Apps, null, false, false, false, null, new Dictionary<string, string>(), false, Log.Add);

    [Fact]
    public async Task The_Couchbox_view_starts_the_game_by_its_catalog_id_keeps_the_own_run_folder_and_saves_and_the_watchdog_follows_the_catalog_id()
    {
        InstallProgram();
        SeedCatalog();
        var lib = SeedOldLibrary();
        var share = Path.Combine(Tmp.FullName, "share", "Recomps");
        var dir = RecompsKit.Recomp(share, "ActRaiser", "ActRaiserRecomp");
        foreach (var f in Directory.GetFiles(dir)) { File.SetUnixFileMode(f, (UnixFileMode)0b110_110_100); }
        // 1.2 left a run copy with a save under own-actraiser.
        var run = Path.Combine(Apps.RecompsDataDir, "run", "own-actraiser");
        Directory.CreateDirectory(Path.Combine(run, "saves"));
        File.WriteAllText(Path.Combine(run, "saves", "slot1.sav"), "kept");

        var game = new RecompsCatalog(Apps).Identify(RecompsScanner.Scan(share).Single());
        Assert.Equal("ar-recomp", game.CatalogId);
        var command = new RecompsEngine(Apps).Prepare(Request(game.ToEntry()));
        Assert.NotNull(command);
        Assert.Equal(["--bigpicture", "--play", "ar-recomp"], command!.Args);
        Assert.Equal("kept", File.ReadAllText(Path.Combine(run, "saves", "slot1.sav")));
        Assert.True(File.GetUnixFileMode(Path.Combine(run, "ActRaiserRecomp")).HasFlag(UnixFileMode.UserExecute));
        Assert.False(Directory.Exists(Path.Combine(Apps.RecompsDataDir, "run", "ar-recomp")));

        var installed = Read(lib).GetProperty("installed");
        Assert.Equal(run, installed.GetProperty("ar-recomp").GetProperty("path").GetString());
        Assert.False(installed.TryGetProperty("own-actraiser", out _));
        Assert.True(installed.TryGetProperty("own-gone", out _));
        Assert.True(installed.TryGetProperty("own-mine", out _));
        Assert.IsType<RecompsWatchdog>(command.Watchdog);
        Assert.Equal(RecompsWatchdog.MarkerFor(lib, "ar-recomp"), RecompsWatchdog.MarkerFor(lib, game.LibraryId));
    }

    [Fact]
    public async Task The_RecompLauncher_view_registers_the_matched_game_under_the_catalog_id_stages_it_in_the_old_run_folder_and_leaves_no_own_duplicate()
    {
        InstallProgram();
        SeedCatalog();
        var lib = SeedOldLibrary();
        var folders = new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") };
        var root = Path.Combine(folders.SharesDir, "games", "Recomps");
        var dir = RecompsKit.Recomp(root, "ActRaiser", "ActRaiserRecomp");
        foreach (var f in Directory.GetFiles(dir)) { File.SetUnixFileMode(f, (UnixFileMode)0b110_110_100); }
        new RecompsFolderStore(Apps).Save(new RomsPick("games", "Recomps"));
        var service = new RecompsFolderService(new MockFolderClient(RecompsKit.GamesFolder()), folders, new RecompsFolderStore(Apps), Apps);
        var library = new RecompsLibrary(service, new RecompsCatalog(Apps));
        await library.ScanAsync();

        Assert.NotNull(new RecompsBigPictureEngine(library).Prepare(Request(RecompsBigPictureEngine.EntryFor(root))));
        var run = Path.Combine(Apps.RecompsDataDir, "run", "own-actraiser");
        var installed = Read(lib).GetProperty("installed");
        Assert.Equal(run, installed.GetProperty("ar-recomp").GetProperty("path").GetString());
        Assert.Equal("ActRaiser Recompiled", installed.GetProperty("ar-recomp").GetProperty("name").GetString());
        Assert.Equal(99, installed.GetProperty("ar-recomp").GetProperty("played_secs").GetInt32());
        Assert.False(installed.TryGetProperty("own-actraiser", out _));
        Assert.False(installed.TryGetProperty("own-gone", out _)); // pruned: Couchbox-tagged and no longer there
        Assert.True(installed.TryGetProperty("own-mine", out _)); // the user's
        Assert.True(File.GetUnixFileMode(Path.Combine(run, "ActRaiserRecomp")).HasFlag(UnixFileMode.UserExecute));
    }
}
