using System.Text.Json;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Apps;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Pictures and saves follow a game that moves or is renamed.</summary>
public class TidyFollowTests : TidyTestBase
{
    [Fact]
    public async Task Pictures_next_to_the_game_and_in_the_art_folders_move_with_it_and_take_its_new_name()
    {
        Put("nes/smb.nes", Rom("nes", BoxBoy));
        PutText("nes/smb.png", "pic1");
        PutText("nes/boxart/smb.png", "pic2");
        PutText("nes/images/smb-image.jpg", "pic3");
        PutText("nes/covers/SMB.PNG", "pic4");
        PutText("nes/boxart/other.png", "not ours");
        var art = Path.Combine(Games.ArtDir, "nes");
        Directory.CreateDirectory(art);
        File.WriteAllText(Path.Combine(art, "smb.png"), "saved");
        File.WriteAllText(Path.Combine(art, "smb.miss"), "x 1");
        var p = await PreviewAsync();
        Assert.Contains(p.Groups.Single(g => g.Id == "moved").Rows.Single().Notes!, n => n.Contains("picture moves too"));
        await Svc.ApplyAsync(p.Id);
        Assert.Equal("pic1", File.ReadAllText(P($"NES/{BoxBoy}.png")));
        Assert.Equal("pic2", File.ReadAllText(P($"NES/boxart/{BoxBoy}.png")));
        Assert.Equal("pic3", File.ReadAllText(P($"NES/images/{BoxBoy}-image.jpg")));
        Assert.Equal("pic4", File.ReadAllText(P($"NES/covers/{BoxBoy}.PNG")));
        Assert.True(Has("NES/boxart/other.png"));
        Assert.Equal("saved", File.ReadAllText(Path.Combine(art, BoxBoy + ".png")));
        Assert.True(File.Exists(Path.Combine(art, BoxBoy + ".miss")));
        Assert.False(File.Exists(Path.Combine(art, "smb.png")));
    }

    [Fact]
    public async Task A_picture_whose_new_name_is_taken_stays_where_it_is_and_nothing_is_replaced()
    {
        Put("old/smb.nes", Rom("nes", BoxBoy));
        PutText("old/boxart/smb.png", "mine");
        PutText($"NES/boxart/{BoxBoy}.png", "already here");
        var p = await PreviewAsync();
        Assert.Contains(p.Groups.Single(g => g.Id == "moved").Rows.Single().Notes!, n => n.Contains("stays"));
        await Svc.ApplyAsync(p.Id);
        Assert.Equal("already here", File.ReadAllText(P($"NES/boxart/{BoxBoy}.png")));
        Assert.Equal("mine", File.ReadAllText(P("old/boxart/smb.png")));
    }

    [Fact]
    public async Task Pictures_and_saves_go_back_with_the_game_on_undo()
    {
        Put("old/smb.nes", Rom("nes", BoxBoy));
        PutText("old/smb.png", "pic");
        Save("smb.srm");
        var r = await TidyAsync();
        Assert.True(Has($"NES/{BoxBoy}.png"));
        Assert.True((await Svc.UndoAsync(r.RunId!)).Ok);
        Assert.True(Has("old/smb.png"));
        Assert.True(HasSave("smb.srm"));
        Assert.False(HasSave(BoxBoy + ".srm"));
    }

    [Fact]
    public async Task Saves_follow_the_game_when_its_base_name_changes_and_only_the_exact_save_names_are_matched()
    {
        Put("nes/smb.nes", Rom("nes", BoxBoy));
        foreach (var s in new[] { "smb.srm", "smb.rtc", "smb.sav", "smb.state", "smb.state3", "smb.state.auto", "smb.srm.png", "smb.state1.png" })
        {
            Save(s);
        }

        foreach (var s in new[] { "smbx.srm", "smb.cfg", "SMB.srm", "smb.state.bak", "smb.srmx" })
        {
            Save(s);
        }

        var p = await PreviewAsync();
        // Eight save files, but the note is shown once for the game.
        Assert.Single(p.Groups.Single(g => g.Id == "moved").Rows.Single().Notes!, n => n.Contains("saves"));
        var r = await Svc.ApplyAsync(p.Id);
        foreach (var s in new[] { ".srm", ".rtc", ".sav", ".state", ".state3", ".state.auto", ".srm.png", ".state1.png" })
        {
            Assert.True(HasSave(BoxBoy + s), s);
            Assert.False(HasSave("smb" + s), s);
        }

        foreach (var s in new[] { "smbx.srm", "smb.cfg", "SMB.srm", "smb.state.bak", "smb.srmx" })
        {
            Assert.True(HasSave(s), s);
        }

        Assert.True((await Svc.UndoAsync(r.RunId!)).Ok);
        Assert.True(HasSave("smb.state.auto"));
        Assert.False(HasSave(BoxBoy + ".state.auto"));
    }

    [Fact]
    public async Task A_zip_keeps_its_saves_by_the_zip_name_so_they_follow_the_zip_rename()
    {
        Zip("snes/tri.zip", ("whatever.sfc", Rom("snes", TriStar)));
        Save("tri.srm");
        Save("whatever.srm", "inner name save");
        await TidyAsync();
        Assert.True(HasSave(TriStar + ".srm"));
        Assert.True(HasSave("whatever.srm"));
    }

    [Fact]
    public async Task A_7z_converted_to_a_zip_takes_its_saves_to_the_new_name()
    {
        SevenZip("snes/tri.7z", "Tri-Star (USA) (Unl).sfc", Rom("snes", TriStar));
        Save("tri.srm");
        var r = await TidyAsync();
        Assert.True(HasSave(TriStar + ".srm"));
        Assert.True((await Svc.UndoAsync(r.RunId!)).Ok);
        Assert.True(HasSave("tri.srm"));
    }

    [Fact]
    public async Task If_a_save_name_is_already_taken_the_game_is_not_renamed_it_goes_to_Needs_attention_with_its_saves_matching()
    {
        Put("nes/smb.nes", Rom("nes", BoxBoy));
        Save("smb.srm", "old");
        Save(BoxBoy + ".srm", "someone else's");
        var p = await PreviewAsync();
        Assert.Equal(Reasons.TargetTakenText, RowReasons(p).Single());
        await Svc.ApplyAsync(p.Id);
        Assert.True(Has("Needs attention/smb.nes"));
        Assert.Equal("old", File.ReadAllText(Path.Combine(Apps.SavesDir, "smb.srm")));
        Assert.Equal("someone else's", File.ReadAllText(Path.Combine(Apps.SavesDir, BoxBoy + ".srm")));
    }

    [Fact]
    public async Task Moves_that_keep_the_base_name_and_moves_into_Needs_attention_touch_no_saves()
    {
        Put($"old/{BoxBoy}.nes", Rom("nes", BoxBoy));
        Save(BoxBoy + ".srm");
        Put("old/Samsara Naga.nes", new byte[50]);
        Save("Samsara Naga.srm");
        var p = await PreviewAsync();
        Assert.DoesNotContain(p.Groups.Single(g => g.Id == "moved").Rows.Single().Notes ?? [], n => n.Contains("saves"));
        await Svc.ApplyAsync(p.Id);
        Assert.True(Has($"NES/{BoxBoy}.nes"));
        Assert.True(Has("Needs attention/Samsara Naga.nes"));
        Assert.True(HasSave(BoxBoy + ".srm"));
        Assert.True(HasSave("Samsara Naga.srm"));
        Assert.Single(Directory.GetFiles(Apps.SavesDir).Where(f => f.EndsWith(".srm") && f.Contains("Samsara")));
    }

    [Fact]
    public async Task Saves_follow_a_game_filed_out_of_Needs_attention_by_Confirm_and_go_back_on_undo()
    {
        Put("old/Samsara Naga.nes", new byte[50]);
        Save("Samsara Naga.srm");
        await TidyAsync();
        var item = await OneAttentionAsync("Samsara Naga.nes");
        var ok = await Svc.ConfirmAsync(item.Id);
        Assert.True(ok.Ok, ok.Message);
        Assert.True(Has("NES/Samsara Naga (Japan).nes"));
        Assert.True(HasSave("Samsara Naga (Japan).srm"));
        Assert.False(HasSave("Samsara Naga.srm"));
        Assert.True((await Svc.UndoAsync(ok.RunId!)).Ok);
        Assert.True(HasSave("Samsara Naga.srm"));
        Assert.True(Has("Needs attention/Samsara Naga.nes"));
    }
}

public class TidyInterruptionTests : TidyTestBase
{
    private void TwoGames()
    {
        Put("a.nes", Rom("nes", BoxBoy));
        Put("b.nes", Rom("nes", Memory));
    }

    [Fact]
    public async Task A_run_cut_off_after_a_move_but_before_its_done_line_is_settled_from_where_the_file_really_is()
    {
        TwoGames();
        Make(new TidyOptions { Crash = (n, phase) => { if (n == 2 && phase == "work") { throw new SimulatedCrash(); } } });
        var p = await PreviewAsync();
        await Assert.ThrowsAsync<SimulatedCrash>(() => Svc.ApplyAsync(p.Id));
        Assert.True(Has($"NES/{BoxBoy}.nes"));
        Assert.True(Has("b.nes"));

        // The box restarts: a new service looks at the log.
        Make();
        var status = await Svc.GetStatusAsync(includeImport: false);
        Assert.NotNull(status.Interrupted);
        Assert.Equal(RunState.Interrupted, status.Interrupted!.State);

        var finish = await Svc.FinishInterruptedAsync(status.Interrupted.Id);
        Assert.Equal(TidyOutcome.Done, finish.Outcome);
        Assert.True(Has($"NES/{Memory}.nes"));
        Assert.Null((await Svc.GetStatusAsync(includeImport: false)).Interrupted);
    }

    [Fact]
    public async Task A_run_cut_off_before_the_move_is_finished_by_doing_the_move()
    {
        TwoGames();
        Make(new TidyOptions { Crash = (n, phase) => { if (n == 2 && phase == "start") { throw new SimulatedCrash(); } } });
        var p = await PreviewAsync();
        await Assert.ThrowsAsync<SimulatedCrash>(() => Svc.ApplyAsync(p.Id));
        Assert.True(Has("a.nes"));
        Make();
        var id = (await Svc.GetStatusAsync(includeImport: false)).Interrupted!.Id;
        await Svc.FinishInterruptedAsync(id);
        Assert.True(Has($"NES/{BoxBoy}.nes"));
        Assert.True(Has($"NES/{Memory}.nes"));
    }

    [Fact]
    public async Task An_interrupted_run_can_be_undone_instead()
    {
        TwoGames();
        Make(new TidyOptions { Crash = (n, phase) => { if (n == 3 && phase == "work") { throw new SimulatedCrash(); } } });
        var p = await PreviewAsync();
        await Assert.ThrowsAsync<SimulatedCrash>(() => Svc.ApplyAsync(p.Id));
        Make();
        var id = (await Svc.GetStatusAsync(includeImport: false)).Interrupted!.Id;
        var undo = await Svc.UndoAsync(id);
        Assert.True(undo.Ok, undo.Message);
        Assert.True(Has("a.nes"));
        Assert.True(Has("b.nes"));
    }

    [Fact]
    public async Task When_the_Games_folder_goes_offline_the_run_stops_says_how_far_and_can_be_finished_or_undone()
    {
        Put("a.nes", Rom("nes", BoxBoy));
        Put("b.nes", Rom("nes", Memory));
        Put("c.nes", Rom("nes", NinjaMuncher));
        var calls = 0;
        var up = true;
        Make(new TidyOptions { RootAnswers = _ => up && ++calls <= 3 });
        var p = await PreviewAsync();
        var r = await Svc.ApplyAsync(p.Id);
        Assert.Equal(TidyOutcome.Stopped, r.Outcome);
        Assert.Equal("Tidy-up stopped because the Games folder went offline. 2 of 3 done.", r.Message);
        Assert.True(Has("c.nes"));

        up = true;
        calls = -100;
        var status = await Svc.GetStatusAsync(includeImport: false);
        Assert.Equal(RunState.Stopped, status.Interrupted!.State);
        var finish = await Svc.FinishInterruptedAsync(status.Interrupted.Id);
        Assert.Equal(TidyOutcome.Done, finish.Outcome);
        Assert.True(Has($"NES/{NinjaMuncher}.nes"));
        Assert.Null((await Svc.GetStatusAsync(includeImport: false)).Interrupted);
    }
}

public class TidyUndoTests : TidyTestBase
{
    [Fact]
    public async Task Undo_puts_everything_back_in_the_same_places()
    {
        Put("x/a.nes", Rom("nes", BoxBoy));
        Put("y/z/b.sfc", Rom("snes", TriStar));
        PutText("y/junk.zip", "<html>");
        var r = await TidyAsync();
        Assert.False(Has("x/a.nes"));
        var undo = await Svc.UndoAsync(r.RunId!);
        Assert.True(undo.Ok);
        Assert.True(Has("x/a.nes"));
        Assert.True(Has("y/z/b.sfc"));
        Assert.True(Has("y/junk.zip"));
        Assert.Empty(Svc.UndoList());
    }

    [Fact]
    public async Task Undo_skips_what_was_changed_since_and_overwrites_nothing()
    {
        Put("x/a.nes", Rom("nes", BoxBoy));
        Put("x/b.nes", Rom("nes", Memory));
        var r = await TidyAsync();
        File.Delete(P($"NES/{BoxBoy}.nes"));
        PutText("x/b.nes", "someone put this here");
        var undo = await Svc.UndoAsync(r.RunId!);
        Assert.Equal(0, undo.Restored);
        Assert.Equal(2, undo.Skipped);
        Assert.Contains("2 files couldn't be put back because they were changed since", undo.Message);
        Assert.Equal("someone put this here", File.ReadAllText(P("x/b.nes")));
        Assert.True(Has($"NES/{Memory}.nes"));
    }

    [Fact]
    public async Task Only_the_newest_run_can_be_undone_and_then_the_one_before()
    {
        Put("a.nes", Rom("nes", BoxBoy));
        var one = await TidyAsync();
        Put("b.nes", Rom("nes", Memory));
        var two = await TidyAsync();
        var list = Svc.UndoList();
        Assert.Equal([two.RunId, one.RunId], list.Select(r => r.Id));
        Assert.True(list[0].CanUndo);
        Assert.False(list[1].CanUndo);
        Assert.Equal("Undo the newer tidy-up first", list[1].CannotUndoWhy);

        var refused = await Svc.UndoAsync(one.RunId!);
        Assert.False(refused.Ok);
        Assert.Contains("Undo the newer tidy-up first", refused.Message);
        Assert.True((await Svc.UndoAsync(two.RunId!)).Ok);
        Assert.True((await Svc.UndoAsync(one.RunId!)).Ok);
        Assert.True(Has("a.nes"));
        Assert.True(Has("b.nes"));
    }

    [Fact]
    public async Task Only_the_last_ten_runs_are_kept()
    {
        Make(keep: 10);
        for (var i = 0; i < 12; i++)
        {
            var name = i % 2 == 0 ? BoxBoy : Memory;
            // A different file each time so every run has work.
            Put($"in{i}/x.nes", Rom("nes", name));
            await Svc.ApplyAsync((await PreviewAsync()).Id);
            Directory.Delete(P("NES"), true);
        }

        Assert.Equal(10, Directory.GetFiles(Games.RunsDir, "*.jsonl").Length);
        Assert.Equal(10, Svc.UndoList().Count);
    }

    [Fact]
    public async Task The_undo_list_reads_like_a_sentence_in_local_time()
    {
        Put("a.nes", Rom("nes", BoxBoy));
        SevenZip("b.7z", "Tri-Star (USA) (Unl).sfc", Rom("snes", TriStar));
        await TidyAsync();
        var summary = Svc.UndoList().Single().Summary;
        Assert.Matches(new Regex(@"^[A-Z][a-z]{2} \d{1,2}, \d{1,2}:\d{2} (AM|PM) — tidied 1 game, converted 1 \.7z$"), summary);
        var started = new DateTimeOffset(2026, 12, 8, 15, 0, 1, TimeSpan.Zero).ToLocalTime();
        Assert.StartsWith(started.ToString("MMM d, h:mm tt", System.Globalization.CultureInfo.InvariantCulture), summary);
    }

    [Fact]
    public async Task The_log_lists_every_step_flushed_and_a_copy_stays_with_the_library_and_refills_an_empty_box()
    {
        Put("a/x.nes", Rom("nes", BoxBoy));
        var r = await TidyAsync();
        var lines = File.ReadAllLines(Path.Combine(Games.RunsDir, r.RunId + ".jsonl")).Select(l => JsonDocument.Parse(l).RootElement).ToList();
        Assert.Equal("run", lines[0].GetProperty("type").GetString());
        Assert.Equal("couchbox", lines[0].GetProperty("preset").GetString());
        var types = lines.Select(l => l.GetProperty("type").GetString()).ToList();
        Assert.Contains("plan", types);
        Assert.Contains("start", types);
        Assert.Contains("done", types);
        Assert.Equal("finished", types[^1]);
        var plan = lines.First(l => l.GetProperty("type").GetString() == "plan" && l.GetProperty("kind").GetString() == "game");
        Assert.Equal("a/x.nes", plan.GetProperty("from").GetString());
        Assert.Equal($"NES/{BoxBoy}.nes", plan.GetProperty("to").GetString());
        Assert.DoesNotContain(Tmp.FullName, File.ReadAllText(Path.Combine(Games.RunsDir, r.RunId + ".jsonl")));

        Assert.True(File.Exists(Path.Combine(Roms, ".couchbox-tidy", r.RunId + ".jsonl")));
        Directory.Delete(Games.RunsDir, true);
        Make();
        var status = await Svc.GetStatusAsync(includeImport: false);
        Assert.Single(status.Runs);

        // With a run on the box already, the copies are not used.
        File.Copy(Path.Combine(Roms, ".couchbox-tidy", r.RunId + ".jsonl"), Path.Combine(Roms, ".couchbox-tidy", "20200101-000000.jsonl"));
        Make();
        Assert.Single((await Svc.GetStatusAsync(includeImport: false)).Runs);
    }
}

public class TidyEmptyFolderTests : TidyTestBase
{
    [Fact]
    public async Task Only_folders_left_completely_empty_are_offered_and_Keep_them_changes_nothing()
    {
        Put("old/deep/a.nes", Rom("nes", BoxBoy));
        Put("busy/b.nes", Rom("nes", Memory));
        Put("busy/readme.txt".Replace("txt", "md"), [1]);
        var r = await TidyAsync();
        var offer = r.EmptyFolders!;
        Assert.Equal(2, offer.Count);
        Assert.Equal(["old/deep", "old"], offer.Folders);
        Svc.KeepEmptyFolders(offer.Id);
        Assert.Equal(0, await Svc.RemoveEmptyFoldersAsync(offer.Id));
        Assert.True(Has("old/deep"));
        Assert.True(Has("busy"));
    }

    [Fact]
    public async Task Remove_empty_folders_removes_them_logs_it_and_undo_makes_them_again()
    {
        Put("old/deep/a.nes", Rom("nes", BoxBoy));
        var r = await TidyAsync();
        Assert.Equal(2, await Svc.RemoveEmptyFoldersAsync(r.EmptyFolders!.Id));
        Assert.False(Has("old"));
        Assert.Contains("removed 2 empty folders", Svc.UndoList().Single().Summary);
        Assert.Contains(File.ReadAllLines(Path.Combine(Games.RunsDir, r.RunId + ".jsonl")), l => l.Contains("folder-remove"));
        Assert.True((await Svc.UndoAsync(r.RunId!)).Ok);
        Assert.True(Directory.Exists(P("old/deep")));
        Assert.True(Has("old/deep/a.nes"));
    }

    [Fact]
    public async Task A_folder_that_got_something_new_between_the_offer_and_the_confirm_is_skipped()
    {
        Put("old/a.nes", Rom("nes", BoxBoy));
        var r = await TidyAsync();
        PutText("old/new.txt", "arrived");
        Assert.Equal(0, await Svc.RemoveEmptyFoldersAsync(r.EmptyFolders!.Id));
        Assert.True(Has("old/new.txt"));
    }

    [Fact]
    public async Task Needs_attention_and_the_Games_folder_itself_are_never_offered()
    {
        PutText("only/junk.zip", "<html>");
        var r = await TidyAsync();
        Assert.True(Has("Needs attention/junk.zip"));
        Assert.Equal(["only"], r.EmptyFolders!.Folders);
    }
}
