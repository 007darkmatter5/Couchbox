using System.Text.Json;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Apps;
using Xunit;

namespace Couchbox.Tests;

public class TidyPresetTests : TidyTestBase
{
    [Fact]
    public async Task Couchbox_style_files_a_game_by_its_list_name_under_a_friendly_system_folder()
    {
        Put("nes/smb.nes", Rom("nes", BoxBoy));
        var p = await PreviewAsync();
        Assert.Equal(1, p.Moved);
        Assert.Equal("nes/smb.nes", p.Groups.Single(g => g.Id == "moved").Rows.Single().From);
        Assert.Equal($"NES/{BoxBoy}.nes", p.Groups.Single(g => g.Id == "moved").Rows.Single().To);
        Assert.True(Has("nes/smb.nes"));

        var r = await Svc.ApplyAsync(p.Id);
        Assert.Equal(TidyOutcome.Done, r.Outcome);
        Assert.Equal(1, r.Moved);
        Assert.True(Has($"NES/{BoxBoy}.nes"));
        Assert.False(Has("nes/smb.nes"));
        Assert.StartsWith("Done. 1 game tidied", r.Message);
    }

    [Fact]
    public async Task Es_de_style_uses_lower_case_system_folders_and_keeps_the_full_name()
    {
        Svc.SaveSettings(new TidySettings(TidyStyle.EsDe, true));
        Put("x/a.sfc", Rom("snes", TriStar));
        Assert.Equal(TidyOutcome.Done, (await TidyAsync()).Outcome);
        Assert.True(Has($"snes/{TriStar}.sfc"));
    }

    [Fact]
    public async Task Plain_names_drop_the_region_but_keep_other_tags()
    {
        Svc.SaveSettings(new TidySettings(TidyStyle.Plain, true));
        Put("a.nes", Rom("nes", BoxBoy));
        Put("b.sfc", Rom("snes", TriStar));
        await TidyAsync();
        Assert.True(Has("NES/Box Boy (Aftermarket) (Unl).nes"));
        Assert.True(Has("SNES/Tri-Star (Unl).sfc"));
    }

    [Fact]
    public async Task Plain_names_that_would_clash_both_keep_their_region_and_the_preview_says_so()
    {
        Svc.SaveSettings(new TidySettings(TidyStyle.Plain, true));
        Put("a.nes", Rom("nes", "Lode Runner (Japan)"));
        Put("b.nes", Rom("nes", "Lode Runner (USA)"));
        var p = await PreviewAsync();
        Assert.Contains(p.Notes, n => n.Contains("keep"));
        await Svc.ApplyAsync(p.Id);
        Assert.True(Has("NES/Lode Runner (Japan).nes"));
        Assert.True(Has("NES/Lode Runner (USA).nes"));
    }

    [Fact]
    public async Task A_zip_stays_a_zip_and_an_smc_stays_an_smc()
    {
        Zip("junk/x.zip", ("whatever.sfc", Rom("snes", TriStar)));
        Put("junk/y.smc", Rom("snes", Super8));
        await TidyAsync();
        Assert.True(Has($"SNES/{TriStar}.zip"));
        Assert.True(Has($"SNES/{Super8}.smc"));
    }

    [Fact]
    public async Task Files_already_in_place_are_counted_as_tidy_and_a_second_run_has_nothing_to_do()
    {
        Put($"NES/{BoxBoy}.nes", Rom("nes", BoxBoy));
        Put("loose.nes", Rom("nes", Memory));
        await TidyAsync();
        var again = await PreviewAsync();
        Assert.Equal(2, again.AlreadyTidy);
        Assert.True(again.NothingToDo);
        Assert.False(again.CanApply);
    }

    [Fact]
    public async Task A_system_folder_with_other_capitals_is_renamed_in_two_steps_and_undo_puts_the_capitals_back()
    {
        Put("Snes/a.sfc", Rom("snes", TriStar));
        var r = await TidyAsync();
        var folders = Directory.GetDirectories(Roms).Select(Path.GetFileName).ToList();
        Assert.Contains("SNES", folders);
        Assert.DoesNotContain("Snes", folders);
        Assert.True(Has($"SNES/{TriStar}.sfc"));
        Assert.Contains(File.ReadAllLines(Path.Combine(Games.RunsDir, r.RunId + ".jsonl")), l => l.Contains("folder-case"));
        Assert.False(Directory.GetDirectories(Roms).Any(d => Path.GetFileName(d).StartsWith(".couchbox-tidy-")));

        var undo = await Svc.UndoAsync(r.RunId!);
        Assert.True(undo.Ok, undo.Message);
        Assert.Contains("Snes", Directory.GetDirectories(Roms).Select(Path.GetFileName));
        Assert.True(Has("Snes/a.sfc"));
    }

    [Fact]
    public async Task A_game_whose_name_only_differs_in_capitals_is_renamed_through_a_temporary_name()
    {
        Put($"NES/{BoxBoy.ToLowerInvariant()}.nes", Rom("nes", BoxBoy));
        var r = await TidyAsync();
        Assert.Contains($"{BoxBoy}.nes", Directory.GetFiles(P("NES")).Select(Path.GetFileName));
        Assert.Equal(1, r.Moved);
        Assert.Single(Directory.GetFiles(P("NES")));
    }

    [Fact]
    public void The_settings_default_to_Couchbox_style_with_compressed_copies_preferred_and_survive_a_damaged_file()
    {
        var store = new TidySettingsStore(Games);
        Assert.Equal(new TidySettings(TidyStyle.Couchbox, true), store.Load());
        Assert.True(store.Save(new TidySettings(TidyStyle.Plain, false)));
        Assert.Equal(new TidySettings(TidyStyle.Plain, false), store.Load());
        File.WriteAllText(Games.TidyFile, "{not json");
        Assert.Equal(TidySettings.Default, store.Load());
        Assert.StartsWith(Games.ConfigDir, Games.TidyFile);
        Assert.StartsWith(Games.TidyDir, Games.RunsDir);
    }

    [Fact]
    public async Task Names_use_only_characters_a_Windows_PC_can_open()
    {
        Assert.Equal("Cool - Game_ Part 2", TidyNames.WindowsSafe("Cool: Game? Part 2"));
        Assert.Equal("A - B", TidyNames.WindowsSafe("A: B"));
        Assert.Equal("A_B_C", TidyNames.WindowsSafe("A<B>C"));
        Assert.Equal("Name", TidyNames.WindowsSafe("Name. "));
        await Task.CompletedTask;
    }
}

public class TidyDuplicateTests : TidyTestBase
{
    [Fact]
    public async Task With_prefer_compressed_on_the_zip_stays_and_the_loose_copy_goes_to_Needs_attention_with_its_reason()
    {
        Put("a/x.sfc", Rom("snes", TriStar));
        Zip("b/y.zip", ("y.sfc", Rom("snes", TriStar)));
        var p = await PreviewAsync();
        Assert.Equal($"Duplicate of {TriStar} (kept the .zip copy)", RowReasons(p).Single());
        await Svc.ApplyAsync(p.Id);
        Assert.True(Has($"SNES/{TriStar}.zip"));
        Assert.False(Has($"SNES/{TriStar}.sfc"));
        Assert.True(Has("Needs attention/x.sfc"));
    }

    [Fact]
    public async Task With_prefer_compressed_off_the_loose_copy_stays()
    {
        Svc.SaveSettings(new TidySettings(TidyStyle.Couchbox, false));
        Put("a/x.sfc", Rom("snes", TriStar));
        Zip("b/y.zip", ("y.sfc", Rom("snes", TriStar)));
        var p = await PreviewAsync();
        Assert.Equal($"Duplicate of {TriStar} (kept the .sfc copy)", RowReasons(p).Single());
        await Svc.ApplyAsync(p.Id);
        Assert.True(Has($"SNES/{TriStar}.sfc"));
        Assert.True(Has("Needs attention/y.zip"));
    }

    [Fact]
    public async Task A_zip_stays_over_a_7z_and_the_7z_is_not_converted()
    {
        SevenZip("a/x.7z", "x.sfc", Rom("snes", TriStar));
        Zip("b/y.zip", ("y.sfc", Rom("snes", TriStar)));
        var p = await PreviewAsync();
        Assert.Equal(0, p.Converted);
        await Svc.ApplyAsync(p.Id);
        Assert.True(Has($"SNES/{TriStar}.zip"));
        Assert.True(Has("Needs attention/x.7z"));
        Assert.False(Has("a/x.7z"));
    }

    [Fact]
    public async Task Two_identical_zips_are_still_duplicates_one_stays()
    {
        Zip("a/one.zip", ("g.sfc", Rom("snes", TriStar)));
        Zip("b/two.zip", ("g.sfc", Rom("snes", TriStar)));
        var p = await PreviewAsync();
        Assert.Equal($"Duplicate of {TriStar} (kept the other copy)", RowReasons(p).Single());
        await Svc.ApplyAsync(p.Id);
        Assert.True(Has($"SNES/{TriStar}.zip"));
        Assert.True(Has("Needs attention/two.zip"));
    }

    [Fact]
    public async Task Keep_this_copy_instead_is_refused_when_both_copies_have_saves_and_nothing_moves()
    {
        Put("a/x.sfc", Rom("snes", TriStar));
        Zip("b/y.zip", ("y.sfc", Rom("snes", TriStar)));
        Directory.CreateDirectory(Apps.SavesDir);
        File.WriteAllText(Path.Combine(Apps.SavesDir, "x.srm"), "mine");
        File.WriteAllText(Path.Combine(Apps.SavesDir, TriStar + ".srm"), "kept copy's");
        await TidyAsync();
        var item = await OneAttentionAsync("x.sfc");
        var result = await Svc.KeepThisCopyAsync(item.Id);
        Assert.False(result.Ok);
        Assert.Equal("Both copies have saves with the same name, so they can't be swapped. Couchbox didn't move anything.", result.Message);
        Assert.True(Has("Needs attention/x.sfc"));
        Assert.True(Has($"SNES/{TriStar}.zip"));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Apps.SavesDir, "x.srm")));
        Assert.Equal("kept copy's", File.ReadAllText(Path.Combine(Apps.SavesDir, TriStar + ".srm")));
    }

    [Fact]
    public async Task Keep_this_copy_instead_moves_the_save_of_the_Needs_attention_copy_and_undo_restores_it()
    {
        Put("a/x.sfc", Rom("snes", TriStar));
        Zip("b/y.zip", ("y.sfc", Rom("snes", TriStar)));
        Directory.CreateDirectory(Apps.SavesDir);
        File.WriteAllText(Path.Combine(Apps.SavesDir, "x.srm"), "mine");
        await TidyAsync();
        var item = await OneAttentionAsync("x.sfc");
        var result = await Svc.KeepThisCopyAsync(item.Id);
        Assert.True(result.Ok, result.Message);
        Assert.True(Has($"SNES/{TriStar}.sfc"));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Apps.SavesDir, TriStar + ".srm")));
        Assert.False(File.Exists(Path.Combine(Apps.SavesDir, "x.srm")));

        Assert.True((await Svc.UndoAsync(result.RunId!)).Ok);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Apps.SavesDir, "x.srm")));
        Assert.False(File.Exists(Path.Combine(Apps.SavesDir, TriStar + ".srm")));
    }

    [Fact]
    public async Task Keep_this_copy_instead_swaps_the_two_and_can_be_undone()
    {
        Put("a/x.sfc", Rom("snes", TriStar));
        Zip("b/y.zip", ("y.sfc", Rom("snes", TriStar)));
        await TidyAsync();
        var item = await OneAttentionAsync("x.sfc");
        Assert.Equal([AttentionAction.KeepThisCopy, AttentionAction.PutBack], item.Actions);
        var result = await Svc.KeepThisCopyAsync(item.Id);
        Assert.True(result.Ok, result.Message);
        Assert.True(Has($"SNES/{TriStar}.sfc"));
        Assert.True(Has($"Needs attention/{TriStar}.zip"));
        Assert.False(Has($"SNES/{TriStar}.zip"));
        var swapped = await OneAttentionAsync($"{TriStar}.zip");
        Assert.Equal($"Duplicate of {TriStar} (kept the .sfc copy)", swapped.Reason);

        Assert.True((await Svc.UndoAsync(result.RunId!)).Ok);
        Assert.True(Has($"SNES/{TriStar}.zip"));
        Assert.True(Has("Needs attention/x.sfc"));
    }

    [Fact]
    public async Task A_different_game_with_the_same_name_does_not_overwrite_it()
    {
        // A person named a different file as this game: same target name, different content.
        var other = Forge(9000, "00000001", 9);
        Put("o.sfc", other);
        new IdentifiedStore(Games).Add(new IdentifiedGame(other.Length, Crc32Util.Hex(Crc32Util.Of(other)), "snes", TriStar));
        Put("real.sfc", Rom("snes", TriStar));
        var p = await PreviewAsync();
        Assert.Equal(Reasons.TargetTakenText, RowReasons(p).Single());
        await Svc.ApplyAsync(p.Id);
        Assert.Equal(Rom("snes", TriStar), File.ReadAllBytes(P($"SNES/{TriStar}.sfc")));
        Assert.True(Has("Needs attention/o.sfc"));
    }
}

public class TidyConvertTests : TidyTestBase
{
    [Fact]
    public async Task A_7z_is_converted_to_a_zip_with_the_same_files_and_the_original_is_kept_in_Needs_attention()
    {
        var rom = Rom("snes", TriStar);
        SevenZip("old/x.7z", "Tri-Star (USA) (Unl).sfc", rom);
        var p = await PreviewAsync();
        Assert.Equal(1, p.Converted);
        Assert.Equal(0, p.NeedsAttention);
        var r = await Svc.ApplyAsync(p.Id);
        Assert.Equal(1, r.Converted);
        Assert.Contains("1 converted to .zip", r.Message);
        Assert.True(Has("Needs attention/x.7z"));
        Assert.False(Has("old/x.7z"));
        using var zip = System.IO.Compression.ZipFile.OpenRead(P($"SNES/{TriStar}.zip"));
        var entry = Assert.Single(zip.Entries);
        Assert.Equal("Tri-Star (USA) (Unl).sfc", entry.FullName);
        using var s = entry.Open();
        var ms = new MemoryStream();
        s.CopyTo(ms);
        Assert.Equal(rom, ms.ToArray());
        Assert.Contains("converted 1 .7z", Svc.UndoList()[0].Summary);
        var item = await OneAttentionAsync("x.7z");
        Assert.Equal(Reasons.ConvertedText, item.Reason);
        Assert.Equal([AttentionAction.PutBack], item.Actions);
    }

    [Fact]
    public async Task Undo_puts_the_7z_back_and_removes_only_the_zip_Couchbox_made()
    {
        SevenZip("old/x.7z", "Tri-Star (USA) (Unl).sfc", Rom("snes", TriStar));
        var r = await TidyAsync();
        var undo = await Svc.UndoAsync(r.RunId!);
        Assert.True(undo.Ok);
        Assert.Equal(0, undo.Skipped);
        Assert.True(Has("old/x.7z"));
        Assert.False(Has($"SNES/{TriStar}.zip"));
    }

    [Fact]
    public async Task Undo_leaves_a_zip_that_was_changed_since_and_says_so()
    {
        SevenZip("old/x.7z", "Tri-Star (USA) (Unl).sfc", Rom("snes", TriStar));
        var r = await TidyAsync();
        File.AppendAllText(P($"SNES/{TriStar}.zip"), "changed");
        var undo = await Svc.UndoAsync(r.RunId!);
        Assert.Equal(1, undo.Skipped);
        Assert.Contains("changed since", undo.Message);
        Assert.True(Has($"SNES/{TriStar}.zip"));
        Assert.True(Has("old/x.7z"));
    }

    [Fact]
    public async Task A_damaged_7z_fails_its_check_the_original_stays_and_the_partial_goes_to_Needs_attention()
    {
        var bytes = SevenZipWriter.Store("Tri-Star (USA) (Unl).sfc", Rom("snes", TriStar));
        bytes[32 + 100] ^= 0xFF;
        Put("old/bad.7z", bytes);
        var r = await TidyAsync();
        Assert.Equal(0, r.Converted);
        Assert.True(Has("old/bad.7z"));
        Assert.False(Has($"SNES/{TriStar}.zip"));
        var item = Assert.Single(await Svc.GetNeedsAttentionAsync());
        Assert.Equal(Reasons.ConversionFailedText, item.Reason);
        Assert.DoesNotContain(Directory.EnumerateFiles(P("SNES"), "*", SearchOption.AllDirectories), f => f.EndsWith(TidyConverter.PartialSuffix));
    }

    [Fact]
    public async Task Putting_a_converted_7z_back_removes_the_zip_and_that_too_can_be_undone()
    {
        SevenZip("old/x.7z", "Tri-Star (USA) (Unl).sfc", Rom("snes", TriStar));
        await TidyAsync();
        var item = await OneAttentionAsync("x.7z");
        var back = await Svc.PutBackAsync(item.Id);
        Assert.True(back.Ok, back.Message);
        Assert.True(Has("old/x.7z"));
        Assert.False(Has($"SNES/{TriStar}.zip"));
        Assert.True((await Svc.UndoAsync(back.RunId!)).Ok);
        Assert.True(Has($"SNES/{TriStar}.zip"));
        Assert.True(Has("Needs attention/x.7z"));
    }
}

public class TidySafetyTests : TidyTestBase
{
    [Fact]
    public async Task A_name_that_appears_between_the_preview_and_the_run_is_never_overwritten()
    {
        Put("a.nes", Rom("nes", BoxBoy));
        var p = await PreviewAsync();
        var theirs = Put($"NES/{BoxBoy}.nes", [1, 2, 3]);
        var r = await Svc.ApplyAsync(p.Id);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(theirs));
        Assert.Equal(1, r.NeedsAttention);
        Assert.True(Has("Needs attention/a.nes"));
        Assert.Equal(Reasons.TargetTakenText, (await OneAttentionAsync("a.nes")).Reason);
    }

    [Fact]
    public async Task The_no_overwrite_rename_works_with_the_kernel_and_with_the_check_then_rename_fallback()
    {
        foreach (var kernel in new[] { true, false })
        {
            NoOverwrite.UseKernelNoReplace = kernel;
            var a = Put($"t{kernel}/a", [1]);
            var b = Put($"t{kernel}/b", [2]);
            Assert.Equal(MoveResult.TargetExists, NoOverwrite.Move(a, b));
            Assert.Equal([2], File.ReadAllBytes(b));
            Assert.Equal(MoveResult.Moved, NoOverwrite.Move(a, a + "2"));
            Assert.Equal(MoveResult.SourceMissing, NoOverwrite.Move(a, a + "3"));
            Directory.CreateDirectory(P($"t{kernel}/d1"));
            Directory.CreateDirectory(P($"t{kernel}/d2"));
            Assert.Equal(MoveResult.TargetExists, NoOverwrite.Move(P($"t{kernel}/d1"), P($"t{kernel}/d2")));
        }
    }

    [Fact]
    public async Task A_read_only_folder_still_previews_but_cannot_be_applied()
    {
        RootList.List[0] = Root with { Writable = false };
        Put("a.nes", Rom("nes", BoxBoy));
        var p = await PreviewAsync();
        Assert.Equal(1, p.Moved);
        Assert.False(p.CanApply);
        Assert.Equal("This Games folder is read-only. Change it to read and write in Settings, Network folders.", p.Blocked);
        var r = await Svc.ApplyAsync(p.Id);
        Assert.Equal(TidyOutcome.ReadOnly, r.Outcome);
        Assert.True(Has("a.nes"));
    }

    [Fact]
    public async Task An_offline_folder_is_skipped_with_a_note()
    {
        RootList.List.Add(new TidyRoot("folder-2", "Other", Path.Combine(Tmp.FullName, "gone"), true, Offline: true));
        Put("a.nes", Rom("nes", BoxBoy));
        var p = await PreviewAsync();
        Assert.Contains("One Games folder is offline and was skipped.", p.Notes);
        Assert.True(p.CanApply);
        var status = await Svc.GetStatusAsync();
        Assert.True(status.Offline);
    }

    [Fact]
    public async Task The_box_folder_is_tidied_too_and_a_box_folder_that_cannot_be_written_is_left_out_with_a_note()
    {
        File.WriteAllBytes(Path.Combine(BoxDir, "z.nes"), Rom("nes", Memory));
        RootList.List.Add(new TidyRoot(TidyRoot.BoxId, "This box", BoxDir, true));
        await TidyAsync();
        Assert.True(File.Exists(Path.Combine(BoxDir, "NES", Memory + ".nes")));

        // An unwritable box folder no longer blocks the network folder: it is left out, with one line.
        File.WriteAllBytes(Path.Combine(BoxDir, "q.nes"), Rom("nes", NinjaMuncher));
        RootList.List[1] = new TidyRoot(TidyRoot.BoxId, "This box", BoxDir, false);
        Put("a.nes", Rom("nes", BoxBoy));
        var p = await PreviewAsync();
        Assert.True(p.CanApply);
        Assert.Null(p.Blocked);
        Assert.Equal(1, p.Moved);
        Assert.Contains("The games on the box itself can't be tidied.", p.Notes);
        var r = await Svc.ApplyAsync(p.Id);
        Assert.Equal(TidyOutcome.Done, r.Outcome);
        Assert.True(Has("NES/" + BoxBoy + ".nes"));
        Assert.True(File.Exists(Path.Combine(BoxDir, "q.nes")));
    }

    [Fact]
    public async Task An_unwritable_box_folder_with_nothing_in_it_says_nothing_and_a_read_only_network_folder_still_blocks()
    {
        RootList.List.Add(new TidyRoot(TidyRoot.BoxId, "This box", BoxDir, false));
        Put("a.nes", Rom("nes", BoxBoy));
        var p = await PreviewAsync();
        Assert.True(p.CanApply);
        Assert.DoesNotContain("The games on the box itself can't be tidied.", p.Notes);

        RootList.List[0] = Root with { Writable = false };
        File.WriteAllBytes(Path.Combine(BoxDir, "q.nes"), Rom("nes", NinjaMuncher));
        var blocked = await PreviewAsync();
        Assert.False(blocked.CanApply);
        Assert.Equal(GameTidyService.ReadOnlyText, blocked.Blocked);
        Assert.Contains("The games on the box itself can't be tidied.", blocked.Notes);
    }

    [Fact]
    public async Task Files_that_are_not_candidates_are_never_touched()
    {
        PutText("notes.txt", "hello");
        PutText("other/boxart/pic.png", "x");
        PutText("other/readme.md", "x");
        Put("a.nes", Rom("nes", BoxBoy));
        await TidyAsync();
        Assert.True(Has("notes.txt"));
        Assert.True(Has("other/boxart/pic.png"));
        Assert.True(Has("other/readme.md"));
    }

    [Fact]
    public async Task Nothing_the_service_logs_names_a_path_a_file_or_a_game()
    {
        Put("secretdir/hidden-name.nes", Rom("nes", BoxBoy));
        PutText("secretdir/Junk Thing.zip", "<html>");
        var r = await TidyAsync();
        await Svc.UndoAsync(r.RunId!);
        Assert.NotEmpty(Logged);
        foreach (var line in Logged)
        {
            Assert.DoesNotContain("secretdir", line);
            Assert.DoesNotContain("hidden-name", line);
            Assert.DoesNotContain("Box Boy", line);
            Assert.DoesNotContain("Junk Thing", line);
            Assert.DoesNotContain(Tmp.FullName, line);
        }
    }

    [Fact]
    public async Task A_run_cannot_start_while_a_game_runs_and_a_second_run_is_told_it_is_busy()
    {
        Put("a.nes", Rom("nes", BoxBoy));
        var p = await PreviewAsync();
        GameRunning = true;
        var refused = await Svc.ApplyAsync(p.Id);
        Assert.Equal(TidyOutcome.Busy, refused.Outcome);
        Assert.True(Has("a.nes"));
        GameRunning = false;
        Assert.True(Gate.TryBegin(() => false));
        Assert.Equal(TidyOutcome.Busy, (await Svc.ApplyAsync(p.Id)).Outcome);
        Gate.End();
        Assert.Equal(TidyOutcome.Done, (await Svc.ApplyAsync(p.Id)).Outcome);
    }
}

public class TidyGamePlayerGateTests : PlayerTestBase
{
    [Fact]
    public async Task A_game_will_not_start_during_a_run_and_the_last_played_highlight_follows_a_move()
    {
        var gate = new TidyGate();
        var player = new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), _ => true,
            new LeaveGameStore(Games), new Couchbox.Launcher.Diagnostics.SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound") }, gate, engines: EngineKit.RetroArch(Apps));
        Assert.True(gate.TryBegin(() => player.IsPlaying));
        Assert.Equal(LaunchOutcome.TidyBusy, await player.LaunchAsync(Rom));
        Assert.False(player.IsPlaying);
        gate.End();
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        Assert.False(gate.TryBegin(() => player.IsPlaying));

        var old = Rom.Path;
        player.Remap(new Dictionary<string, string> { [old] = old + ".moved" });
        Assert.Equal(old + ".moved", player.LastPath);
        Assert.Equal("Tidy-up is working on your games. Try again in a moment.", TidyGate.BusyText);
    }
}
