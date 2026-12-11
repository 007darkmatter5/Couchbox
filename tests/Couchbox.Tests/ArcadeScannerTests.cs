using System.IO.Compression;
using System.Text;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Small synthetic arcade zips: real set NAMES from the shipped MAME 2010 list, fake chip files. Never real ROM data.</summary>
internal static class ArcadeKit
{
    public static readonly GameSystem Arcade = new("arcade", "Arcade", [], "mame2010_libretro.so");

    public static readonly IReadOnlyList<GameSystem> Systems = TestCatalog.Build().Find("games")!.GameSystems;

    public static ArcadeScan Scan => new(Arcade);

    public static string Zip(string path, params (string Name, byte[] Data)[] files)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, data) in files)
        {
            using var s = zip.CreateEntry(name).Open();
            s.Write(data);
        }

        return path;
    }

    /// <summary>A zip of fake chip dumps named like a set, in the folder.</summary>
    public static string Set(string folder, string name) =>
        Zip(Path.Combine(folder, name + ".zip"), (name + ".u1", [1, 2, 3, 4]), ("epr-0001.bin", [5, 6, 7, 8, 9]));

    /// <summary>A saved web page with a set's name, like the xmen.zip in a real library: not a zip at all.</summary>
    public static string WebPage(string folder, string name)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name + ".zip");
        File.WriteAllText(path, "<html><body>Just a moment...</body></html>");
        return path;
    }

    /// <summary>A zip holding only a readme and a picture.</summary>
    public static string JunkZip(string folder, string name) =>
        Zip(Path.Combine(folder, name + ".zip"), ("readme.txt", Encoding.ASCII.GetBytes("hi")), ("cover.png", [1, 2, 3]));
}

public class ArcadeScannerTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("couchbox-arcade-");

    public void Dispose() => _root.Delete(true);

    private string Dir(string rel)
    {
        var path = Path.Combine(_root.FullName, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(path);
        return path;
    }

    private Task<ScanResult> ScanAsync(ScanLimits? limits = null) =>
        GameScanner.ScanAsync(_root.FullName, ArcadeKit.Systems, limits, default, ArcadeKit.Scan);

    private static string[] Titles(ScanResult r) => GameScanner.Sort(r.Games).Select(g => g.Title).ToArray();

    // ---- which folders ----

    [Theory]
    [InlineData("Arcade")]
    [InlineData("arcade")]
    [InlineData("ARCADE")]
    [InlineData("mame")]
    [InlineData("MAME")]
    [InlineData("mame2010")]
    [InlineData("Mame2010")]
    [InlineData("games/Arcade")]
    [InlineData("a/b/mame")]
    [InlineData("a/b/c/mame2010")]
    public async Task A_zip_in_an_arcade_folder_at_any_depth_is_an_arcade_game(string folder)
    {
        ArcadeKit.Set(Dir(folder), "altbeast");
        var result = await ScanAsync();
        var game = Assert.Single(result.Games);
        Assert.Equal("Altered Beast", game.Title);
        Assert.Equal("arcade", game.SystemId);
        Assert.Equal("Arcade", game.SystemName);
        Assert.Equal("mame2010_libretro.so", game.Core);
        Assert.Equal(Path.Combine(_root.FullName, folder.Replace('/', Path.DirectorySeparatorChar), "altbeast.zip"), game.Path);
        Assert.Equal("Altered Beast (set 8, 8751 317-0078)", game.ArtName);
        Assert.False(game.IsArchived);
        Assert.Empty(result.HiddenArcade!);
    }

    [Fact]
    public async Task A_folder_inside_an_arcade_folder_is_arcade_too_but_not_one_beside_it()
    {
        ArcadeKit.Set(Dir("mame/Capcom"), "altbeast");
        ArcadeKit.Set(Dir("mamefiles"), "goldnaxe");
        ArcadeKit.Set(Dir("arcade-extras"), "avsp");
        var result = await ScanAsync();
        Assert.Equal(["Altered Beast"], Titles(result));
    }

    [Fact]
    public async Task Zips_outside_an_arcade_folder_behave_exactly_as_today()
    {
        ArcadeKit.Set(_root.FullName, "altbeast");
        ArcadeKit.Set(Dir("roms"), "goldnaxe");
        ArcadeKit.Set(Dir("snes"), "avsp");
        var result = await ScanAsync();
        Assert.Empty(result.Games);
        Assert.Equal(3, result.SkippedNoGame);
        Assert.Empty(result.HiddenArcade!);
    }

    [Fact]
    public async Task Without_the_arcade_option_an_arcade_folder_is_like_any_other()
    {
        ArcadeKit.Set(Dir("mame"), "altbeast");
        var result = await GameScanner.ScanAsync(_root.FullName, ArcadeKit.Systems);
        Assert.Empty(result.Games);
        Assert.Equal(1, result.SkippedNoGame);
        Assert.Empty(result.HiddenArcade!);
    }

    [Fact]
    public async Task Plain_cartridge_files_in_an_arcade_folder_are_still_cartridge_games()
    {
        File.WriteAllText(Path.Combine(Dir("mame"), "Contra.nes"), "x");
        var result = await ScanAsync();
        var game = Assert.Single(result.Games);
        Assert.Equal(("Contra", "nes"), (game.Title, game.SystemId));
    }

    [Fact]
    public async Task A_zip_with_one_cartridge_game_inside_an_arcade_folder_is_that_game_as_today()
    {
        ArcadeKit.Zip(Path.Combine(Dir("Arcade"), "Zelda (USA).zip"), ("Zelda (USA).sfc", [1, 2, 3, 4]));
        var result = await ScanAsync();
        var game = Assert.Single(result.Games);
        Assert.Equal(("Zelda", "snes", "Zelda (USA).sfc"), (game.Title, game.SystemId, game.InnerName));
        Assert.Equal("snes9x_libretro.so", game.Core);
        Assert.True(game.IsArchived);
        Assert.Empty(result.HiddenArcade!);
    }

    [Fact]
    public async Task A_zip_with_several_cartridge_games_inside_is_skipped_and_counted_as_ever()
    {
        ArcadeKit.Zip(Path.Combine(Dir("Arcade"), "pack.zip"), ("a.nes", [1, 2]), ("b.sfc", [3, 4]));
        var result = await ScanAsync();
        Assert.Empty(result.Games);
        Assert.Equal(1, result.SkippedSeveral);
        Assert.Empty(result.HiddenArcade!);
    }

    // ---- the rules tidy-up uses ----

    [Fact]
    public async Task A_clone_with_its_parent_in_the_same_folder_is_a_game_and_without_it_is_hidden_with_the_parent_named()
    {
        var folder = Dir("mame");
        ArcadeKit.Set(folder, "tmnt");
        ArcadeKit.Set(folder, "tmntua");
        ArcadeKit.Set(folder, "aliensu");
        var result = await ScanAsync();
        Assert.Equal(["Teenage Mutant Ninja Turtles", "Teenage Mutant Ninja Turtles"], Titles(result));
        var hidden = Assert.Single(result.HiddenArcade!);
        Assert.Equal(Path.Combine(folder, "aliensu.zip"), hidden.Path);
        Assert.Equal(Reasons.NeedsParent, hidden.ReasonCode);
        Assert.Equal(Reasons.NeedsParentText("aliens.zip"), hidden.Reason);
        Assert.Equal("Needs aliens.zip, which isn't in your library", hidden.Reason);
    }

    [Fact]
    public async Task A_parent_in_another_folder_does_not_count_and_neither_does_a_7z_parent()
    {
        ArcadeKit.Set(Dir("mame"), "tmntua");
        ArcadeKit.Set(Dir("Arcade"), "tmnt");
        ArcadeKit.Set(Dir("mame2010"), "aliensu");
        File.WriteAllBytes(Path.Combine(Dir("mame2010"), "aliens.7z"), SevenZipWriter.Store("aliens.rom", [1, 2, 3, 4]));
        var result = await ScanAsync();
        Assert.Equal(["Teenage Mutant Ninja Turtles"], Titles(result));
        var reasons = result.HiddenArcade!.ToDictionary(h => Path.GetFileName(h.Path), h => h.Reason);
        Assert.Equal(Reasons.NeedsParentText("tmnt.zip"), reasons["tmntua.zip"]);
        Assert.Equal(Reasons.NeedsParentText("aliens.zip"), reasons["aliensu.zip"]);
        Assert.Equal(Reasons.NotPlayableText, reasons["aliens.7z"]);
    }

    [Fact]
    public async Task A_bios_zip_is_a_support_file_not_a_tile_and_not_listed_and_a_clone_needs_it_beside_it()
    {
        var folder = Dir("Arcade");
        ArcadeKit.Set(folder, "neogeo");
        ArcadeKit.Set(folder, "mslug");
        ArcadeKit.Set(folder, "kof98");
        ArcadeKit.Set(folder, "awbios");
        var result = await ScanAsync();
        Assert.Equal(["Metal Slug - Super Vehicle-001", "The King of Fighters '98 - The Slugfest / King of Fighters '98 - dream match never ends"], Titles(result));
        Assert.Empty(result.HiddenArcade!);

        File.Delete(Path.Combine(folder, "neogeo.zip"));
        var without = await ScanAsync();
        Assert.Empty(without.Games);
        Assert.All(without.HiddenArcade!, h => Assert.Equal(Reasons.NeedsParentText("neogeo.zip"), h.Reason));
        Assert.Equal(["kof98.zip", "mslug.zip"], without.HiddenArcade!.Select(h => Path.GetFileName(h.Path)).Order().ToArray());
    }

    [Fact]
    public async Task A_chain_needs_every_link_and_names_what_is_really_missing()
    {
        // 2020bba needs 2020bb, which needs neogeo (a BIOS).
        var folder = Dir("mame");
        ArcadeKit.Set(folder, "2020bba");
        ArcadeKit.Set(folder, "2020bb");
        var missing = await ScanAsync();
        Assert.Empty(missing.Games);
        Assert.All(missing.HiddenArcade!, h => Assert.Equal(Reasons.NeedsParentText("neogeo.zip"), h.Reason));
        Assert.Equal(2, missing.HiddenArcade!.Count);

        ArcadeKit.Set(folder, "neogeo");
        var complete = await ScanAsync();
        Assert.Equal(2, complete.Games.Count);
        Assert.Empty(complete.HiddenArcade!);

        // Take the middle link away: the clone names the one that is missing.
        File.Delete(Path.Combine(folder, "2020bb.zip"));
        var gap = await ScanAsync();
        var clone = Assert.Single(gap.HiddenArcade!);
        Assert.Equal(Reasons.NeedsParentText("2020bb.zip"), clone.Reason);
    }

    [Fact]
    public async Task A_parent_that_is_itself_unreadable_counts_as_missing()
    {
        var folder = Dir("mame");
        ArcadeKit.WebPage(folder, "tmnt");
        ArcadeKit.Set(folder, "tmntua");
        var result = await ScanAsync();
        Assert.Empty(result.Games);
        var reasons = result.HiddenArcade!.ToDictionary(h => Path.GetFileName(h.Path), h => h.Reason);
        Assert.Equal(Reasons.NotAGameFileText, reasons["tmnt.zip"]);
        Assert.Equal(Reasons.NeedsParentText("tmnt.zip"), reasons["tmntua.zip"]);
    }

    [Fact]
    public async Task A_saved_web_page_an_unknown_set_and_a_7z_are_hidden_with_the_tidy_up_sentences()
    {
        var folder = Dir("mame");
        ArcadeKit.WebPage(folder, "xmen");
        ArcadeKit.JunkZip(folder, "pacman");
        ArcadeKit.Set(folder, "mslug6");   // Atomiswave: not in the MAME 2010 list
        ArcadeKit.Set(folder, "dungdrag"); // pinball: not in the list
        File.WriteAllBytes(Path.Combine(folder, "altbeast.7z"), SevenZipWriter.Store("altbeast.rom", [1, 2, 3, 4]));
        var result = await ScanAsync();
        Assert.Empty(result.Games);
        var reasons = result.HiddenArcade!.ToDictionary(h => Path.GetFileName(h.Path), h => (h.ReasonCode, h.Reason));
        Assert.Equal((Reasons.NotAGameFile, "Not a game file"), reasons["xmen.zip"]);
        Assert.Equal((Reasons.NotAGameFile, "Not a game file"), reasons["pacman.zip"]);
        Assert.Equal((Reasons.NotPlayable, "Not a game Couchbox can play"), reasons["mslug6.zip"]);
        Assert.Equal((Reasons.NotPlayable, "Not a game Couchbox can play"), reasons["dungdrag.zip"]);
        Assert.Equal((Reasons.NotPlayable, "Not a game Couchbox can play"), reasons["altbeast.7z"]);
        Assert.Equal(5, reasons.Count);
    }

    [Fact]
    public async Task The_scanner_and_tidy_up_decide_what_a_file_is_the_same_way()
    {
        var folder = Dir("mame");
        var files = new[]
        {
            ArcadeKit.Set(folder, "altbeast"),
            ArcadeKit.Set(folder, "neogeo"),
            ArcadeKit.Set(folder, "mslug6"),
            ArcadeKit.WebPage(folder, "xmen"),
            ArcadeKit.JunkZip(folder, "junk"),
            ArcadeKit.Zip(Path.Combine(folder, "cart.zip"), ("cart.nes", [1, 2])),
            ArcadeKit.Zip(Path.Combine(folder, "two.zip"), ("a.nes", [1, 2]), ("b.sfc", [1, 2])),
            Path.Combine(folder, "set.7z"),
        };
        File.WriteAllBytes(files[^1], SevenZipWriter.Store("altbeast.rom", [1, 2, 3, 4]));
        var root = new TidyRoot("r", "R", _root.FullName, true);
        foreach (var file in files)
        {
            var tidy = TidyWalker.Classify(root, new TidyWalker.Found(file, Path.GetFileName(file), new FileInfo(file).Length), ArcadeKit.Systems);
            var shared = TidyWalker.ClassifyToc(GameArchives.ReadToc(file, ArcadeKit.Systems), Path.GetFileNameWithoutExtension(file), file.EndsWith(".7z"), ArcadeKit.Systems);
            Assert.Equal(tidy.Kind, shared.Kind);
            Assert.Equal(tidy.Arcade, shared.Set);
            Assert.Equal(tidy.System?.Id, shared.System?.Id);
        }
    }

    // ---- what is shown ----

    [Fact]
    public async Task Names_are_the_mame_description_without_its_parts_and_the_list_is_sorted()
    {
        var folder = Dir("mame");
        ArcadeKit.Set(folder, "tmnt2");
        ArcadeKit.Set(folder, "goldnaxe");
        ArcadeKit.Set(folder, "altbeast");
        ArcadeKit.Set(folder, "avsp");
        ArcadeKit.Set(folder, "ddsom");
        var result = await ScanAsync();
        Assert.Equal(
            [
                "Alien vs. Predator",
                "Altered Beast",
                "Dungeons & Dragons: Shadow over Mystara",
                "Golden Axe",
                "Teenage Mutant Ninja Turtles - Turtles in Time",
            ],
            Titles(result));
    }

    [Theory]
    [InlineData("Altered Beast (set 8, 8751 317-0078)", "Altered Beast")]
    [InlineData("Teenage Mutant Ninja Turtles - Turtles in Time (4 Players ver UAA)", "Teenage Mutant Ninja Turtles - Turtles in Time")]
    [InlineData("Some Game [bootleg] (set 2)   Deluxe", "Some Game Deluxe")]
    [InlineData("(only tags)", "fallback")]
    public void Friendly_names_drop_every_bracket_part_and_fall_back_to_the_set_name(string description, string expected)
    {
        Assert.Equal(expected, ArcadeFolders.FriendlyName(new ArcadeSet("fallback", false, null, description)));
    }

    [Fact]
    public async Task What_is_in_Needs_attention_and_Import_is_not_looked_at_again()
    {
        ArcadeKit.Set(Dir("mame"), "altbeast");
        ArcadeKit.Set(Dir("Needs attention/mame"), "aliensu");
        ArcadeKit.WebPage(Dir("Needs attention"), "xmen");
        ArcadeKit.Set(Dir("Import/Arcade"), "goldnaxe");
        ArcadeKit.Set(Dir("Import"), "mslug6");
        var result = await ScanAsync();
        Assert.Equal(["Altered Beast"], Titles(result));
        Assert.Empty(result.HiddenArcade!);
    }

    [Fact]
    public async Task Hidden_only_mode_finds_the_unplayable_zips_and_collects_no_games()
    {
        ArcadeKit.Set(Dir("mame"), "altbeast");
        ArcadeKit.Set(Dir("mame"), "aliensu");
        File.WriteAllText(Path.Combine(Dir("snes"), "Zelda.sfc"), "x");
        ArcadeKit.Set(Dir("roms"), "mslug6");
        var result = await GameScanner.ScanAsync(_root.FullName, ArcadeKit.Systems, null, default, new ArcadeScan(ArcadeKit.Arcade, HiddenOnly: true));
        Assert.Empty(result.Games);
        Assert.Equal(["aliensu.zip"], result.HiddenArcade!.Select(h => Path.GetFileName(h.Path)).ToArray());
    }

    [Fact]
    public async Task Only_the_arcade_folders_are_read_for_hidden_zips_and_nothing_is_written()
    {
        ArcadeKit.WebPage(Dir("mame"), "xmen");
        var before = Directory.EnumerateFileSystemEntries(_root.FullName, "*", SearchOption.AllDirectories).Order().ToArray();
        var bytes = File.ReadAllBytes(Path.Combine(_root.FullName, "mame", "xmen.zip"));
        await ScanAsync();
        Assert.Equal(before, Directory.EnumerateFileSystemEntries(_root.FullName, "*", SearchOption.AllDirectories).Order().ToArray());
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(_root.FullName, "mame", "xmen.zip")));
    }
}

/// <summary>Arcade never becomes a cartridge system: the extension rules and the tidy-up plans are what they were.</summary>
public class ArcadeIsNotACartridgeSystemTests : TidyTestBase
{
    private static readonly GameSystem Arcade = ArcadeKit.Arcade;

    [Theory]
    [InlineData("altbeast.zip")]
    [InlineData("altbeast.7z")]
    [InlineData("Altered Beast.arcade")]
    [InlineData("game.mame")]
    public void System_for_never_returns_arcade_even_when_the_arcade_system_is_in_the_list(string file)
    {
        Assert.Null(GameTitles.SystemFor(file, Systems));
        Assert.Null(GameTitles.SystemFor(file, [.. Systems, Arcade]));
        Assert.Equal("nes", GameTitles.SystemFor("a.nes", [.. Systems, Arcade])!.Id);
        Assert.Empty(Arcade.Extensions);
        Assert.DoesNotContain(Systems, s => s.Id == "arcade");
    }

    [Fact]
    public void The_games_apps_systems_list_keeps_its_shape_when_the_list_names_arcade()
    {
        var games = TestCatalog.BuildWithArcade().Find("games")!;
        Assert.Equal(["nes", "snes"], games.GameSystems.Select(s => s.Id));
        Assert.Equal("arcade", games.ArcadeSystem!.Id);
        Assert.Equal("mame2010_libretro.so", games.ArcadeSystem.Core);
    }

    protected override GameSystem? ArcadeForTests => Arcade;

    private static string Rows(TidyPreview p) =>
        string.Join("\n", p.Groups.Select(g => g.Id + ":" + string.Join(";", g.Rows.Select(r => $"{r.From}>{r.To}|{r.Reason}"))));

    [Fact]
    public async Task Tidy_up_plans_are_the_same_whether_or_not_the_list_has_arcade()
    {
        Put("Contra.nes", Rom("nes", BoxBoy));
        Zip("loose/altbeast.zip", ("a.bin", [1, 2, 3]));
        Zip("loose/tmntua.zip", ("a.bin", [1, 2, 3]));
        PutText("loose/xmen.zip", "<html>");
        Zip("mame/aliensu.zip", ("a.bin", [1, 2, 3]));
        var withArcade = Rows(await PreviewAsync());

        // The same folders, with a service that does not know about arcade (as before 0.6.34).
        var legacy = new GameTidyService(RootList, Games, Apps, () => Systems, Gate, () => GameRunning, "test", Logged.Add, null);
        var plain = Rows(await legacy.BuildPreviewAsync(TidyPreviewKind.Tidy));
        Assert.Equal(plain, withArcade);
    }
}
