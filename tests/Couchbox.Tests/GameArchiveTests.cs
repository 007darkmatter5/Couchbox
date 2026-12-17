using System.IO.Compression;
using System.Text;
using Couchbox.Launcher.Apps;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Games kept in a .zip or .7z. The fake ROMs are generated filler bytes, never real games.</summary>
public class GameArchiveTests : IDisposable
{
    private static readonly IReadOnlyList<GameSystem> Systems = TestCatalog.Build().Find("games")!.GameSystems;
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-arch-");

    public void Dispose() => _dir.Delete(true);

    /// <summary>The same bytes the 7z fixtures were made from (see Fixtures/Archives/README.txt).</summary>
    private static byte[] Filler(int seed) => Enumerable.Range(0, 512).Select(i => (byte)((i * seed + 7) % 251)).ToArray();

    private static string Crc(byte[] data) => GameArtFiles.Crc32Hex(new MemoryStream(data));

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Archives", name);

    private string MakeZip(string name, params (string Entry, byte[] Data)[] files)
    {
        var path = Path.Combine(_dir.FullName, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, data) in files)
        {
            using var s = zip.CreateEntry(entry).Open();
            s.Write(data);
        }

        return path;
    }

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir.FullName, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static ArchiveGame IsGame(ArchiveLook look)
    {
        Assert.Null(look.Skip);
        return Assert.IsType<ArchiveGame>(look.Game);
    }

    // ---- zip -------------------------------------------------------------------------

    [Fact]
    public void A_zip_with_one_nes_game_is_that_game_with_size_and_crc_from_the_header()
    {
        var rom = Filler(3);
        var game = IsGame(GameArchives.Look(MakeZip("Test Game.zip", ("Test Game.nes", rom)), Systems));
        Assert.Equal("nes", game.System.Id);
        Assert.Equal("Test Game.nes", game.InnerName);
        Assert.Equal(512, game.InnerSize);
        Assert.Equal(Crc(rom), game.InnerCrc);
    }

    [Fact]
    public void A_zip_with_one_snes_smc_game_is_a_snes_game()
    {
        var game = IsGame(GameArchives.Look(MakeZip("a.zip", ("Other.SMC", Filler(5))), Systems));
        Assert.Equal("snes", game.System.Id);
    }

    [Fact]
    public void A_game_in_a_folder_inside_the_zip_counts_and_keeps_its_folder()
    {
        var game = IsGame(GameArchives.Look(MakeZip("a.zip", ("Game/", []), ("Game/Game.nes", Filler(3))), Systems));
        Assert.Equal("Game/Game.nes", game.InnerName);
    }

    [Fact]
    public void Other_files_beside_the_game_are_allowed()
    {
        var look = GameArchives.Look(MakeZip("a.zip", ("readme.txt", Encoding.ASCII.GetBytes("hi")), ("Game.nes", Filler(3)), ("Game.nfo", Filler(4)), ("cover.png", Filler(9))), Systems);
        Assert.Equal("Game.nes", IsGame(look).InnerName);
    }

    [Fact]
    public void Two_games_in_a_zip_are_several_games()
    {
        var look = GameArchives.Look(MakeZip("a.zip", ("One.nes", Filler(3)), ("Two.sfc", Filler(5))), Systems);
        Assert.Equal(ArchiveSkip.SeveralGames, look.Skip);
        Assert.Null(look.Game);
    }

    [Fact]
    public void Chip_dumps_only_is_no_game()
    {
        var look = GameArchives.Look(MakeZip("arcade.zip", ("rom1.bin", Filler(3)), ("rom2.bin", Filler(5)), ("pal.bin", Filler(7))), Systems);
        Assert.Equal(ArchiveSkip.NoGame, look.Skip);
    }

    [Fact]
    public void A_saved_web_page_is_no_game()
    {
        var look = GameArchives.Look(MakeZip("page.zip", ("readme.html", Encoding.ASCII.GetBytes("<html></html>"))), Systems);
        Assert.Equal(ArchiveSkip.NoGame, look.Skip);
    }

    [Fact]
    public void Html_renamed_zip_is_unreadable()
    {
        var path = Write("fake.zip", Encoding.ASCII.GetBytes("<!DOCTYPE html><html><body>Not a zip</body></html>"));
        Assert.Equal(ArchiveSkip.Unreadable, GameArchives.Look(path, Systems).Skip);
    }

    [Fact]
    public void A_truncated_zip_is_unreadable()
    {
        var path = MakeZip("a.zip", ("Game.nes", Filler(3)));
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(ArchiveSkip.Unreadable, GameArchives.Look(Write("cut.zip", bytes[..(bytes.Length / 2)]), Systems).Skip);
    }

    [Fact]
    public void An_empty_zip_is_unreadable()
    {
        Assert.Equal(ArchiveSkip.Unreadable, GameArchives.Look(MakeZip("empty.zip"), Systems).Skip);
        Assert.Equal(ArchiveSkip.Unreadable, GameArchives.Look(Write("zero.zip", []), Systems).Skip);
    }

    [Fact]
    public void A_zip_with_too_many_entries_is_unreadable()
    {
        var files = Enumerable.Range(0, GameArchives.MaxEntries + 1).Select(i => ($"f{i}.txt", new byte[] { 1 })).Append(("Game.nes", Filler(3))).ToArray();
        Assert.Equal(ArchiveSkip.Unreadable, GameArchives.Look(MakeZip("big.zip", files), Systems).Skip);
    }

    [Fact]
    public void A_missing_file_is_unreadable_and_does_not_throw()
    {
        Assert.Equal(ArchiveSkip.Unreadable, GameArchives.Look(Path.Combine(_dir.FullName, "nope.zip"), Systems).Skip);
    }

    [Fact]
    public void Upper_case_extensions_work()
    {
        Assert.True(GameArchives.IsArchive("X.ZIP"));
        Assert.True(GameArchives.IsArchive("x.7Z"));
        Assert.False(GameArchives.IsArchive("x.rar"));
        var path = MakeZip("Loud.ZIP", ("Game.nes", Filler(3)));
        Assert.Equal("Game.nes", IsGame(GameArchives.Look(path, Systems)).InnerName);
    }

    // ---- 7z --------------------------------------------------------------------------

    [Fact]
    public void A_non_solid_7z_with_one_game_gives_size_and_crc()
    {
        var game = IsGame(GameArchives.Look(Fixture("one-game.7z"), Systems));
        Assert.Equal("nes", game.System.Id);
        Assert.Equal("Test Game.nes", game.InnerName);
        Assert.Equal(512, game.InnerSize);
        Assert.Equal(Crc(Filler(3)), game.InnerCrc);
    }

    [Fact]
    public void A_solid_7z_with_a_readme_beside_the_game_is_the_game()
    {
        var game = IsGame(GameArchives.Look(Fixture("solid-with-readme.7z"), Systems));
        Assert.Equal("Solid Game.nes", game.InnerName);
        Assert.Equal(Crc(Filler(5)), game.InnerCrc);
    }

    [Fact]
    public void A_7z_with_two_games_is_several_games()
    {
        Assert.Equal(ArchiveSkip.SeveralGames, GameArchives.Look(Fixture("two-games.7z"), Systems).Skip);
    }

    [Fact]
    public void A_7z_with_the_game_in_a_folder_keeps_the_folder()
    {
        var game = IsGame(GameArchives.Look(Fixture("in-folder.7z"), Systems));
        Assert.Equal("snes", game.System.Id);
        Assert.Equal("Sub Game/Sub Game.sfc", game.InnerName);
    }

    [Fact]
    public void A_7z_with_locked_headers_is_unreadable()
    {
        // The password is "password"; it is never used: a locked archive is not shown.
        Assert.Equal(ArchiveSkip.Unreadable, GameArchives.Look(Fixture("encrypted-header.7z"), Systems).Skip);
    }

    [Fact]
    public void A_zero_byte_or_junk_7z_is_unreadable()
    {
        Assert.Equal(ArchiveSkip.Unreadable, GameArchives.Look(Write("zero.7z", []), Systems).Skip);
        Assert.Equal(ArchiveSkip.Unreadable, GameArchives.Look(Write("junk.7z", Encoding.ASCII.GetBytes("<html>not a 7z</html>")), Systems).Skip);
        var good = File.ReadAllBytes(Fixture("one-game.7z"));
        Assert.Equal(ArchiveSkip.Unreadable, GameArchives.Look(Write("cut.7z", good[..(good.Length - 20)]), Systems).Skip);
    }

    [Fact]
    public void An_upper_case_7Z_extension_works()
    {
        var copy = Path.Combine(_dir.FullName, "LOUD.7Z");
        File.Copy(Fixture("one-game.7z"), copy);
        Assert.Equal("Test Game.nes", IsGame(GameArchives.Look(copy, Systems)).InnerName);
    }

    // ---- the scanner -----------------------------------------------------------------

    [Fact]
    public async Task The_scanner_shows_the_three_good_files_and_counts_the_archives_it_leaves_out()
    {
        File.WriteAllBytes(Path.Combine(_dir.FullName, "Plain Game (USA).nes"), Filler(3));
        var zip = MakeZip("Zipped Game (Europe) [!].zip", ("whatever name.sfc", Filler(5)));
        File.Copy(Fixture("one-game.7z"), Path.Combine(_dir.FullName, "Sevenz_Game.7z"));
        MakeZip("Many.zip", ("a.nes", Filler(1)), ("b.nes", Filler(2)));
        File.Copy(Fixture("two-games.7z"), Path.Combine(_dir.FullName, "Many.7z"));
        MakeZip("Arcade.zip", ("chip.bin", Filler(1)));
        Write("Web page.zip", Encoding.ASCII.GetBytes("<html>nope</html>"));

        var result = await GameScanner.ScanAsync(_dir.FullName, Systems);

        Assert.Equal(["Plain Game", "Sevenz Game", "Zipped Game"], result.Games.Select(g => g.Title).OrderBy(t => t, StringComparer.Ordinal));
        var zipped = Assert.Single(result.Games, g => g.Title == "Zipped Game");
        Assert.Equal("snes", zipped.SystemId);
        Assert.Equal(zip, zipped.Path);
        Assert.Equal("whatever name.sfc", zipped.InnerName);
        Assert.Equal(Crc(Filler(5)), zipped.InnerCrc);
        Assert.Equal(_dir.FullName, zipped.Folder);
        Assert.Equal("Zipped Game (Europe) [!]", zipped.FileBase);
        var sevenz = Assert.Single(result.Games, g => g.Title == "Sevenz Game");
        Assert.Equal("nes", sevenz.SystemId);
        Assert.Equal(Path.Combine(_dir.FullName, "Sevenz_Game.7z"), sevenz.Path);
        Assert.Null(Assert.Single(result.Games, g => g.Title == "Plain Game").InnerName);
        Assert.Equal(1, result.SkippedNoGame);
        Assert.Equal(2, result.SkippedSeveral);
        Assert.Equal(1, result.SkippedUnreadable);
        Assert.False(result.TimedOut);
    }

    // ---- launching and art names -----------------------------------------------------

    [Fact]
    public void The_emulator_gets_a_writable_cache_folder()
    {
        Assert.Contains("cache_directory = \"/tmp/couchbox-retroarch-cache\"\n", RetroArchConfig.Build(new AppsPaths()));
    }

    [Fact]
    public void An_archived_game_is_launched_by_the_archive_path_with_the_archive_folder_read_only()
    {
        var game = new GameEntry("Mario", "snes", "SNES", "snes9x_libretro.so", "/var/lib/couchbox/shares/games/snes/Mario.7z", "inner/Mario (USA).sfc", 512, "00000000");
        var args = RetroArchLaunch.FlatpakArgs(new GamesPaths(), new AppsPaths(), game, softwareGraphics: false);
        Assert.Equal("/var/lib/couchbox/shares/games/snes/Mario.7z", args[^1]);
        Assert.Contains("--filesystem=/var/lib/couchbox/shares/games/snes:ro", args);
        Assert.Equal(5, args.Count(a => a.StartsWith("--filesystem", StringComparison.Ordinal) || a.StartsWith("--nofilesystem", StringComparison.Ordinal)));
    }

    [Fact]
    public void Art_names_are_the_archive_name_then_the_inner_file_name_without_folders()
    {
        var game = new GameEntry("Mario", "snes", "SNES", "c", "/g/Mario.zip", "Sub/Mario (USA).sfc", 1, null);
        Assert.Equal(["Mario", "Mario (USA)"], game.ArtBases);
        Assert.Equal(["Plain"], new GameEntry("Plain", "nes", "NES", "c", "/g/Plain.nes").ArtBases);
    }
}
