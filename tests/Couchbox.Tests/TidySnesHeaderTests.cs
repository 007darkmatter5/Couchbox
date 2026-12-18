using System.IO.Compression;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Web;
using Xunit;

namespace Couchbox.Tests;

/// <summary>512-byte SNES copier headers are taken off on import and tidy-up. Every ROM is forged: random bytes with a SNES-like internal header, never a real game.</summary>
public class TidySnesHeaderTests : TidyTestBase
{
    private const string LoGame = "Columns (Japan) (NP)";
    private const string HiGame = "Akumajou Dracula (Japan) (Virtual Console)";
    private const string ExGame = "Marvel Super Heroes in War of the Gems (USA)";

    /// <summary>A valid internal header at <paramref name="at"/>: title, map mode, sizes, and a checksum that is the complement's complement.</summary>
    private static void PutHeader(byte[] rom, int at, byte map)
    {
        var title = "FORGED TEST ROM"u8.ToArray();
        for (var i = 0; i < 21; i++)
        {
            rom[at + i] = i < title.Length ? title[i] : (byte)' ';
        }

        rom[at + 21] = map;
        rom[at + 22] = 0;
        rom[at + 23] = 0x0A;
        rom[at + 24] = 0;
        rom[at + 25] = 1;
        rom[at + 26] = 0x33;
        rom[at + 27] = 0;
        ushort checksum = 0x1234;
        BitConverter.GetBytes((ushort)(checksum ^ 0xFFFF)).CopyTo(rom, at + 28);
        BitConverter.GetBytes(checksum).CopyTo(rom, at + 30);
    }

    /// <summary>The clean ROM of a list entry: its real size and CRC32, with a valid internal header (LoROM at 0x7FC0, HiROM at 0xFFC0).</summary>
    private static byte[] Clean(string name, bool hi, int seed = 1)
    {
        var (crc, size) = Entry("snes", name);
        return Forge(size, crc, seed, null, d => PutHeader(d, hi ? 0xFFC0 : 0x7FC0, hi ? (byte)0x21 : (byte)0x20));
    }

    private static byte[] WithCopierHeader(byte[] clean)
    {
        var h = new byte[clean.Length + 512];
        h[0] = 0x40; // Super Magicom: size in 8 KB blocks, then zeros.
        clean.CopyTo(h, 512);
        return h;
    }

    private string OnlyFile(string folder) => Path.GetFileName(Assert.Single(Directory.GetFiles(P(folder))));

    private static byte[] Inner(string zipPath, out string name)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var e = Assert.Single(zip.Entries);
        name = e.FullName;
        using var s = e.Open();
        var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    // ---- detection ----

    [Fact]
    public void Detects_LoROM_HiROM_and_ExHiROM_headers_and_nothing_else()
    {
        var lo = Clean(LoGame, false);
        Assert.True(SnesHeader.IsCopierHeadered(WithCopierHeader(lo)));
        Assert.False(SnesHeader.IsCopierHeadered(lo));
        var hi = Clean(HiGame, true);
        Assert.True(SnesHeader.IsCopierHeadered(WithCopierHeader(hi)));
        Assert.False(SnesHeader.IsCopierHeadered(hi));

        var ex = new byte[0x410000 + 0x10000];
        new Random(3).NextBytes(ex);
        PutHeader(ex, 0x40FFC0, 0x25);
        Assert.True(SnesHeader.IsCopierHeadered(WithCopierHeader(ex)));
    }

    [Fact]
    public void Does_not_strip_without_a_valid_header_or_with_the_wrong_size()
    {
        var noHeader = new byte[524288 + 512];
        new Random(5).NextBytes(noHeader);
        Assert.False(SnesHeader.IsCopierHeadered(noHeader));

        // Checksum and complement that do not add up, or a zero checksum.
        var bad = WithCopierHeader(Clean(LoGame, false));
        bad[512 + 0x7FC0 + 30]++;
        Assert.False(SnesHeader.IsCopierHeadered(bad));
        var zero = WithCopierHeader(Clean(LoGame, false));
        zero[512 + 0x7FC0 + 28] = 0xFF;
        zero[512 + 0x7FC0 + 29] = 0xFF;
        zero[512 + 0x7FC0 + 30] = 0;
        zero[512 + 0x7FC0 + 31] = 0;
        Assert.False(SnesHeader.IsCopierHeadered(zero));

        // Not 512 over a whole kilobyte, or too small.
        Assert.False(SnesHeader.IsCopierHeadered(new byte[524288 + 100]));
        Assert.False(SnesHeader.IsCopierHeadered(new byte[512 + 0x4000]));

        // A clean ROM of an odd size whose own header sits where a header would: left alone even though its size ends in 512.
        var odd = new byte[524288 + 512];
        new Random(6).NextBytes(odd);
        PutHeader(odd, 0x7FC0, 0x20);
        PutHeader(odd, 512 + 0x7FC0, 0x20);
        Assert.False(SnesHeader.IsCopierHeadered(odd));
    }

    // ---- import ----

    [Fact]
    public async Task A_headered_LoROM_smc_in_Import_is_stored_as_a_clean_sfc()
    {
        var clean = Clean(LoGame, false);
        Put("Import/mario.smc", WithCopierHeader(clean));
        var r = await TidyAsync(TidyPreviewKind.Import);
        Assert.Equal(1, r.Moved + r.Stripped);
        var name = OnlyFile("SNES");
        Assert.EndsWith(".sfc", name);
        var stored = File.ReadAllBytes(P("SNES/" + name));
        Assert.Equal(clean.Length, stored.Length);
        Assert.Equal(clean, stored);

        // The headered original is kept in Needs attention, byte for byte.
        var kept = Assert.Single(Directory.GetFiles(P("Needs attention"), "*", SearchOption.AllDirectories));
        Assert.Equal(WithCopierHeader(clean), File.ReadAllBytes(kept));
        Assert.Empty(Directory.GetFiles(Roms, ".*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_headered_HiROM_sfc_in_Import_is_stored_clean()
    {
        var clean = Clean(HiGame, true);
        Put("Import/dracula.sfc", WithCopierHeader(clean));
        await TidyAsync(TidyPreviewKind.Import);
        Assert.Equal(clean, File.ReadAllBytes(P("SNES/" + OnlyFile("SNES"))));
    }

    [Fact]
    public async Task A_headered_smc_inside_a_zip_becomes_a_zip_with_a_clean_sfc()
    {
        var clean = Clean(LoGame, false);
        Zip("Import/pack.zip", ("Some Game.smc", WithCopierHeader(clean)));
        await TidyAsync(TidyPreviewKind.Import);
        var name = OnlyFile("SNES");
        Assert.EndsWith(".zip", name);
        Assert.Equal(clean, Inner(P("SNES/" + name), out var inner));
        Assert.Equal("Some Game.sfc", inner);
    }

    [Fact]
    public async Task A_headered_smc_inside_a_7z_becomes_a_zip_with_a_clean_sfc()
    {
        var clean = Clean(LoGame, false);
        SevenZip("Import/pack.7z", "Some Game.smc", WithCopierHeader(clean));
        await TidyAsync(TidyPreviewKind.Import);
        var name = OnlyFile("SNES");
        Assert.EndsWith(".zip", name);
        Assert.Equal(clean, Inner(P("SNES/" + name), out var inner));
        Assert.Equal("Some Game.sfc", inner);
        Assert.True(Directory.GetFiles(P("Needs attention"), "*.7z", SearchOption.AllDirectories).Length == 1);
    }

    [Fact]
    public async Task A_clean_sfc_is_untouched_byte_for_byte()
    {
        var clean = Clean(LoGame, false);
        Put("Import/clean.sfc", clean);
        await TidyAsync(TidyPreviewKind.Import);
        Assert.Equal(clean, File.ReadAllBytes(P("SNES/" + OnlyFile("SNES"))));
    }

    [Fact]
    public async Task A_512_over_a_kilobyte_file_without_a_valid_header_is_not_stripped()
    {
        // Its content (after 512 bytes) is a listed game, but has no SNES internal header: it must be filed as it is.
        var (crc, size) = Entry("snes", LoGame);
        var noHeader = Forge(size, crc, 9);
        var data = WithCopierHeader(noHeader);
        Put("Import/odd.smc", data);
        await TidyAsync(TidyPreviewKind.Import);
        var name = OnlyFile("SNES");
        Assert.EndsWith(".smc", name);
        Assert.Equal(data, File.ReadAllBytes(P("SNES/" + name)));
    }

    [Fact]
    public async Task Other_systems_are_never_touched()
    {
        // A NES game, as it is stored for the NES folder, whose bytes after 512 look like a SNES ROM: the system decides, so it is never cut.
        var nes = Rom("nes", BoxBoy);
        var odd = new byte[0x10000 + 512];
        new Random(4).NextBytes(odd);
        PutHeader(odd, 512 + 0x7FC0, 0x20);
        Put("NES/odd.nes", odd);
        Put("NES/real.nes", nes);
        await TidyAsync();
        var all = Directory.GetFiles(Roms, "*", SearchOption.AllDirectories);
        Assert.Contains(all, f => File.ReadAllBytes(f).AsSpan().SequenceEqual(odd));
        Assert.Contains(all, f => File.ReadAllBytes(f).AsSpan().SequenceEqual(nes));
    }

    // ---- the library ----

    [Fact]
    public async Task A_headered_game_already_in_the_library_is_planned_fixed_and_undone()
    {
        var clean = Clean(LoGame, false);
        // Filed once from a clean copy to learn its name, then replaced by the headered zip as a library game would be.
        Zip("SNES/placeholder.zip", ("x.sfc", clean));
        await TidyAsync();
        var zipName = OnlyFile("SNES");
        var zipPath = P("SNES/" + zipName);
        File.Delete(zipPath);
        Zip("SNES/" + zipName, ("Super Game (U) [!].smc", WithCopierHeader(clean)));
        var headered = File.ReadAllBytes(zipPath);
        var art = Path.Combine(Roms, "SNES", Path.GetFileNameWithoutExtension(zipName) + ".png");
        File.WriteAllText(art, "art");
        var save = Save(Path.GetFileNameWithoutExtension(zipName) + ".srm");

        var preview = await PreviewAsync();
        Assert.Equal(1, preview.Stripped);
        Assert.Contains(preview.Groups.Single(g => g.Id == "stripped").Rows, r => r.From == "SNES/" + zipName && r.To == "SNES/" + zipName);

        var r = await Svc.ApplyAsync(preview.Id);
        Assert.Equal(0, r.Failed);
        Assert.Equal(clean, Inner(zipPath, out var inner));
        Assert.Equal("Super Game (U) [!].sfc", inner);
        Assert.True(File.Exists(art));
        Assert.True(File.Exists(save));
        var kept = Assert.Single(Directory.GetFiles(P("Needs attention"), "*", SearchOption.AllDirectories));
        Assert.Equal(headered, File.ReadAllBytes(kept));

        // Tidying again finds nothing to do.
        Assert.True((await PreviewAsync()).NothingToDo);

        var undo = await Svc.UndoAsync(r.RunId!);
        Assert.True(undo.Ok, undo.Message);
        Assert.Equal(0, undo.Skipped);
        Assert.Equal(headered, File.ReadAllBytes(zipPath));
        Assert.Empty(Directory.GetFiles(P("Needs attention"), "*", SearchOption.AllDirectories));
        Assert.True(File.Exists(save));
    }

    [Fact]
    public async Task A_headered_raw_game_already_in_place_is_fixed_and_can_be_put_back_from_Needs_attention()
    {
        var clean = Clean(HiGame, true);
        Put("SNES/placeholder.sfc", clean);
        await TidyAsync();
        var name = OnlyFile("SNES");
        var path = P("SNES/" + name);
        var headered = WithCopierHeader(clean);
        File.WriteAllBytes(path, headered);

        var r = await TidyAsync();
        Assert.Equal(clean, File.ReadAllBytes(path));

        var item = Assert.Single(await Svc.GetNeedsAttentionAsync());
        var back = await Svc.PutBackAsync(item.Id);
        Assert.True(back.Ok, back.Message);
        var p = await PreviewAsync();
        _ = r;
        Assert.Equal(headered, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(P("Needs attention"), "*", SearchOption.AllDirectories));
        Assert.Equal(1, p.Stripped);
    }

    // ---- identification ----

    [Fact]
    public async Task A_headered_dump_is_identified_by_its_content_and_a_named_game_is_matched_either_way()
    {
        var clean = Clean(LoGame, false);
        Put("Import/whatever name.smc", WithCopierHeader(clean));
        var p = await PreviewAsync(TidyPreviewKind.Import);
        Assert.Empty(p.Groups.Single(g => g.Id == "needs").Rows);
        Assert.Contains("Columns", Assert.Single(p.Groups.Single(g => g.Id == "stripped").Rows).To);

        var id = new TidyIdentifier(new IdentifiedStore(Games));
        var cand = TidyWalker.Classify(Root, new TidyWalker.Found(P("Import/whatever name.smc"), "Import/whatever name.smc", new FileInfo(P("Import/whatever name.smc")).Length), Systems);
        var identity = id.Identify(cand);
        Assert.Equal(IdentityKind.Content, identity.Kind);
        Assert.Equal(LoGame, identity.Name);
        Assert.True(identity.StripHeader);
        Assert.Equal(clean.Length + 512, identity.Size);
        Assert.Equal(Crc32Util.Hex(Crc32Util.Of(clean)), identity.CleanCrc);
    }

    // ---- follow-up: capitals, wording, a whole library, interruptions ----

    /// <summary>Files a clean copy once to learn the name the library gives the game, then removes it. Returns the file base name (no extension).</summary>
    private async Task<string> LibraryBase(string game, bool hi)
    {
        Put("SNES/ph.sfc", Clean(game, hi));
        var before = Directory.GetFiles(P("SNES")).Select(Path.GetFileName).ToHashSet();
        await TidyAsync();
        var made = Directory.GetFiles(P("SNES")).Select(Path.GetFileName).Single(n => n != "ph.sfc" && !before.Contains(n) || (n != "ph.sfc" && n!.EndsWith(".sfc")));
        File.Delete(P("SNES/" + made));
        return Path.GetFileNameWithoutExtension(made)!;
    }

    [Fact]
    public async Task A_headered_game_whose_name_differs_only_by_capitals_is_cleaned_under_the_right_capitals_and_undone()
    {
        var clean = Clean(LoGame, false);
        var tidy = await LibraryBase(LoGame, false);
        var wrong = tidy.ToLowerInvariant();
        Assert.NotEqual(tidy, wrong);
        Zip("SNES/" + wrong + ".zip", ("Whatever.smc", WithCopierHeader(clean)));
        var headered = File.ReadAllBytes(P("SNES/" + wrong + ".zip"));
        PutText("SNES/" + wrong + ".png", "art");
        var save = Save(wrong + ".srm");

        var preview = await PreviewAsync();
        Assert.Equal(1, preview.Stripped);
        Assert.Empty(preview.Groups.Single(g => g.Id == "needs").Rows);
        var r = await Svc.ApplyAsync(preview.Id);
        Assert.Equal(0, r.Failed);
        Assert.Equal([tidy + ".png", tidy + ".zip"], Directory.GetFiles(P("SNES")).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(clean, Inner(P("SNES/" + tidy + ".zip"), out var inner));
        Assert.Equal("Whatever.sfc", inner);
        Assert.True(HasSave(tidy + ".srm"));
        Assert.Equal(headered, File.ReadAllBytes(Assert.Single(Directory.GetFiles(P("Needs attention"), "*", SearchOption.AllDirectories))));

        var undo = await Svc.UndoAsync(r.RunId!);
        Assert.True(undo.Ok, undo.Message);
        Assert.Equal(0, undo.Skipped);
        Assert.Equal(headered, File.ReadAllBytes(P("SNES/" + wrong + ".zip")));
        Assert.True(File.Exists(P("SNES/" + wrong + ".png")));
        Assert.True(HasSave(wrong + ".srm"));
        Assert.False(File.Exists(P("SNES/" + tidy + ".zip")) && !File.Exists(P("SNES/" + wrong + ".zip")));
    }

    [Fact]
    public void The_words_mention_the_copier_header_only_when_there_is_header_work()
    {
        TidyPreview Pv(int moved, int stripped, TidyPreviewKind kind = TidyPreviewKind.Tidy) =>
            new("x", kind, TidyStyle.Couchbox, moved, 0, 0, 0, [], [], true, null, [], stripped);

        Assert.Equal("Remove the copier header from 1 SNES game?", GamesLibraryText.ConfirmSentence(Pv(0, 1)));
        Assert.Equal("Move 2 games and remove the copier header from 3 SNES games?", GamesLibraryText.ConfirmSentence(Pv(2, 3)));
        Assert.Equal("Move 2 games?", GamesLibraryText.ConfirmSentence(Pv(2, 0)));
        Assert.DoesNotContain("header", GamesLibraryText.ConfirmSentence(Pv(2, 0)));
        Assert.Equal("File 3 new games?", GamesLibraryText.ConfirmSentence(Pv(2, 1, TidyPreviewKind.Import)));
        Assert.Equal("1 SNES game will have the copier header removed", GamesLibraryText.StripPreviewLine(1));
        Assert.Equal("the copier header was removed from 2 SNES games", GamesLibraryText.StrippedDone(2));

        var web = WebGamesLibrary.PreviewHtml(Pv(0, 1), "", "", "t");
        Assert.Contains("1 SNES game will have the copier header removed", web);
        Assert.DoesNotContain("will be moved or renamed", web);
        Assert.DoesNotContain("header", WebGamesLibrary.PreviewHtml(Pv(2, 0), "", "", "t"));
    }

    [Fact]
    public async Task The_preview_and_the_done_words_of_a_real_run_mention_the_header()
    {
        var clean = Clean(LoGame, false);
        var b = await LibraryBase(LoGame, false);
        Zip("SNES/" + b + ".zip", ("x.smc", WithCopierHeader(clean)));
        var preview = await PreviewAsync();
        Assert.Equal("Remove the copier header from 1 SNES game?", GamesLibraryText.ConfirmSentence(preview));
        var r = await Svc.ApplyAsync(preview.Id);
        Assert.Contains("the copier header was removed from 1 SNES game", r.Message);
        Assert.DoesNotContain("0 games tidied", r.Message);
        Assert.Contains("the copier header was removed from 1 SNES game", (await Svc.GetStatusAsync(includeImport: false)).Runs[0].Summary);
    }

    [Fact]
    public async Task Tidy_up_cleans_every_headered_SNES_game_in_the_library_at_once()
    {
        const string A = "WildSnake (USA)";
        const string B = "Dirt Racer (Europe) (En,Fr,De)";
        const string C = "Family Feud (USA)";
        const string D = "Dezaemon (Japan)";
        var cleanA = Clean(A, false);
        var cleanB = Clean(B, false, 2);
        var cleanC = Clean(C, false, 3);
        var cleanD = Clean(D, false, 4);
        var cleanE = Clean(HiGame, true);
        var baseA = await LibraryBase(A, false);
        var baseB = await LibraryBase(B, false);
        var baseC = await LibraryBase(C, false);
        var baseE = await LibraryBase(HiGame, true);

        Zip("SNES/" + baseA + ".zip", ("a.smc", WithCopierHeader(cleanA)));          // headered zip, in place
        Put("SNES/" + baseB + ".smc", WithCopierHeader(cleanB));                       // headered raw .smc: becomes .sfc
        Put("SNES/" + baseC + ".sfc", cleanC);                                         // clean
        Zip("Other stuff/some odd name.zip", ("e.smc", WithCopierHeader(cleanE)));     // headered, and needs moving and renaming
        SevenZip("SNES/Dezaemon old.7z", "d.smc", WithCopierHeader(cleanD));           // headered 7z
        var zipA = File.ReadAllBytes(P("SNES/" + baseA + ".zip"));

        var preview = await PreviewAsync();
        Assert.Equal(4, preview.Stripped);
        var r = await Svc.ApplyAsync(preview.Id);
        Assert.Equal(0, r.Failed);

        Assert.Equal(cleanA, Inner(P("SNES/" + baseA + ".zip"), out var inA));
        Assert.Equal("a.sfc", inA);
        Assert.Equal(cleanB, File.ReadAllBytes(P("SNES/" + baseB + ".sfc")));
        Assert.False(File.Exists(P("SNES/" + baseB + ".smc")));
        Assert.Equal(cleanC, File.ReadAllBytes(P("SNES/" + baseC + ".sfc")));
        var rest = Directory.GetFiles(P("SNES"), "*.zip").Select(Path.GetFileName).Where(n => n != baseA + ".zip").OrderBy(n => n).ToList();
        Assert.Equal(2, rest.Count);
        var seen = rest.Select(n => Inner(P("SNES/" + n), out _)).ToList();
        Assert.Contains(seen, x => x.SequenceEqual(cleanD));
        Assert.Contains(seen, x => x.SequenceEqual(cleanE));
        Assert.Equal(4, Directory.GetFiles(P("Needs attention"), "*", SearchOption.AllDirectories).Length);
        Assert.True((await PreviewAsync()).NothingToDo);

        var undo = await Svc.UndoAsync(r.RunId!);
        Assert.True(undo.Ok, undo.Message);
        Assert.Equal(zipA, File.ReadAllBytes(P("SNES/" + baseA + ".zip")));
        Assert.Equal(WithCopierHeader(cleanB), File.ReadAllBytes(P("SNES/" + baseB + ".smc")));
        Assert.True(File.Exists(P("Other stuff/some odd name.zip")));
    }

    [Fact]
    public async Task A_fix_cut_off_before_the_clean_file_was_made_gets_the_original_back_by_itself()
    {
        var clean = Clean(LoGame, false);
        var b = await LibraryBase(LoGame, false);
        Zip("SNES/" + b + ".zip", ("x.smc", WithCopierHeader(clean)));
        var headered = File.ReadAllBytes(P("SNES/" + b + ".zip"));
        Make(new TidyOptions { Crash = (n, phase) => { if (n == 3 && phase == "start") { throw new SimulatedCrash(); } } });
        var p = await PreviewAsync();
        await Assert.ThrowsAsync<SimulatedCrash>(() => Svc.ApplyAsync(p.Id));
        Assert.False(File.Exists(P("SNES/" + b + ".zip")));

        Make();
        var status = await Svc.GetStatusAsync(includeImport: false);
        Assert.NotNull(status.Interrupted);
        Assert.Equal(headered, File.ReadAllBytes(P("SNES/" + b + ".zip")));
        Assert.Empty(Directory.GetFiles(P("Needs attention"), "*", SearchOption.AllDirectories));
    }
}
