using Couchbox.Launcher.Apps;
using Xunit;

namespace Couchbox.Tests;

public class TidyNeedsAttentionTests : TidyTestBase
{
    [Fact]
    public async Task Every_reason_shows_and_only_the_actions_that_fit_it()
    {
        Put("a/Samsara Naga.nes", new byte[40]);                       // name only
        Put("a/zzz nothing.nes", new byte[40]);                        // could not identify
        PutText("a/page.zip", "<html>");                               // not a game file
        Zip("a/pack.zip", ("1.nes", new byte[9]), ("2.sfc", new byte[9])); // more than one game
        Put("a/x.sfc", Rom("snes", TriStar));
        Zip("b/y.zip", ("y.sfc", Rom("snes", TriStar)));               // duplicate
        SevenZip("c/s.7z", "Tri-Star (USA) (Unl).sfc", Rom("snes", Super8)); // converted
        await TidyAsync();
        var items = (await Svc.GetNeedsAttentionAsync()).ToDictionary(i => i.FileName);

        Assert.Equal("Matched by name only (Samsara Naga (Japan))", items["Samsara Naga.nes"].Reason);
        Assert.Equal([AttentionAction.Confirm, AttentionAction.Identify, AttentionAction.PutBack], items["Samsara Naga.nes"].Actions);
        Assert.Equal("Couldn't identify", items["zzz nothing.nes"].Reason);
        Assert.Equal([AttentionAction.Identify, AttentionAction.PutBack], items["zzz nothing.nes"].Actions);
        Assert.Equal("Not a game file", items["page.zip"].Reason);
        Assert.Equal([AttentionAction.PutBack], items["page.zip"].Actions);
        Assert.Equal("More than one game inside", items["pack.zip"].Reason);
        Assert.Equal([AttentionAction.PutBack], items["pack.zip"].Actions);
        Assert.Equal($"Duplicate of {TriStar} (kept the .zip copy)", items["x.sfc"].Reason);
        Assert.Equal([AttentionAction.KeepThisCopy, AttentionAction.PutBack], items["x.sfc"].Actions);
        Assert.Equal("Converted to .zip, original kept", items["s.7z"].Reason);
        Assert.Equal([AttentionAction.PutBack], items["s.7z"].Actions);
        Assert.Equal(6, (await Svc.GetStatusAsync(includeImport: false)).NeedsAttentionCount);
    }

    [Fact]
    public async Task A_file_with_no_record_is_Couldnt_identify_and_can_only_be_identified()
    {
        Put("Needs attention/mystery.nes", new byte[40]);
        var item = Assert.Single(await Svc.GetNeedsAttentionAsync());
        Assert.Equal("Couldn't identify", item.Reason);
        Assert.Equal([AttentionAction.Identify], item.Actions);
    }

    [Fact]
    public async Task Put_back_returns_the_file_with_no_overwrite_and_can_be_undone()
    {
        Put("from/here/Samsara Naga.nes", new byte[40]);
        await TidyAsync();
        var item = await OneAttentionAsync("Samsara Naga.nes");
        PutText("from/here/Samsara Naga.nes", "someone's new file");
        var blocked = await Svc.PutBackAsync(item.Id);
        Assert.False(blocked.Ok);
        Assert.Equal("someone's new file", File.ReadAllText(P("from/here/Samsara Naga.nes")));
        Assert.True(Has("Needs attention/Samsara Naga.nes"));

        File.Delete(P("from/here/Samsara Naga.nes"));
        Directory.Delete(P("from"), true);
        var ok = await Svc.PutBackAsync((await OneAttentionAsync("Samsara Naga.nes")).Id);
        Assert.True(ok.Ok, ok.Message);
        Assert.True(Has("from/here/Samsara Naga.nes"));
        Assert.Contains("put 1 file back", Svc.UndoList()[0].Summary);
        Assert.True((await Svc.UndoAsync(ok.RunId!)).Ok);
        Assert.True(Has("Needs attention/Samsara Naga.nes"));
    }

    [Fact]
    public async Task Confirm_files_a_name_only_match_and_remembers_it()
    {
        var bytes = new byte[] { 9, 9, 9, 9 };
        Put("a/Samsara Naga.nes", bytes);
        await TidyAsync();
        var r = await Svc.ConfirmAsync((await OneAttentionAsync("Samsara Naga.nes")).Id);
        Assert.True(r.Ok, r.Message);
        Assert.True(Has("NES/Samsara Naga (Japan).nes"));
        Assert.Contains("Samsara Naga (Japan)", File.ReadAllText(Games.IdentifiedFile));

        // Even after an undo, the same file is not asked about again.
        await Svc.UndoAsync(r.RunId!);
        File.Delete(P("Needs attention/Samsara Naga.nes"));
        Put("elsewhere/other-name.nes", bytes);
        await TidyAsync();
        Assert.True(Has("NES/Samsara Naga (Japan).nes"));
    }

    [Fact]
    public async Task Identify_searches_the_shipped_list_previews_the_move_and_files_the_game()
    {
        Put("a/zzz nothing.nes", Rom("nes", BoxBoy));
        Put("a/another.nes", new byte[30]);
        await TidyAsync();
        // The first is identified by content; only the second needs naming.
        var item = await OneAttentionAsync("another.nes");
        Assert.Contains(BoxBoy, GameTidyService.SearchGames("nes", "box boy"));
        Assert.Equal(["nes", "snes", "n64", "gc"], GameTidyService.IdentifySystems.Select(s => s.Id));

        var preview = await Svc.PreviewIdentifyAsync(item.Id, "nes", Memory);
        Assert.Equal("Needs attention/another.nes", preview!.From);
        Assert.Equal($"NES/{Memory}.nes", preview.To);
        Assert.False((await Svc.IdentifyAsync(item.Id, "snes", TriStar)).Ok);
        Assert.False((await Svc.IdentifyAsync(item.Id, "nes", "Not A Real Game")).Ok);
        Assert.True(Has("Needs attention/another.nes"));

        var ok = await Svc.IdentifyAsync(item.Id, "nes", Memory);
        Assert.True(ok.Ok, ok.Message);
        Assert.True(Has($"NES/{Memory}.nes"));
        Assert.True((await Svc.UndoAsync(ok.RunId!)).Ok);
        Assert.True(Has("Needs attention/another.nes"));
    }

    [Fact]
    public async Task One_file_actions_wait_while_a_newer_run_exists()
    {
        Put("a/Samsara Naga.nes", new byte[40]);
        await TidyAsync();
        Put("b.nes", Rom("nes", BoxBoy));
        await TidyAsync();
        var item = await OneAttentionAsync("Samsara Naga.nes");
        Assert.Empty(item.Actions);
        Assert.Equal("Undo the newer tidy-up first", item.Blocked);
        Assert.False((await Svc.PutBackAsync(item.Id)).Ok);
    }

    [Fact]
    public async Task A_one_file_action_does_not_block_other_files_of_the_same_tidy_up()
    {
        Put("a/Samsara Naga.nes", new byte[40]);
        PutText("a/page.zip", "<html>");
        Put("a/zzz nothing.nes", new byte[40]);
        await TidyAsync();
        var first = await OneAttentionAsync("Samsara Naga.nes");
        var confirmed = await Svc.ConfirmAsync(first.Id);
        Assert.True(confirmed.Ok, confirmed.Message);

        var second = await OneAttentionAsync("page.zip");
        Assert.Null(second.Blocked);
        Assert.Contains(AttentionAction.PutBack, second.Actions);
        var back = await Svc.PutBackAsync(second.Id);
        Assert.True(back.Ok, back.Message);
        Assert.True(Has("a/page.zip"));

        // A new full tidy-up blocks what is left of the older ones as before.
        Put("b.nes", Rom("nes", BoxBoy));
        await TidyAsync();
        var left = await OneAttentionAsync("zzz nothing.nes");
        Assert.Equal("Undo the newer tidy-up first", left.Blocked);
        Assert.Empty(left.Actions);
    }
}

public class TidyArcadeTests : TidyTestBase
{
    private static byte[] Chips(int seed) => Forge(300, "DEADBEEF", seed);

    private void MarksZips(bool withParent = false)
    {
        foreach (var n in new[] { "aliensu", "altbeast", "avsp", "ddsomu", "ddtodu", "goldnaxe", "tmnt2", "tmntua" })
        {
            Zip($"DataBackup/{n}.zip", ("epr-1234.bin", Chips(n.Length)), ("epr-5678.bin", Chips(n.Length + 1)));
        }

        Zip("DataBackup/mslug6.zip", ("ax3201p01.fmem1", Chips(3)));
        Zip("DataBackup/dungdrag.zip", ("dd.bin", Chips(4)), ("dd.u5", Chips(5)));
        PutText("DataBackup/xmen.zip", "<!DOCTYPE html><title>Just a moment...</title>");
        if (withParent)
        {
            Zip("DataBackup/aliens.zip", ("epr-1.bin", Chips(6)));
        }
    }

    [Fact]
    public async Task Marks_arcade_zips_are_sorted_exactly_as_expected_and_never_renamed()
    {
        MarksZips();
        var p = await PreviewAsync();
        Assert.Equal(4, p.Moved);
        Assert.Equal(7, p.NeedsAttention);
        await Svc.ApplyAsync(p.Id);

        foreach (var n in new[] { "altbeast", "avsp", "goldnaxe", "tmnt2" })
        {
            Assert.True(Has($"Arcade/{n}.zip"), n);
        }

        foreach (var (n, parent) in new[] { ("aliensu", "aliens"), ("ddsomu", "ddsom"), ("ddtodu", "ddtod"), ("tmntua", "tmnt") })
        {
            Assert.True(Has($"Needs attention/{n}.zip"), n);
            var item = await OneAttentionAsync($"{n}.zip");
            Assert.Equal($"Needs {parent}.zip, which isn't in your library", item.Reason);
            Assert.Equal([AttentionAction.PutBack], item.Actions);
        }

        Assert.Equal("Not a game file", (await OneAttentionAsync("xmen.zip")).Reason);
        Assert.Equal([AttentionAction.PutBack], (await OneAttentionAsync("xmen.zip")).Actions);
        foreach (var n in new[] { "mslug6", "dungdrag" })
        {
            var item = await OneAttentionAsync($"{n}.zip");
            Assert.Equal("Not a game Couchbox can play", item.Reason);
            Assert.Equal([AttentionAction.PutBack], item.Actions);
        }
    }

    [Fact]
    public async Task With_the_parent_zip_in_the_library_the_clone_and_the_parent_both_go_to_Arcade()
    {
        MarksZips(withParent: true);
        await TidyAsync();
        Assert.True(Has("Arcade/aliensu.zip"));
        Assert.True(Has("Arcade/aliens.zip"));
        Assert.True(Has("Needs attention/ddsomu.zip"));
    }

    [Fact]
    public async Task A_parent_that_is_already_in_another_folder_of_the_library_counts_whatever_its_capitals()
    {
        Zip("somewhere/ALIENS.ZIP", ("epr-1.bin", Chips(1)));
        Zip("elsewhere/aliensu.zip", ("epr-2.bin", Chips(2)));
        await TidyAsync();
        Assert.True(Has("Arcade/ALIENS.ZIP"));
        Assert.True(Has("Arcade/aliensu.zip"));
    }

    [Fact]
    public async Task Arcade_folders_follow_the_style_and_a_BIOS_zip_is_filed_too_and_saves_are_left_alone()
    {
        Zip("x/neogeo.zip", ("sp-s2.sp1", Chips(1)));
        Zip("x/samsho.zip", ("045-p1.bin", Chips(2)));
        Save("samsho.srm");
        Svc.SaveSettings(new TidySettings(TidyStyle.EsDe, true));
        var r = await TidyAsync();
        Assert.True(Has("mame/neogeo.zip"));
        Assert.True(Has("mame/samsho.zip"));
        Assert.True(HasSave("samsho.srm"));
        await Svc.UndoAsync(r.RunId!);
        Svc.SaveSettings(new TidySettings(TidyStyle.Plain, true));
        await TidyAsync();
        Assert.True(Has("Arcade/samsho.zip"));
    }

    [Fact]
    public async Task An_arcade_7z_is_left_exactly_where_it_is_and_an_arcade_zip_already_in_place_is_tidy()
    {
        Put("x/altbeast.7z", SevenZipWriter.Store("epr-1.bin", Chips(9)));
        Zip("Arcade/goldnaxe.zip", ("epr-1.bin", Chips(8)));
        var p = await PreviewAsync();
        Assert.True(p.NothingToDo);
        Assert.Equal(1, p.AlreadyTidy);
        Assert.True(Has("x/altbeast.7z"));
    }

    [Fact]
    public async Task Put_back_returns_an_arcade_zip_that_was_waiting_for_its_parent()
    {
        Zip("DataBackup/aliensu.zip", ("epr-1.bin", Chips(1)));
        await TidyAsync();
        var ok = await Svc.PutBackAsync((await OneAttentionAsync("aliensu.zip")).Id);
        Assert.True(ok.Ok);
        Assert.True(Has("DataBackup/aliensu.zip"));
    }
}

public class TidyImportTests : TidyTestBase
{
    [Fact]
    public async Task The_scanner_does_not_show_Import_Needs_attention_or_the_log_folder_as_games_but_looks_in_the_same_names_deeper_down()
    {
        Put("Import/a.nes", [1]);
        Put("import/b.nes", [1]);
        Put("Needs attention/c.nes", [1]);
        Put(".couchbox-tidy/d.nes", [1]);
        Put("nes/Import/e.nes", [1]);
        Put("nes/f.nes", [1]);
        var scan = await GameScanner.ScanAsync(Roms, Systems);
        Assert.Equal(["e", "f"], scan.Games.Select(g => g.Title).Order());
    }

    [Fact]
    public async Task Tidy_up_leaves_Import_and_Needs_attention_alone()
    {
        Put("Import/a.nes", Rom("nes", BoxBoy));
        Put("Needs attention/b.nes", Rom("nes", Memory));
        var p = await PreviewAsync();
        Assert.True(p.NothingToDo);
    }

    [Fact]
    public async Task Import_counts_new_games_when_asked_hints_and_unsupported_folders_are_reported()
    {
        Put("Import/loose.nes", Rom("nes", BoxBoy));
        Zip("Import/snes/x.zip", ("x.sfc", Rom("snes", TriStar)));
        Put("Import/wii/game.iso", [1, 2]);
        Put("Import/wii/more/other.bin", [1, 2]);
        PutText("Import/readme.txt", "hi");
        var status = await Svc.GetStatusAsync();
        Assert.Equal(2, status.ImportCount);
        var wii = Assert.Single(status.ImportUnsupported);
        Assert.Equal("wii", wii.Name);
        Assert.Equal(2, wii.Files);
    }

    [Fact]
    public async Task Import_previews_first_files_only_on_OK_leaves_unsupported_folders_and_is_one_undoable_run()
    {
        Put("import/loose.nes", Rom("nes", BoxBoy));
        Zip("import/sfc/x.zip", ("x.sfc", Rom("snes", TriStar)));
        Put("import/nes/Samsara Naga.nes", new byte[20]);
        PutText("import/wii/disc.wbfs", "x");
        PutText("import/psx/game.cue", "x");
        var p = await PreviewAsync(TidyPreviewKind.Import);
        Assert.Equal(TidyPreviewKind.Import, p.Kind);
        Assert.Equal(2, p.Moved);
        Assert.Equal(1, p.NeedsAttention);
        Assert.Equal(["psx", "wii"], p.Unsupported.Select(u => u.Name).Order());
        Assert.True(Has("import/loose.nes"));

        var r = await Svc.ApplyAsync(p.Id);
        Assert.True(Has($"NES/{BoxBoy}.nes"));
        Assert.True(Has($"SNES/{TriStar}.zip"));
        Assert.True(Has("Needs attention/Samsara Naga.nes"));
        Assert.True(Has("import/wii/disc.wbfs"));
        Assert.True(Has("import/psx/game.cue"));
        Assert.Contains("filed 2 games from Import", Svc.UndoList()[0].Summary);
        Assert.Equal("Matched by name only (Samsara Naga (Japan))", (await OneAttentionAsync("Samsara Naga.nes")).Reason);

        Assert.True((await Svc.UndoAsync(r.RunId!)).Ok);
        Assert.True(Has("import/loose.nes"));
        Assert.True(Has("import/sfc/x.zip"));
        Assert.True(Has("import/nes/Samsara Naga.nes"));
    }

    [Fact]
    public async Task A_hint_never_overrides_a_content_match_and_Import_itself_is_never_offered_for_removal()
    {
        Put("Import/snes/really-nes.nes", Rom("nes", BoxBoy));
        PutText("Import/nes/fake.zip", "<html>");
        var r = await TidyAsync(TidyPreviewKind.Import);
        Assert.True(Has($"NES/{BoxBoy}.nes"));
        Assert.Equal("Not a game file", (await OneAttentionAsync("fake.zip")).Reason);
        Assert.DoesNotContain("Import", r.EmptyFolders?.Folders ?? []);
        Assert.True(Directory.Exists(P("Import")));
    }

    [Fact]
    public async Task An_imported_copy_of_a_game_the_library_has_follows_the_duplicate_rules()
    {
        Put($"NES/{BoxBoy}.nes", Rom("nes", BoxBoy));
        Zip("Import/new.zip", ("n.nes", Rom("nes", BoxBoy)));
        var r = await TidyAsync(TidyPreviewKind.Import);
        // Compressed copies are preferred: the zip is filed and the loose copy goes to Needs attention.
        Assert.True(Has($"NES/{BoxBoy}.zip"));
        Assert.True(Has($"Needs attention/{BoxBoy}.nes"));
        Assert.True(Has("Needs attention") && !Has("Import/new.zip"));
        Assert.Equal(1, r.Moved);
    }

    [Fact]
    public async Task The_import_arcade_zips_find_their_parent_in_the_library()
    {
        Zip("Arcade/aliens.zip", ("a.bin", Forge(100, "DEADBEEF")));
        Zip("Import/mame/aliensu.zip", ("b.bin", Forge(100, "DEADBEEF", 2)));
        await TidyAsync(TidyPreviewKind.Import);
        Assert.True(Has("Arcade/aliensu.zip"));
    }
}
