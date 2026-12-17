using System.IO.Compression;
using Couchbox.Launcher.Apps;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Nintendo 64 and GameCube in Import and tidy-up (Retro Games 1.6): every game here is forged bytes that match a shipped list entry, never a real game.</summary>
public class TidyN64Tests : TidyTestBase
{
    protected override IReadOnlyList<GameSystem> SystemsForTests =>
        [.. Systems, .. new RetroArchPack().Systems.Where(s => s.Id == "n64"), .. new GameCubePack().Systems];

    private const string Mario64 = "Super Mario 64 (USA)";

    private static (string Crc, long Size) N64Entry(string name, string kind)
    {
        using var raw = typeof(GameLists).Assembly.GetManifestResourceStream("GameLists.n64.txt.gz")!;
        using var gz = new GZipStream(raw, CompressionMode.Decompress);
        using var reader = new StreamReader(gz);
        while (reader.ReadLine() is { } line)
        {
            var p = line.Split('\t');
            if (p[3] == name && p[2] == kind)
            {
                return (p[0], long.Parse(p[1]));
            }
        }

        throw new InvalidOperationException("no such entry");
    }

    private static string? FirstOfSize(long size)
    {
        using var raw = typeof(GameLists).Assembly.GetManifestResourceStream("GameLists.n64.txt.gz")!;
        using var gz = new GZipStream(raw, CompressionMode.Decompress);
        using var reader = new StreamReader(gz);
        while (reader.ReadLine() is { } line)
        {
            var p = line.Split('\t');
            if (p[2] == "z" && long.Parse(p[1]) == size)
            {
                return p[3];
            }
        }

        return null;
    }

    private static readonly byte[] Z64Head = [0x80, 0x37, 0x12, 0x40];
    private static readonly byte[] V64Head = [0x37, 0x80, 0x40, 0x12];

    /// <summary>The .z64 bytes of a game: the list's own CRC32, and a real .z64 first word.</summary>
    private static byte[] Z64(string name)
    {
        var (crc, size) = N64Entry(name, "z");
        return Forge(size, crc, 7, Z64Head);
    }

    private static byte[] V64(string name)
    {
        var (crc, size) = N64Entry(name, "v");
        return Forge(size, crc, 8, V64Head);
    }

    /// <summary>The same game with every 4 bytes reversed (.n64).</summary>
    private static byte[] ToN64(byte[] z64)
    {
        var o = (byte[])z64.Clone();
        for (var i = 0; i + 4 <= o.Length; i += 4)
        {
            Array.Reverse(o, i, 4);
        }

        return o;
    }

    private static byte[] ToV64(byte[] z64)
    {
        var o = (byte[])z64.Clone();
        for (var i = 0; i + 2 <= o.Length; i += 2)
        {
            (o[i], o[i + 1]) = (o[i + 1], o[i]);
        }

        return o;
    }

    [Fact]
    public void The_n64_list_knows_a_game_in_both_the_z64_and_the_v64_form()
    {
        var list = GameLists.For("n64")!;
        var (zc, zs) = N64Entry(Mario64, "z");
        var (vc, vs) = N64Entry(Mario64, "v");
        Assert.Equal([Mario64], list.FindContent(Convert.ToUInt32(zc, 16), zs));
        Assert.Equal([Mario64], list.FindContent(Convert.ToUInt32(vc, 16), vs));
        Assert.True(list.Names.Count > 1_000);
    }

    [Theory]
    [InlineData("z64")]
    [InlineData("v64")]
    [InlineData("n64")]
    public async Task A_game_is_known_by_its_content_in_any_of_the_three_byte_orders(string ext)
    {
        var z = Z64(Mario64);
        var bytes = ext switch { "z64" => z, "v64" => V64(Mario64), _ => ToN64(z) };
        Put($"Import/stuff/random name.{ext}", bytes);
        var p = await PreviewAsync(TidyPreviewKind.Import);
        Assert.Equal(1, p.Moved);
        Assert.Equal($"Nintendo 64/{Mario64}.{ext}", p.Groups.Single(g => g.Id == "moved").Rows.Single().To);
        await Svc.ApplyAsync(p.Id);
        Assert.True(Has($"Nintendo 64/{Mario64}.{ext}"));
        Assert.False(Has($"Import/stuff/random name.{ext}"));
        Assert.Empty(await Svc.GetNeedsAttentionAsync());
    }

    [Fact]
    public async Task A_swapped_v64_made_from_the_z64_is_known_too_even_when_the_list_only_has_its_z64()
    {
        // 8 MB game, made .v64 by swapping pairs: the list's .v64 entry has the same CRC, which is the point of the check.
        Put("Import/a.v64", ToV64(Z64(Mario64)));
        var r = await TidyAsync(TidyPreviewKind.Import);
        Assert.Equal(1, r.Moved);
        Assert.True(Has($"Nintendo 64/{Mario64}.v64"));
    }

    [Fact]
    public async Task Es_de_style_files_a_game_in_n64()
    {
        SetStyle(TidyStyle.EsDe);
        Put("Import/x.z64", Z64(Mario64));
        await TidyAsync(TidyPreviewKind.Import);
        Assert.True(Has($"n64/{Mario64}.z64"));
        Assert.False(Has("Nintendo 64"));
    }

    [Fact]
    public async Task Plain_names_drop_the_region_for_n64_too()
    {
        SetStyle(TidyStyle.Plain);
        Put("Import/x.z64", Z64(Mario64));
        await TidyAsync(TidyPreviewKind.Import);
        Assert.True(Has("Nintendo 64/Super Mario 64.z64"));
    }

    [Fact]
    public async Task A_folder_for_the_system_in_other_capitals_is_used_not_doubled()
    {
        Put("nintendo 64/other.z64", Z64("Super Mario 64 (Europe) (En,Fr,De)"));
        Put("Import/x.z64", Z64(Mario64));
        var r = await TidyAsync(TidyPreviewKind.Import);
        Assert.Equal(1, r.Moved);
        Assert.Single(Directory.GetDirectories(Roms, "*", SearchOption.TopDirectoryOnly), d => Path.GetFileName(d).Equals("Nintendo 64", StringComparison.OrdinalIgnoreCase));
        Assert.Single(Directory.EnumerateFiles(Roms, "*", SearchOption.AllDirectories).Where(f => f.Contains(Mario64)));
    }

    [Fact]
    public async Task A_full_tidy_up_sorts_n64_games_from_anywhere_and_leaves_the_second_run_with_nothing_to_do()
    {
        Put("junk/a.z64", Z64(Mario64));
        Put("junk/b.v64", V64("Super Mario 64 (Europe) (En,Fr,De)"));
        var r = await TidyAsync();
        Assert.Equal(2, r.Moved);
        Assert.True(Has($"Nintendo 64/{Mario64}.z64"));
        Assert.True(Has("Nintendo 64/Super Mario 64 (Europe) (En,Fr,De).v64"));
        Assert.True((await PreviewAsync()).NothingToDo);
    }

    [Fact]
    public async Task Existing_nes_and_snes_files_still_sort_next_to_n64()
    {
        Put("Import/a.z64", Z64(Mario64));
        Put("Import/b.nes", Rom("nes", BoxBoy));
        Put("Import/c.sfc", Rom("snes", TriStar));
        var r = await TidyAsync(TidyPreviewKind.Import);
        Assert.Equal(3, r.Moved);
        Assert.True(Has($"NES/{BoxBoy}.nes"));
        Assert.True(Has($"SNES/{TriStar}.sfc"));
        Assert.True(Has($"Nintendo 64/{Mario64}.z64"));
    }

    [Theory]
    [InlineData("loose")]
    [InlineData("zip")]
    [InlineData("7z")]
    public async Task A_64_MB_game_is_known_by_its_content_loose_zipped_or_in_a_7z(string how)
    {
        var name = FirstOfSize(64 * 1024 * 1024) ?? throw new InvalidOperationException("no 64 MB game in the list");
        var data = Z64(name);
        switch (how)
        {
            case "loose": Put("Import/big.z64", data); break;
            case "zip": Zip("Import/big.zip", ("big.z64", data)); break;
            default: SevenZip("Import/big.7z", "big.z64", data); break;
        }

        var r = await TidyAsync(TidyPreviewKind.Import);
        Assert.Equal(1, r.Moved + r.Converted);
        Assert.True(Has($"Nintendo 64/{name}.{(how == "loose" ? "z64" : "zip")}"), string.Join(",", Directory.EnumerateFiles(Roms, "*", SearchOption.AllDirectories)));
        Assert.Empty(RowReasons(await PreviewAsync()));
    }

    [Fact]
    public void A_64_MB_game_is_hashed_without_being_held_in_memory()
    {
        var name = FirstOfSize(64 * 1024 * 1024)!;
        var path = Put("a/big.z64", Z64(name));
        var c = TidyWalker.Classify(Root, new TidyWalker.Found(path, "a/big.z64", new FileInfo(path).Length), SystemsForTests);
        var identifier = new TidyIdentifier(new IdentifiedStore(Games));
        identifier.Identify(c); // warm up (lists, tables)
        var before = GC.GetAllocatedBytesForCurrentThread();
        var id = identifier.Identify(c);
        var used = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(IdentityKind.Content, id.Kind);
        Assert.Equal(name, id.Name);
        Assert.True(used < 8 * 1024 * 1024, $"allocated {used} bytes");
    }

    [Fact]
    public async Task An_n64_game_the_list_does_not_know_goes_to_Needs_attention_like_a_nes_one_would()
    {
        Put("Import/mine.z64", Forge(1024 * 1024, "DEADBEEF", 3, Z64Head));
        await TidyAsync(TidyPreviewKind.Import);
        var item = Assert.Single(await Svc.GetNeedsAttentionAsync());
        Assert.Equal(Reasons.CouldNotIdentifyText, item.Reason);
        Assert.Contains(("n64", "Nintendo 64"), TidyIdentifySystems());
    }

    private static IEnumerable<(string, string)> TidyIdentifySystems() => GameTidyService.IdentifySystems;

    [Fact]
    public async Task A_name_only_n64_match_waits_for_a_confirm_and_then_is_filed()
    {
        Put("Import/Super Mario 64 (USA).z64", Forge(1024, "DEADBEEF", 3, Z64Head));
        await TidyAsync(TidyPreviewKind.Import);
        var item = await OneAttentionAsync("Super Mario 64 (USA).z64");
        Assert.Equal(Reasons.NameOnly, item.ReasonCode);
        var r = await Svc.ConfirmAsync(item.Id);
        Assert.True(r.Ok, r.Message);
        Assert.True(Has($"Nintendo 64/{Mario64}.z64"));
    }

    [Theory]
    [InlineData("n64", HintKind.N64)]
    [InlineData("N64", HintKind.N64)]
    [InlineData("nintendo64", HintKind.N64)]
    [InlineData("Nintendo 64", HintKind.N64)]
    [InlineData("gc", HintKind.GameCube)]
    [InlineData("GameCube", HintKind.GameCube)]
    [InlineData("ngc", HintKind.GameCube)]
    [InlineData("nintendo gamecube", HintKind.GameCube)]
    [InlineData("wii", HintKind.Unsupported)]
    [InlineData("psx", HintKind.Unsupported)]
    [InlineData("nes", HintKind.Nes)]
    [InlineData("snes", HintKind.Snes)]
    [InlineData("mame", HintKind.Arcade)]
    public void Import_subfolder_names_say_the_system(string folder, HintKind expected)
    {
        Assert.Equal(expected, TidyPlanner.HintFor(folder));
    }

    [Fact]
    public async Task Files_inside_Import_n64_and_Import_gc_are_sorted_not_set_aside_as_unsupported()
    {
        Put("Import/n64/a.z64", Z64(Mario64));
        Put("Import/gc/Some Game.iso", Disc.Iso());
        Put("Import/wii/w.iso", Disc.Iso());
        var p = await PreviewAsync(TidyPreviewKind.Import);
        Assert.Equal(2, p.Moved);
        Assert.Equal(["wii"], p.Unsupported.Select(u => u.Name));
        await Svc.ApplyAsync(p.Id);
        Assert.True(Has($"Nintendo 64/{Mario64}.z64"));
        Assert.True(Has("GameCube/Some Game.iso"));
        Assert.True(Has("Import/wii/w.iso"));
    }
}

/// <summary>Tiny forged disc images: a real file type's magic number and nothing else.</summary>
public static class Disc
{
    public static byte[] Iso(int size = 0x4000, byte fill = 0x11)
    {
        var b = new byte[size];
        Array.Fill(b, fill);
        "GZLE01"u8.CopyTo(b);
        new byte[] { 0xC2, 0x33, 0x9F, 0x3D }.CopyTo(b, 0x1C);
        return b;
    }

    public static byte[] WiiIso()
    {
        var b = new byte[0x4000];
        new byte[] { 0x5D, 0x1C, 0x9E, 0xA3 }.CopyTo(b, 0x18);
        return b;
    }

    public static byte[] Rvz() => With([(byte)'R', (byte)'V', (byte)'Z', 0x01]);

    public static byte[] Gcz() => With([0x01, 0xC0, 0x0B, 0xB1]);

    public static byte[] Ciso() => With([(byte)'C', (byte)'I', (byte)'S', (byte)'O']);

    private static byte[] With(byte[] magic)
    {
        var b = new byte[0x4000];
        Array.Fill(b, (byte)0x22);
        magic.CopyTo(b, 0);
        return b;
    }
}

public class TidyGameCubeTests : TidyTestBase
{
    protected override IReadOnlyList<GameSystem> SystemsForTests =>
        [.. Systems, .. new RetroArchPack().Systems.Where(s => s.Id == "n64"), .. new GameCubePack().Systems];

    /// <summary>A game the list has once (one region), as the list spells it and as a person's file might ("_" for ":").</summary>
    private static (string Listed, string Mangled) OneRegionGame()
    {
        var list = GameLists.For("gc")!;
        foreach (var n in list.Names.Where(n => n.Contains(" - ") && !n.Contains("Disc") && !n.Contains("(Unl)")))
        {
            if (list.FindTitle(n).Count == 1)
            {
                var title = n[..n.IndexOf(" (", StringComparison.Ordinal)];
                return (n, title.Replace(" - ", "_ "));
            }
        }

        throw new InvalidOperationException("no such game");
    }

    private static readonly string Zelda = "Legend of Zelda, The - The Wind Waker (USA, Canada)";

    [Fact]
    public void Titles_in_the_odd_ways_people_name_discs_meet_the_list()
    {
        var list = GameLists.For("gc")!;
        Assert.Equal("legend of zelda wind waker", GameList.LooseTitleKey("Legend of Zelda, The_ The Wind Waker"));
        Assert.Equal(GameList.LooseTitleKey(Zelda), GameList.LooseTitleKey("The Legend of Zelda - The Wind Waker"));
        Assert.Contains(Zelda, list.FindTitle("Legend of Zelda, The_ The Wind Waker"));
        Assert.Equal(Zelda, list.FindExactName("legend of zelda, the - the wind waker (usa, canada)"));
        var (listed, mangled) = OneRegionGame();
        Assert.Equal([listed], list.FindTitle(mangled));
    }

    [Theory]
    [InlineData("iso")]
    [InlineData("rvz")]
    [InlineData("gcz")]
    [InlineData("ciso")]
    public async Task Every_disc_type_is_filed_in_GameCube_under_its_own_name_when_the_list_does_not_know_it(string ext)
    {
        var data = ext switch { "iso" => Disc.Iso(), "rvz" => Disc.Rvz(), "gcz" => Disc.Gcz(), _ => Disc.Ciso() };
        Put($"Import/My Homebrew Disc.{ext}", data);
        var r = await TidyAsync(TidyPreviewKind.Import);
        Assert.Equal(1, r.Moved);
        Assert.True(Has($"GameCube/My Homebrew Disc.{ext}"));
        Assert.Empty(await Svc.GetNeedsAttentionAsync());
    }

    [Fact]
    public async Task A_disc_named_in_the_odd_way_gets_the_list_name_when_one_game_has_that_title()
    {
        var (listed, mangled) = OneRegionGame();
        Put($"Import/{mangled}.iso", Disc.Iso());
        await TidyAsync(TidyPreviewKind.Import);
        Assert.True(Has($"GameCube/{TidyNames.WindowsSafe(listed)}.iso"));
        Assert.Empty(await Svc.GetNeedsAttentionAsync());
    }

    [Fact]
    public async Task A_title_with_several_regions_keeps_the_files_own_name_and_is_still_filed()
    {
        Put("Import/Legend of Zelda, The_ The Wind Waker.iso", Disc.Iso());
        await TidyAsync(TidyPreviewKind.Import);
        Assert.True(Has("GameCube/Legend of Zelda, The_ The Wind Waker.iso"));
        Assert.Empty(await Svc.GetNeedsAttentionAsync());
    }

    [Fact]
    public async Task Es_de_style_files_a_disc_in_gc_and_plain_names_in_GameCube()
    {
        SetStyle(TidyStyle.EsDe);
        Put("Import/Game A.iso", Disc.Iso());
        await TidyAsync(TidyPreviewKind.Import);
        Assert.True(Has("gc/Game A.iso"));
        Assert.False(Has("GameCube"));
        SetStyle(TidyStyle.Plain);
        Put("Import/Game B.rvz", Disc.Rvz());
        await TidyAsync(TidyPreviewKind.Import);
        Assert.True(Has("GameCube/Game B.rvz"));
    }

    [Fact]
    public async Task A_disc_is_never_Not_a_game_file_and_a_disc_that_is_not_a_GameCube_one_is_Couldnt_identify()
    {
        Put("Import/Good.iso", Disc.Iso());
        Put("Import/Wii Game.iso", Disc.WiiIso());
        Put("Import/Empty.iso", []);
        Put("Import/Random.ciso", new byte[0x4000]);
        await TidyAsync(TidyPreviewKind.Import);
        Assert.True(Has("GameCube/Good.iso"));
        var items = await Svc.GetNeedsAttentionAsync();
        Assert.Equal(3, items.Count);
        Assert.All(items, i => Assert.Equal(Reasons.CouldNotIdentifyText, i.Reason));
        Assert.DoesNotContain(items, i => i.Reason == Reasons.NotAGameFileText);
        Assert.True(Has("Needs attention/Wii Game.iso"));
    }

    [Fact]
    public async Task A_big_disc_is_not_read_into_memory()
    {
        var path = Put("a/Big.iso", Disc.Iso(0x4000));
        using (var f = new FileStream(path, FileMode.Open))
        {
            f.SetLength(1_459_978_240); // a sparse 1.4 GB file: reading it whole would show
        }

        var c = TidyWalker.Classify(Root, new TidyWalker.Found(path, "a/Big.iso", new FileInfo(path).Length), SystemsForTests);
        var identifier = new TidyIdentifier(new IdentifiedStore(Games));
        var before = GC.GetAllocatedBytesForCurrentThread();
        var id = identifier.Identify(c);
        Assert.Equal(IdentityKind.Disc, id.Kind);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1024 * 1024);
    }

    // ---- archives: Dolphin cannot open a .zip or .7z, so the disc is taken out and the archive is kept ----

    [Theory]
    [InlineData(TidyStyle.Couchbox, "GameCube")]
    [InlineData(TidyStyle.EsDe, "gc")]
    public async Task A_zipped_disc_is_extracted_into_the_system_folder_and_the_zip_is_kept_in_Needs_attention(TidyStyle style, string folder)
    {
        SetStyle(style);
        var disc = Disc.Iso(0x10000);
        var zip = Zip("Import/Legend of Zelda, The_ The Wind Waker.zip", ("Legend of Zelda, The - The Wind Waker (USA, Canada).iso", disc), ("readme.txt", "hi"u8.ToArray()));
        var original = File.ReadAllBytes(zip);

        var p = await PreviewAsync(TidyPreviewKind.Import);
        var row = p.Groups.Single(g => g.Id == "moved").Rows.Single();
        Assert.Equal($"{folder}/{Zelda}.iso", row.To);
        Assert.Contains(row.Notes!, n => n.Contains("kept in Needs attention"));
        Assert.Equal(0, p.Converted);
        var r = await Svc.ApplyAsync(p.Id);
        Assert.Equal(1, r.Moved);
        Assert.Equal(0, r.Converted);

        Assert.Equal(disc, File.ReadAllBytes(P($"{folder}/{Zelda}.iso")));
        Assert.False(Has("Import/Legend of Zelda, The_ The Wind Waker.zip"));
        Assert.Equal(original, File.ReadAllBytes(P("Needs attention/Legend of Zelda, The_ The Wind Waker.zip")));
        Assert.Empty(Directory.EnumerateFiles(Roms, "*", SearchOption.AllDirectories).Where(f => f.EndsWith(TidyConverter.PartialSuffix)));
        var item = await OneAttentionAsync("Legend of Zelda, The_ The Wind Waker.zip");
        Assert.Equal(Reasons.ExtractedText, item.Reason);
        Assert.Contains(AttentionAction.PutBack, item.Actions);
    }

    [Fact]
    public async Task A_zip_with_an_odd_name_gets_the_name_of_the_disc_inside()
    {
        Zip("Import/download (1).zip", ("My Game.iso", Disc.Iso()));
        await TidyAsync(TidyPreviewKind.Import);
        Assert.True(Has("GameCube/My Game.iso"));
    }

    [Fact]
    public async Task A_7z_with_a_disc_is_extracted_too_and_a_full_tidy_up_does_the_same_from_anywhere()
    {
        var disc = Disc.Rvz();
        SevenZip("old stuff/Some Game.7z", "Some Game.rvz", disc);
        var r = await TidyAsync();
        Assert.Equal(1, r.Moved);
        Assert.Equal(disc, File.ReadAllBytes(P("GameCube/Some Game.rvz")));
        Assert.True(Has("Needs attention/Some Game.7z"));
        Assert.False(Has("old stuff/Some Game.7z"));
        Assert.True((await PreviewAsync()).NothingToDo);
    }

    [Fact]
    public async Task Undo_takes_the_extracted_disc_away_and_puts_the_archive_back()
    {
        var zip = Zip("Import/g.zip", ("G.iso", Disc.Iso()));
        var original = File.ReadAllBytes(zip);
        var r = await TidyAsync(TidyPreviewKind.Import);
        Assert.True((await Svc.UndoAsync(r.RunId!)).Ok);
        Assert.Equal(original, File.ReadAllBytes(P("Import/g.zip")));
        Assert.False(Has("GameCube/G.iso"));
    }

    [Fact]
    public async Task Put_back_restores_the_archive_and_removes_the_disc_and_that_can_be_undone()
    {
        var zip = Zip("Import/g.zip", ("G.iso", Disc.Iso()));
        var original = File.ReadAllBytes(zip);
        await TidyAsync(TidyPreviewKind.Import);
        var item = await OneAttentionAsync("g.zip");
        var back = await Svc.PutBackAsync(item.Id);
        Assert.True(back.Ok, back.Message);
        Assert.Equal(original, File.ReadAllBytes(P("Import/g.zip")));
        Assert.False(Has("GameCube/G.iso"));
        Assert.True((await Svc.UndoAsync(back.RunId!)).Ok);
        Assert.True(Has("GameCube/G.iso"));
        Assert.True(Has("Needs attention/g.zip"));
    }

    [Fact]
    public async Task A_disc_that_was_changed_after_extraction_is_not_removed_by_put_back()
    {
        Zip("Import/g.zip", ("G.iso", Disc.Iso()));
        await TidyAsync(TidyPreviewKind.Import);
        File.AppendAllText(P("GameCube/G.iso"), "my own edit");
        var item = await OneAttentionAsync("g.zip");
        var back = await Svc.PutBackAsync(item.Id);
        Assert.True(Has("GameCube/G.iso"));
        Assert.True(Has("Needs attention/g.zip") || !back.Ok || Has("Import/g.zip"));
        Assert.True(File.ReadAllText(P("GameCube/G.iso")).EndsWith("my own edit"));
    }

    [Fact]
    public async Task A_disc_that_does_not_check_out_leaves_the_archive_and_sends_the_partial_to_Needs_attention()
    {
        var bytes = SevenZipWriter.Store("Bad.iso", Disc.Iso());
        bytes[32 + 0x2000] ^= 0xFF; // a damaged byte inside the disc, past its header: the 7z's CRC32 no longer matches
        Put("Import/bad.7z", bytes);
        var r = await TidyAsync(TidyPreviewKind.Import);
        Assert.Equal(0, r.Moved);
        Assert.True(Has("Import/bad.7z"));
        Assert.False(Has("GameCube/Bad.iso"));
        Assert.Equal(Reasons.ConversionFailedText, Assert.Single(await Svc.GetNeedsAttentionAsync()).Reason);
        Assert.Empty(Directory.EnumerateFiles(P("GameCube"), "*", SearchOption.AllDirectories).Where(f => f.EndsWith(TidyConverter.PartialSuffix)));
    }

    [Fact]
    public async Task An_archive_with_two_discs_is_left_for_a_person_and_never_guessed_at()
    {
        Zip("Import/two.zip", ("Disc 1.iso", Disc.Iso()), ("Disc 2.iso", Disc.Iso(0x4000, 0x33)));
        await TidyAsync(TidyPreviewKind.Import);
        Assert.Equal(Reasons.SeveralGamesText, Assert.Single(await Svc.GetNeedsAttentionAsync()).Reason);
        Assert.False(Has("GameCube"));
    }

    [Fact]
    public async Task A_zip_with_only_a_web_page_and_a_broken_zip_are_Not_a_game_file_but_a_zipped_disc_is_not()
    {
        Zip("Import/page.zip", ("index.html", "<html/>"u8.ToArray()));
        Put("Import/broken.zip", "not a zip"u8.ToArray());
        Zip("Import/disc.zip", ("D.iso", Disc.Iso()));
        await TidyAsync(TidyPreviewKind.Import);
        var items = await Svc.GetNeedsAttentionAsync();
        Assert.Equal(2, items.Count(i => i.Reason == Reasons.NotAGameFileText));
        Assert.True(Has("GameCube/D.iso"));
        Assert.DoesNotContain(items, i => i.FileName == "disc.zip" && i.Reason == Reasons.NotAGameFileText);
    }

    [Fact]
    public async Task A_disc_already_in_the_folder_is_never_replaced_by_one_from_an_archive()
    {
        var mine = Disc.Iso(0x4000, 0x55);
        Put("GameCube/Same.iso", mine);
        Zip("Import/Same.zip", ("Same.iso", Disc.Iso(0x4000, 0x66)));
        await TidyAsync(TidyPreviewKind.Import);
        Assert.Equal(mine, File.ReadAllBytes(P("GameCube/Same.iso")));
        Assert.True(Has("Needs attention/Same.zip"));
    }

    [Fact]
    public async Task A_name_taken_by_a_different_disc_goes_to_Needs_attention_without_overwriting()
    {
        Put("GameCube/Same.iso", Disc.Iso(0x4000, 0x55));
        Put("Import/Same.iso", Disc.Iso(0x4000, 0x66));
        await TidyAsync(TidyPreviewKind.Import);
        Assert.True(Has("Needs attention/Same.iso"));
        Assert.Equal(Disc.Iso(0x4000, 0x55), File.ReadAllBytes(P("GameCube/Same.iso")));
    }

    [Fact]
    public async Task The_disc_can_be_named_by_a_person_from_Needs_attention()
    {
        Put("Import/Wii Game.iso", Disc.WiiIso());
        await TidyAsync(TidyPreviewKind.Import);
        var item = await OneAttentionAsync("Wii Game.iso");
        Assert.Contains(("gc", "GameCube"), GameTidyService.IdentifySystems);
        var preview = await Svc.PreviewIdentifyAsync(item.Id, "gc", Zelda);
        Assert.NotNull(preview);
        var r = await Svc.IdentifyAsync(item.Id, "gc", Zelda);
        Assert.True(r.Ok, r.Message);
        Assert.True(Has($"GameCube/{Zelda}.iso"));
    }

    [Fact]
    public void Extracting_a_disc_streams_it_and_is_never_over_anything()
    {
        var zip = Zip("a/z.zip", ("Big.iso", Disc.Iso(8 * 1024 * 1024)));
        Directory.CreateDirectory(P("out"));
        var r = TidyConverter.ExtractDisc(zip, P("out/Big.iso"));
        Assert.True(r.Ok);
        Assert.Equal(8 * 1024 * 1024, r.Size);
        Assert.Equal(TidyConverter.FileFingerprint(P("out/Big.iso"))!.Value.Crc, r.Crc);
        File.WriteAllText(P("out/Taken.iso"), "mine");
        var again = TidyConverter.ExtractDisc(zip, P("out/Taken.iso"));
        Assert.False(again.Ok);
        Assert.Equal("mine", File.ReadAllText(P("out/Taken.iso")));
    }
}

public class StandardFoldersTests : TidyTestBase
{
    [Fact]
    public async Task Import_and_Needs_attention_are_made_when_they_are_missing()
    {
        var outcome = await new StandardFolders(RootList).EnsureAsync();
        Assert.Equal(StandardFoldersOutcome.Ready, outcome);
        Assert.True(Directory.Exists(P("Import")));
        Assert.True(Directory.Exists(P("Needs attention")));
    }

    [Fact]
    public async Task Folders_that_exist_in_other_capitals_are_left_alone_and_not_doubled()
    {
        Directory.CreateDirectory(P("import"));
        Directory.CreateDirectory(P("NEEDS ATTENTION"));
        File.WriteAllText(P("import/keep.txt"), "x");
        await new StandardFolders(RootList).EnsureAsync();
        Assert.Equal(["NEEDS ATTENTION", "import"], Directory.GetDirectories(Roms).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
        Assert.True(File.Exists(P("import/keep.txt")));
    }

    [Fact]
    public async Task Only_the_one_missing_folder_is_made()
    {
        Directory.CreateDirectory(P("Needs attention"));
        await new StandardFolders(RootList).EnsureAsync();
        Assert.Equal(["Import", "Needs attention"], Directory.GetDirectories(Roms).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_boxs_own_games_folder_and_a_read_only_network_folder_are_never_written()
    {
        RootList.List.Clear();
        RootList.List.Add(new TidyRoot(TidyRoot.BoxId, "This box", BoxDir, true));
        RootList.List.Add(new TidyRoot("folder-1", "Media", Roms, false));
        var outcome = await new StandardFolders(RootList).EnsureAsync();
        Assert.Equal(StandardFoldersOutcome.NothingToDo, outcome);
        Assert.Empty(Directory.GetFileSystemEntries(BoxDir));
        Assert.Empty(Directory.GetFileSystemEntries(Roms));
    }

    [Fact]
    public async Task A_share_that_is_not_there_is_not_an_error_and_is_tried_again_later()
    {
        RootList.List.Clear();
        RootList.List.Add(new TidyRoot("folder-1", "Media", Roms, false, Offline: true));
        Assert.Equal(StandardFoldersOutcome.TryLater, await new StandardFolders(RootList).EnsureAsync());
        RootList.List.Clear();
        RootList.List.Add(new TidyRoot("folder-1", "Media", Path.Combine(Tmp.FullName, "gone"), true));
        Assert.Equal(StandardFoldersOutcome.TryLater, await new StandardFolders(RootList).EnsureAsync());
        Assert.False(Directory.Exists(Path.Combine(Tmp.FullName, "gone")));
    }

    [Fact]
    public async Task A_source_that_throws_does_not_crash_anything()
    {
        Assert.Equal(StandardFoldersOutcome.TryLater, await new StandardFolders(new ThrowingRoots()).EnsureAsync());
    }

    private sealed class ThrowingRoots : ITidyRootSource
    {
        public Task<IReadOnlyList<TidyRoot>> ListAsync(CancellationToken ct = default) => throw new IOException("share gone");
    }

    [Fact]
    public async Task A_folder_that_refuses_writes_is_not_an_error()
    {
        if (!OperatingSystem.IsLinux() || Environment.UserName == "root")
        {
            return;
        }

        var locked = Path.Combine(Tmp.FullName, "locked");
        Directory.CreateDirectory(locked);
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            RootList.List.Clear();
            RootList.List.Add(new TidyRoot("folder-1", "Media", locked, true));
            Assert.Equal(StandardFoldersOutcome.TryLater, await new StandardFolders(RootList).EnsureAsync());
            Assert.Empty(Directory.GetFileSystemEntries(locked));
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task The_start_up_task_tries_again_until_the_share_answers_then_stops()
    {
        var roots = new FakeTidyRoots();
        roots.List.Add(new TidyRoot("folder-1", "Media", Roms, false, Offline: true));
        var startup = new StandardFoldersStartup(new StandardFolders(roots)) { FirstDelay = TimeSpan.Zero, RetryEvery = TimeSpan.FromMilliseconds(20), Tries = 50 };
        await startup.StartAsync(CancellationToken.None);
        await Task.Delay(100);
        Assert.False(Directory.Exists(P("Import")));
        roots.List.Clear();
        roots.List.Add(new TidyRoot("folder-1", "Media", Roms, true));
        for (var i = 0; i < 100 && !Directory.Exists(P("Needs attention")); i++)
        {
            await Task.Delay(50);
        }

        Assert.True(Directory.Exists(P("Import")));
        Assert.True(Directory.Exists(P("Needs attention")));
        await startup.StopAsync(CancellationToken.None);
    }
}
