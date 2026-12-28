using Couchbox.Launcher.Apps;
using System.Text.Json;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Recomps 1.4: both flat (&lt;game&gt;/) and nested (&lt;system&gt;/&lt;game&gt;/) folder layouts.</summary>
public class Recomps14SystemFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rc14-" + Guid.NewGuid().ToString("N"));

    public Recomps14SystemFolderTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, true);

    private string Elf(string relative)
    {
        var path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = new byte[128];
        bytes[0] = 0x7F; bytes[1] = (byte)'E'; bytes[2] = (byte)'L'; bytes[3] = (byte)'F';
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static string ChipOf(RecompGame g) => g.Group;

    [Fact]
    public void A_single_nested_game_in_a_known_system_folder_is_a_game_under_that_system()
    {
        Elf("snes/ActRaiser/actraiser");
        var game = Assert.Single(RecompsScanner.Scan(_root));
        Assert.Equal("ActRaiser", game.Title);
        Assert.Equal("ActRaiser", game.FolderName);
        Assert.Equal(Path.Combine(_root, "snes", "ActRaiser"), game.Folder);
        Assert.Equal("actraiser", game.ProgramRelative);
        Assert.Equal("own-actraiser", game.Id);
        Assert.Equal("snes", game.Group);
    }

    [Fact]
    public void Several_nested_games_share_one_system_folder()
    {
        Elf("snes/ActRaiser/actraiser");
        Elf("snes/HomebrewTest/homebrew");
        var games = RecompsScanner.Scan(_root);
        Assert.Equal(["ActRaiser", "HomebrewTest"], games.Select(g => g.Title));
        Assert.All(games, g => Assert.Equal("snes", g.Group));
    }

    [Fact]
    public void A_nested_game_with_its_program_one_folder_down_is_found()
    {
        Elf("snes/ActRaiser/bin/actraiser");
        var game = Assert.Single(RecompsScanner.Scan(_root));
        Assert.Equal("ActRaiser", game.FolderName);
        Assert.Equal("bin/actraiser", game.ProgramRelative);
    }

    [Fact]
    public void A_nested_game_can_be_named_by_its_recomplauncher_json()
    {
        Elf("snes/ActRaiser/launch/start-me");
        Elf("snes/ActRaiser/actraiser");
        File.WriteAllText(Path.Combine(_root, "snes", "ActRaiser", "recomplauncher.json"), """{"start":{"program":["launch/start-me"]}}""");
        Assert.Equal("launch/start-me", Assert.Single(RecompsScanner.Scan(_root)).ProgramRelative);
    }

    [Fact]
    public void A_lone_AppImage_in_a_system_folder_is_a_game_under_that_system()
    {
        Elf("n64/Game.AppImage");
        var game = Assert.Single(RecompsScanner.Scan(_root));
        Assert.Equal("Game", game.Title);
        Assert.Equal("Game.AppImage", game.ProgramRelative);
        Assert.Equal(Path.Combine(_root, "n64"), game.Folder);
        Assert.Equal("n64", game.Group);
    }

    [Fact]
    public void Flat_games_keep_their_1_3_ids_next_to_nested_games()
    {
        Elf("FlatGame/flatgame");
        Elf("FlatBin/bin/flatbin");
        Elf("snes/ActRaiser/actraiser");
        var games = RecompsScanner.Scan(_root).ToDictionary(g => g.FolderName);
        Assert.Equal("own-flatgame", games["FlatGame"].Id);
        Assert.Equal("own-flatbin", games["FlatBin"].Id);
        Assert.Equal("bin/flatbin", games["FlatBin"].ProgramRelative);
        Assert.Equal("FlatBin", games["FlatBin"].Title);
        Assert.Equal("other", games["FlatGame"].Group);
        Assert.Null(games["FlatGame"].Origin);
        Assert.Equal("snes", games["ActRaiser"].Group);
    }

    [Fact]
    public void A_flat_game_never_loses_its_id_to_a_nested_game_of_the_same_name()
    {
        Elf("n64/Same/same");
        Elf("Same/same");
        var games = RecompsScanner.Scan(_root);
        Assert.Equal(2, games.Count);
        Assert.Equal("own-same", games.Single(g => g.Origin is null).Id);
        Assert.StartsWith("own-same-", games.Single(g => g.Origin is not null).Id);
    }

    [Fact]
    public void The_same_game_folder_name_in_two_systems_gets_two_distinct_ids()
    {
        Elf("n64/Shared/shared");
        Elf("snes/Shared/shared");
        var games = RecompsScanner.Scan(_root);
        Assert.Equal(2, games.Count);
        Assert.Equal(2, games.Select(g => g.Id).Distinct().Count());
        Assert.Equal(["n64", "snes"], games.Select(g => g.Group).Order());
        // Stable between scans.
        Assert.Equal(games.Select(g => g.Id), RecompsScanner.Scan(_root).Select(g => g.Id));
    }

    [Fact]
    public void An_unknown_folder_with_two_game_folders_is_a_container_but_one_is_a_flat_game()
    {
        Elf("Collection/GameOne/one");
        Elf("Collection/GameTwo/two");
        Elf("SomeGame/bin/somegame");
        Elf("Solo/Inner/inner");
        var games = RecompsScanner.Scan(_root).ToDictionary(g => g.FolderName);
        Assert.Equal(["GameOne", "GameTwo", "Solo", "SomeGame"], games.Keys.Order());
        Assert.Equal(Path.Combine(_root, "Collection", "GameOne"), games["GameOne"].Folder);
        Assert.Null(games["GameOne"].Origin);
        Assert.Equal("own-somegame", games["SomeGame"].Id);
        Assert.Equal("Inner/inner", games["Solo"].ProgramRelative); // 1.3: one subfolder down is still the one game
    }

    [Fact]
    public void Runtime_folders_do_not_make_a_container()
    {
        Elf("Game/bin/game");
        Elf("Game/lib/helper");
        Elf("Game/data/tool");
        var game = Assert.Single(RecompsScanner.Scan(_root));
        Assert.Equal("Game", game.FolderName);
    }

    [Fact]
    public void System_names_are_matched_without_regard_to_case_and_map_to_one_chip()
    {
        Assert.Equal("snes", RecompsScanner.SystemKey("SNES"));
        Assert.Equal("snes", RecompsScanner.SystemKey("sfc"));
        Assert.Equal("ps1", RecompsScanner.SystemKey("PSX"));
        Assert.Equal("gc", RecompsScanner.SystemKey("GameCube"));
        Assert.Equal("x360", RecompsScanner.SystemKey("xbox360"));
        Assert.Null(RecompsScanner.SystemKey("Zelda"));
        Elf("SNES/ActRaiser/actraiser");
        Elf("psx/Game/game");
        Assert.Equal(["ps1", "snes"], RecompsScanner.Scan(_root).Select(g => g.Group).Order());
    }

    [Fact]
    public void Hidden_and_link_folders_inside_a_system_folder_are_skipped()
    {
        Elf("snes/.hidden/x");
        Elf("snes/Real/real");
        Assert.Equal("Real", Assert.Single(RecompsScanner.Scan(_root)).FolderName);
    }

    [Fact]
    public void Nested_games_have_their_own_folder_pictures_but_a_lone_AppImage_has_none()
    {
        Elf("snes/ActRaiser/actraiser");
        File.WriteAllBytes(Path.Combine(_root, "snes", "ActRaiser", "cover.png"), new byte[10]);
        Elf("n64/Lone.AppImage");
        File.WriteAllBytes(Path.Combine(_root, "n64", "cover.png"), new byte[10]);
        var apps = new AppsPaths { AppsDir = Path.Combine(_root, "apps") };
        var catalog = new RecompsCatalog(apps);
        var games = RecompsScanner.Scan(_root).ToDictionary(g => g.FolderName);
        Assert.Equal(Path.Combine(_root, "snes", "ActRaiser", "cover.png"), catalog.LocalArt(games["ActRaiser"]));
        Assert.Null(catalog.LocalArt(games["Lone"]));
    }

    [Fact]
    public void The_run_copy_and_library_registration_work_for_a_nested_game()
    {
        var program = Elf("snes/ActRaiser/bin/actraiser");
        var game = Assert.Single(RecompsScanner.Scan(_root));
        var copy = Path.Combine(_root, "run", game.Id);
        var copied = RecompsRunCopy.Prepare(game.Folder, game.Program, copy);
        Assert.Equal(Path.Combine(copy, "bin", "actraiser"), copied);
        Assert.True(File.Exists(copied));
        var data = Path.Combine(_root, "data");
        RecompsRegistry.Register(data, game.LibraryId, game.Title, copy, "bin/actraiser", replaces: game.Id, source: game.Folder);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(data, "library.json")));
        Assert.Contains("ActRaiser", doc.RootElement.ToString());
        Assert.True(File.Exists(program));
    }
}

public class Recomps14CatalogTests : IDisposable
{
    private readonly AppsPaths _apps = new() { AppsDir = Path.Combine(Path.GetTempPath(), "rc14c-" + Guid.NewGuid().ToString("N")) };

    public void Dispose()
    {
        if (Directory.Exists(_apps.AppsDir))
        {
            Directory.Delete(_apps.AppsDir, true);
        }
    }

    private RecompsCatalog Catalog(params RecompCatalogEntry[] entries)
    {
        Directory.CreateDirectory(_apps.RecompsArtDir);
        File.WriteAllText(Path.Combine(_apps.RecompsArtDir, "catalog-index.json"), JsonSerializer.Serialize(entries));
        return new RecompsCatalog(_apps);
    }

    private static RecompGame Nested(string name, string? origin) => new("own-" + name.ToLowerInvariant(), name, "/r/snes/" + name, "g", name, Origin: origin);

    [Fact]
    public void A_catalog_game_without_an_origin_keeps_its_system_folder_chip()
    {
        var known = Catalog(new RecompCatalogEntry("ar-recomp", "ActRaiser Recompiled", "x/ar", "ActRaiser", null, null)).Identify(Nested("ActRaiser", "snes"));
        Assert.Equal("ActRaiser Recompiled", known.Title);
        Assert.Equal("ar-recomp", known.CatalogId);
        Assert.Equal("snes", known.Group);
    }

    [Fact]
    public void A_catalog_origin_wins_and_a_game_outside_the_catalog_keeps_its_system()
    {
        var catalog = Catalog(new RecompCatalogEntry("ar-recomp", "ActRaiser Recompiled", "x/ar", "ActRaiser", null, "SNES"));
        Assert.Equal("snes", catalog.Identify(Nested("ActRaiser", "n64")).Group);
        var unknown = catalog.Identify(Nested("MySnesHomebrew", "snes"));
        Assert.Equal("MySnesHomebrew", unknown.Title);
        Assert.Equal("snes", unknown.Group);
        Assert.Equal("other", catalog.Identify(Nested("Whatever", null)).Group);
    }

    [Fact]
    public void Chip_names_are_clean_and_one_per_console()
    {
        string[] origins = ["SNES", "snes", "sfc", "psx", "ps1", "PS1", "GameCube", "gc", "gb", "gbc", "N64"];
        var groups = origins.Select(o => Nested("G", o).Group).Distinct().Select(RecompsViewModel.GroupName).ToList();
        Assert.Equal(["SNES", "PlayStation", "GameCube", "Game Boy", "Nintendo 64"], groups);
        Assert.Equal("SNES", RecompsViewModel.GroupName("snes"));
        Assert.Equal("Other", RecompsViewModel.GroupName("other"));
    }
}
