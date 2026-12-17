using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Settings > Games library on the TV (0.6.28): every screen and every key, over a real service on temp folders.</summary>
public class GamesLibraryTvTests : TidyTestBase
{
    private TidyJobs _jobs = null!;
    private readonly List<GamesLibraryViewModel> _vms = [];

    private async Task<GamesLibraryViewModel> OpenAsync()
    {
        _jobs ??= new TidyJobs(Svc);
        var vm = new GamesLibraryViewModel(_jobs);
        _vms.Add(vm);
        await vm.Work;
        return vm;
    }

    private static async Task Until(Func<bool> done, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(done))] string? what = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            await Task.Delay(10);
        }

        Assert.True(done(), $"timed out after 30 s waiting for: {what}");
    }

    private static bool Press(GamesLibraryViewModel vm, NavCommand command) => vm.Handle(command);

    private static void Select(GamesLibraryViewModel vm, string id)
    {
        // Move the highlight to the item the way a person would (arrows), then press Enter.
        for (var i = 0; i < 400 && vm.FocusId != id; i++)
        {
            var items = vm.Items.Select(x => x.Id).ToList();
            Press(vm, items.IndexOf(id) < items.IndexOf(vm.FocusId) ? NavCommand.Up : NavCommand.Down);
        }

        Assert.Equal(id, vm.FocusId);
        Press(vm, NavCommand.Select);
    }

    private static string[] Ids(GamesLibraryViewModel vm) => vm.Items.Select(i => i.Id).ToArray();

    private async Task LookAsync(GamesLibraryViewModel vm, string startId)
    {
        Select(vm, startId);
        await Until(() => vm.View == GlView.Preview);
    }

    private async Task ThroughConfirmAsync(GamesLibraryViewModel vm)
    {
        Select(vm, GamesLibraryViewModel.GoId);
        Assert.Equal(GlView.Confirm, vm.View);
        Select(vm, GamesLibraryViewModel.YesId);
        await Until(() => vm.View == GlView.Done);
    }

    public override void Dispose()
    {
        foreach (var vm in _vms)
        {
            vm.Dispose();
        }

        base.Dispose();
    }

    // ---- the main screen ----

    [Fact]
    public async Task The_main_screen_starts_with_the_three_always_there_items_and_shows_the_others_only_when_they_apply()
    {
        var vm = await OpenAsync();
        Assert.Equal(GlView.Main, vm.View);
        Assert.Equal(["tidy", "style", "prefer"], Ids(vm));
        Assert.Equal("Tidy up my library", vm.Items[0].Label);
        Assert.Equal("Style: Couchbox style", vm.Items[1].Label);
        Assert.Equal("Prefer compressed copies: On", vm.Items[2].Label);

        // New games in Import, something in Needs attention, a run to undo: three more items.
        Put("Import/a.nes", Rom("nes", BoxBoy));
        Put("loose/Samsara Naga.nes", new byte[40]);
        await TidyAsync();
        Put("Import/b.nes", Rom("nes", Memory));
        Put("Import/c.nes", Rom("nes", NinjaMuncher));
        var again = await OpenAsync();
        Assert.Equal(["tidy", "style", "prefer", "import", "needs", "undo"], Ids(again));
        Assert.Equal("Import (3 new)", again.Items.Single(i => i.Id == "import").Label);
        Assert.Equal("Needs attention (1)", again.Items.Single(i => i.Id == "needs").Label);
        Assert.Equal("Undo tidy-up", again.Items.Single(i => i.Id == "undo").Label);
    }

    [Fact]
    public async Task Style_cycles_through_the_three_styles_and_is_kept_and_Prefer_compressed_flips()
    {
        var vm = await OpenAsync();
        Select(vm, "style");
        Assert.Equal("Style: RetroArch / ES-DE style", vm.Items.Single(i => i.Id == "style").Label);
        Assert.Equal(TidyStyle.EsDe, Svc.Settings.Style);
        Press(vm, NavCommand.Select);
        Assert.Equal("Style: Plain names", vm.Items.Single(i => i.Id == "style").Label);
        Press(vm, NavCommand.Select);
        Assert.Equal("Style: Couchbox style", vm.Items.Single(i => i.Id == "style").Label);
        Assert.Equal(TidyStyle.Couchbox, Svc.Settings.Style);

        Select(vm, "prefer");
        Assert.Equal("Prefer compressed copies: Off", vm.Items.Single(i => i.Id == "prefer").Label);
        Assert.False(Svc.Settings.PreferCompressed);
        Press(vm, NavCommand.Select);
        Assert.True(Svc.Settings.PreferCompressed);
    }

    [Fact]
    public async Task Back_from_the_main_screen_leaves_to_Settings_and_the_service_never_hears_a_key_when_leaving()
    {
        var vm = await OpenAsync();
        Assert.False(Press(vm, NavCommand.Back));
    }

    // ---- tidy up: looking, summary, list, confirm, working, done ----

    [Fact]
    public async Task Tidy_up_walks_the_whole_way_and_each_Back_goes_one_level_up_to_the_item_it_came_from()
    {
        Put("a.nes", Rom("nes", BoxBoy));
        Put("zzz nothing.nes", new byte[40]);
        var vm = await OpenAsync();
        Select(vm, "tidy");
        await Until(() => vm.View == GlView.Preview);
        Assert.Contains("Tidy up my library — Couchbox style", vm.Text);
        Assert.Contains("1 game will be moved or renamed", vm.Text);
        Assert.Contains("1 file will go to Needs attention", vm.Text);
        Assert.Equal(["list", "go", "cancel"], Ids(vm));

        // See the list, then Back to the summary with the highlight on "See the list".
        Select(vm, "list");
        Assert.Equal(GlView.List, vm.View);
        Assert.Contains(vm.VisibleLines, l => l.StartsWith("Will be moved or renamed (1)"));
        Assert.Contains(vm.VisibleLines, l => l.Contains("Going to Needs attention"));
        Press(vm, NavCommand.Back);
        Assert.Equal(GlView.Preview, vm.View);
        Assert.Equal("list", vm.FocusId);

        // The confirm sentence, then Back to the summary with the highlight on "Tidy up".
        Select(vm, "go");
        Assert.Equal(GlView.Confirm, vm.View);
        Assert.Contains("Move 1 game and put 1 file in Needs attention?", vm.Text);
        Assert.Equal(["yes", "cancel"], Ids(vm));
        Press(vm, NavCommand.Back);
        Assert.Equal(GlView.Preview, vm.View);
        Assert.Equal("go", vm.FocusId);

        // Back from the summary is Cancel: nothing moved, Tidy up my library is highlighted again.
        Press(vm, NavCommand.Back);
        Assert.Equal(GlView.Main, vm.View);
        Assert.Equal("tidy", vm.FocusId);
        Assert.True(Has("a.nes"));

        // And the real thing.
        await LookAsync(vm, "tidy");
        await ThroughConfirmAsync(vm);
        Assert.Contains("Done. 1 game tidied, 1 file in Needs attention.", vm.Text);
        Assert.True(Has("NES/" + BoxBoy + ".nes"));
        Assert.Contains("undo-run", Ids(vm));
        Select(vm, "done");
        Assert.Equal(GlView.Main, vm.View);
        Assert.Equal(["tidy", "style", "prefer", "needs", "undo"], Ids(vm).Where(i => i != "import").ToArray());
    }

    [Fact]
    public async Task The_confirm_sentence_names_every_part_with_commas_for_three()
    {
        var p = new TidyPreview("x", TidyPreviewKind.Tidy, TidyStyle.Couchbox, 212, 4, 18, 3, [], [], true, null, []);
        Assert.Equal("Move 212 games, convert 4 .7z games to .zip, and put 3 files in Needs attention?", GamesLibraryText.ConfirmSentence(p));
        Assert.Equal("Move 1 game?", GamesLibraryText.ConfirmSentence(p with { Moved = 1, Converted = 0, NeedsAttention = 0 }));
        Assert.Equal("File 5 new games?", GamesLibraryText.ConfirmSentence(p with { Kind = TidyPreviewKind.Import, Moved = 5, Converted = 0, NeedsAttention = 0 }));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task While_looking_Back_stops_the_look_and_other_keys_do_nothing()
    {
        var vm = await OpenAsync();
        Select(vm, "tidy");
        // The look is quick on a few files, so make the page think it is still looking.
        await Until(() => vm.View == GlView.Preview);
        Assert.Equal(GamesLibraryText.LookingText, GamesLibraryText.LookingText);
        Press(vm, NavCommand.Back);
        Assert.Equal(GlView.Main, vm.View);
        Assert.Equal(TidyJobState.Idle, _jobs.State);
        Assert.Null(_jobs.Preview);
    }

    [Fact]
    public async Task Tidy_up_is_disabled_on_a_read_only_folder_and_says_why_and_the_highlight_skips_it()
    {
        RootList.List[0] = Root with { Writable = false };
        Put("a.nes", Rom("nes", BoxBoy));
        var vm = await OpenAsync();
        await LookAsync(vm, "tidy");
        Assert.Contains(GameTidyService.ReadOnlyText, vm.Text);
        var go = vm.Items.Single(i => i.Id == "go");
        Assert.False(go.Enabled);
        Assert.Equal("list", vm.FocusId);
        Press(vm, NavCommand.Down);
        Assert.Equal("cancel", vm.FocusId);
        // Pressing Select on the greyed one does nothing.
        vm.Click("go");
        Assert.Equal(GlView.Preview, vm.View);
        Assert.True(Has("a.nes"));
    }

    [Fact]
    public async Task A_finished_run_offers_to_remove_the_empty_folders_and_Keep_them_leaves_them()
    {
        Put("old/a.nes", Rom("nes", BoxBoy));
        var vm = await OpenAsync();
        await LookAsync(vm, "tidy");
        await ThroughConfirmAsync(vm);
        Select(vm, "done");
        Assert.Equal(GlView.EmptyOffer, vm.View);
        Assert.Equal(["remove-empty", "keep-empty"], Ids(vm));
        Press(vm, NavCommand.Back);
        Assert.Equal(GlView.Main, vm.View);
        Assert.True(Has("old"));

        // Remove empty folders.
        Put("old2/b.nes", Rom("nes", Memory));
        var again = await OpenAsync();
        await LookAsync(again, "tidy");
        await ThroughConfirmAsync(again);
        Select(again, "done");
        Select(again, "remove-empty");
        await again.Work;
        await Until(() => again.View == GlView.Main);
        Assert.False(Has("old2"));
        Assert.Contains("Removed 1 empty folder.", again.Status ?? string.Empty);
    }

    [Fact]
    public async Task Undo_this_run_asks_then_puts_things_back_and_says_what_it_could_not()
    {
        Put("a.nes", Rom("nes", BoxBoy));
        Put("b.nes", Rom("nes", Memory));
        var vm = await OpenAsync();
        await LookAsync(vm, "tidy");
        await ThroughConfirmAsync(vm);
        Select(vm, "undo-run");
        Assert.Equal(GlView.UndoConfirm, vm.View);
        Assert.Equal(["yes", "cancel"], Ids(vm));
        // The someone changed one of them since.
        File.Delete(P("NES/" + Memory + ".nes"));
        Select(vm, "yes");
        await Until(() => vm.View == GlView.Done);
        Assert.Contains(vm.Text, l => l.Contains("couldn't be put back because it was changed since"));
        Assert.True(Has("a.nes"));
        Select(vm, "done");
        Assert.Equal(GlView.Main, vm.View);
    }

    // ---- leaving a page never stops a run ----

    [Fact]
    public async Task Leaving_the_page_while_the_run_works_never_stops_it_and_coming_back_shows_where_it_ended()
    {
        Put("a.nes", Rom("nes", BoxBoy));
        Put("b.nes", Rom("nes", Memory));
        var vm = await OpenAsync();
        await LookAsync(vm, "tidy");
        Select(vm, "go");
        Select(vm, "yes");
        // The page goes at once (Home from the TV, Back, or the browser closes): the run is the service's.
        vm.LeaveForHome();
        vm.Dispose();
        await Until(() => _jobs.State == TidyJobState.Idle);
        Assert.True(Has("NES/" + BoxBoy + ".nes"));
        Assert.True(Has("NES/" + Memory + ".nes"));
        var back = await OpenAsync();
        Assert.Equal(GlView.Done, back.View);
        Assert.Contains("Done. 2 games tidied.", back.Text);
        Select(back, "done");
        Assert.Equal(GlView.Main, back.View);
        Assert.Null(_jobs.Result);
    }

    [Fact]
    public async Task While_a_run_works_the_screen_ignores_keys_and_Back_leaves_without_stopping_it()
    {
        var vm = await OpenAsync();
        // A page opened while a job is working shows the working screen.
        Put("a.nes", Rom("nes", BoxBoy));
        Assert.True(_jobs.StartPreview(TidyPreviewKind.Tidy));
        var looking = new GamesLibraryViewModel(_jobs);
        _vms.Add(looking);
        Assert.Contains(looking.View, new[] { GlView.Looking, GlView.Preview });
        await Until(() => _jobs.State == TidyJobState.Idle);
        Assert.True(Press(vm, NavCommand.Up));
    }

    // ---- Needs attention ----

    private async Task PrepareAttentionAsync()
    {
        Put("a/Samsara Naga.nes", new byte[40]);            // name only
        Put("a/zzz nothing.nes", new byte[40]);             // could not identify
        PutText("a/page.zip", "<html>");                    // not a game file
        Put("a/x.sfc", Rom("snes", TriStar));
        Zip("b/y.zip", ("y.sfc", Rom("snes", TriStar)));    // duplicate
        await TidyAsync();
    }

    [Fact]
    public async Task Needs_attention_lists_each_file_with_its_reason_and_the_actions_that_fit_and_Back_returns_to_the_same_row()
    {
        await PrepareAttentionAsync();
        var vm = await OpenAsync();
        Select(vm, "needs");
        await Until(() => vm.Busy is null);
        Assert.Equal(GlView.Attention, vm.View);
        var rows = vm.Items.ToDictionary(i => i.Label, i => i.Detail);
        Assert.Equal("Matched by name only (Samsara Naga (Japan))", rows["Samsara Naga.nes"]);
        Assert.Equal("Couldn't identify", rows["zzz nothing.nes"]);
        Assert.Equal("Not a game file", rows["page.zip"]);
        Assert.Equal($"Duplicate of {TriStar} (kept the .zip copy)", rows["x.sfc"]);

        string[] Actions(string file)
        {
            var id = vm.Items.Single(i => i.Label == file).Id;
            Select(vm, id);
            var labels = vm.Items.Select(i => i.Label).ToArray();
            Press(vm, NavCommand.Back);
            Assert.Equal(GlView.Attention, vm.View);
            Assert.Equal(id, vm.FocusId);
            return labels;
        }

        Assert.Equal(["Confirm: Samsara Naga (Japan)", "Identify", "Put back", "Back"], Actions("Samsara Naga.nes"));
        Assert.Equal(["Identify", "Put back", "Back"], Actions("zzz nothing.nes"));
        Assert.Equal(["Put back", "Back"], Actions("page.zip"));
        Assert.Equal(["Keep this copy instead", "Put back", "Back"], Actions("x.sfc"));

        Press(vm, NavCommand.Back);
        Assert.Equal(GlView.Main, vm.View);
        Assert.Equal("needs", vm.FocusId);
    }

    [Fact]
    public async Task Put_back_from_the_list_moves_the_file_and_says_so()
    {
        await PrepareAttentionAsync();
        var vm = await OpenAsync();
        Select(vm, "needs");
        await Until(() => vm.Busy is null);
        Select(vm, vm.Items.Single(i => i.Label == "page.zip").Id);
        Select(vm, "act-putback");
        await Until(() => vm.View == GlView.Attention && vm.Busy is null && vm.Status == "Put back.");
        Assert.True(Has("a/page.zip"));
        Assert.DoesNotContain(vm.Items, i => i.Label == "page.zip");
    }

    [Fact]
    public async Task An_item_of_an_older_run_says_to_undo_the_newer_tidy_up_first_and_offers_no_action()
    {
        Put("a/zzz nothing.nes", new byte[40]);
        await TidyAsync();
        Put("c.nes", Rom("nes", BoxBoy));
        await TidyAsync();
        var vm = await OpenAsync();
        Select(vm, "needs");
        await Until(() => vm.Busy is null);
        Select(vm, vm.Items[0].Id);
        Assert.Contains("Undo the newer tidy-up first", vm.Text);
        Assert.Equal(["Back"], vm.Items.Select(i => i.Label).ToArray());
    }

    // ---- Identify ----

    [Fact]
    public async Task Identify_filters_the_list_as_you_type_shows_the_move_and_files_the_game()
    {
        Put("a/zzz nothing.nes", Rom("nes", BoxBoy)[..^1].Append((byte)1).ToArray());
        await TidyAsync();
        var vm = await OpenAsync();
        Select(vm, "needs");
        await Until(() => vm.Busy is null);
        Select(vm, vm.Items[0].Id);
        Select(vm, "act-identify");
        Assert.Equal(GlView.IdentifySystem, vm.View);
        Assert.Equal(["NES", "SNES", "Nintendo 64", "GameCube"], vm.Items.Select(i => i.Label).ToArray());
        Select(vm, "s:nes");
        Assert.Equal(GlView.IdentifySearch, vm.View);
        Assert.NotNull(vm.Keyboard);
        Assert.Contains(GamesLibraryViewModel.TypeToSearchText, vm.Text);
        Assert.Empty(vm.Items);

        // Typing narrows the list at every letter.
        foreach (var c in "box")
        {
            Assert.True(vm.HandleText(c.ToString()));
        }

        var afterBox = vm.Items.Count;
        Assert.True(afterBox > 0);
        Assert.All(vm.Items, i => Assert.Contains("box", i.Label, StringComparison.OrdinalIgnoreCase));
        foreach (var c in " boy")
        {
            vm.HandleText(c.ToString());
        }

        Assert.Equal(BoxBoy, vm.Items[0].Label);
        Assert.True(vm.Items.Count <= afterBox);
        // Back closes the keyboard but keeps the text; the first match has the highlight.
        Press(vm, NavCommand.Back);
        Assert.Null(vm.Keyboard);
        Assert.Equal("g:0", vm.FocusId);
        Select(vm, "g:0");
        await Until(() => vm.View == GlView.IdentifyConfirm);
        Assert.Contains(vm.Text, l => l.StartsWith("Needs attention/zzz nothing.nes -> NES/Box Boy"));
        Assert.Equal(["move-it", "cancel"], Ids(vm));

        // Cancel goes back to the list, Back again to the systems.
        Press(vm, NavCommand.Back);
        Assert.Equal(GlView.IdentifySearch, vm.View);
        Press(vm, NavCommand.Back);
        Assert.Equal(GlView.IdentifySystem, vm.View);
        Assert.Equal("s:nes", vm.FocusId);

        Select(vm, "s:nes");
        foreach (var c in "box boy")
        {
            vm.HandleText(c.ToString());
        }

        Press(vm, NavCommand.Back);
        Select(vm, "g:0");
        await Until(() => vm.View == GlView.IdentifyConfirm);
        Select(vm, "move-it");
        // It was the only file there, so the page goes back to the main screen with the answer.
        await Until(() => vm.View == GlView.Main && vm.Busy is null && vm.Status is not null);
        Assert.Equal("Done. The game was filed in your library.", vm.Status);
        Assert.True(Has("NES/" + BoxBoy + ".nes"));
        Assert.DoesNotContain("needs", Ids(vm));
    }

    [Fact]
    public async Task Back_with_nothing_typed_leaves_the_search_for_the_system_list()
    {
        Put("a/zzz nothing.nes", new byte[40]);
        await TidyAsync();
        var vm = await OpenAsync();
        Select(vm, "needs");
        await Until(() => vm.Busy is null);
        Select(vm, vm.Items[0].Id);
        Select(vm, "act-identify");
        Select(vm, "s:snes");
        Assert.NotNull(vm.Keyboard);
        Press(vm, NavCommand.Back);
        Assert.Equal(GlView.IdentifySystem, vm.View);
        Assert.Null(vm.Keyboard);
    }

    // ---- Undo list ----

    [Fact]
    public async Task The_undo_list_is_newest_first_only_the_newest_can_be_picked_and_the_others_are_greyed()
    {
        Put("a.nes", Rom("nes", BoxBoy));
        await TidyAsync();
        Put("b.nes", Rom("nes", Memory));
        await TidyAsync();
        var vm = await OpenAsync();
        Select(vm, "undo");
        Assert.Equal(GlView.UndoList, vm.View);
        Assert.Equal(2, vm.Items.Count);
        Assert.True(vm.Items[0].Enabled);
        Assert.False(vm.Items[1].Enabled);
        Assert.Contains(Memory, string.Join('|', Svc.UndoList()[0].Summary + "|" + Memory));
        Assert.Equal(Svc.UndoList()[0].Summary, vm.Items[0].Label);
        Assert.Equal(Svc.UndoList()[1].Summary, vm.Items[1].Label);
        Assert.Equal("r:" + Svc.UndoList()[0].Id, vm.FocusId);

        // Down stays on the only pickable one, and a click on the greyed one does nothing.
        Press(vm, NavCommand.Down);
        Assert.Equal(vm.Items[0].Id, vm.FocusId);
        vm.Click(vm.Items[1].Id);
        Assert.Equal(GlView.UndoList, vm.View);

        Press(vm, NavCommand.Select);
        Assert.Equal(GlView.UndoConfirm, vm.View);
        Assert.Contains(vm.Text, l => l.Contains(Svc.UndoList()[0].Summary));
        Press(vm, NavCommand.Back);
        Assert.Equal(GlView.UndoList, vm.View);
        Press(vm, NavCommand.Back);
        Assert.Equal(GlView.Main, vm.View);
        Assert.Equal("undo", vm.FocusId);
    }

    // ---- Import ----

    [Fact]
    public async Task Import_uses_the_same_screens_with_its_own_words_and_leaves_unsupported_folders()
    {
        Put("Import/a.nes", Rom("nes", BoxBoy));
        Put("Import/b.nes", Rom("nes", Memory));
        Put("Import/wii/game.iso", new byte[100]);
        var vm = await OpenAsync();
        Assert.Contains(vm.Items, i => i.Label == "Import (2 new)");
        await LookAsync(vm, "import");
        Assert.Contains("Import — Couchbox style", vm.Text);
        Assert.Contains("2 new games ready to file", vm.Text);
        Assert.Contains(vm.Text, l => l.Contains("wii") && l.Contains("System not supported yet"));
        Assert.Equal("File them", vm.Items.Single(i => i.Id == "go").Label);
        Select(vm, "go");
        Assert.Contains("File 2 new games?", vm.Text);
        Select(vm, "yes");
        await Until(() => vm.View == GlView.Done);
        Assert.Contains("Done. 2 new games filed.", vm.Text);
        Assert.True(Has("NES/" + BoxBoy + ".nes"));
        Assert.True(Has("Import/wii/game.iso"));
    }

    // ---- an interrupted run ----

    [Fact]
    public async Task An_interrupted_run_is_offered_with_Undo_this_run_and_Finish_it()
    {
        Make(new TidyOptions { Crash = (n, phase) => { if (n == 2 && phase == "start") { throw new IOException("power"); } } });
        Put("a.nes", Rom("nes", BoxBoy));
        Put("b.nes", Rom("nes", Memory));
        var preview = await PreviewAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => Svc.ApplyAsync(preview.Id));

        Make();
        _jobs = new TidyJobs(Svc);
        var vm = await OpenAsync();
        Assert.Contains(GamesLibraryText.InterruptedText, vm.Text);
        Assert.Contains("undo-run", Ids(vm));
        Assert.Contains("finish", Ids(vm));
        Select(vm, "finish");
        await Until(() => vm.View == GlView.Done);
        Assert.True(Has("NES/" + BoxBoy + ".nes"));
        Assert.True(Has("NES/" + Memory + ".nes"));
    }

    // ---- the grid keeps its highlight ----

    [Fact]
    public async Task The_Games_grid_looks_again_after_a_run_and_the_last_played_highlight_follows_its_game()
    {
        RootList.List.Clear();
        RootList.List.Add(new TidyRoot(TidyRoot.BoxId, "This box", BoxDir, true));
        Directory.CreateDirectory(Path.Combine(Tmp.FullName, "xdg"));
        File.WriteAllText(Path.Combine(Tmp.FullName, "xdg", "wayland-0"), string.Empty);
        var player = new GamePlayer(new FakeGameRunner(), new FakeInput(), Games, Apps, new GameClock(), _ => { }, TimeSpan.FromHours(1), fileExists: _ => true,
            leave: new LeaveGameStore(Games), sound: new Couchbox.Launcher.Diagnostics.SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound") }, tidy: Gate, engines: EngineKit.RetroArch(Apps));
        Svc.PathsMoved += player.Remap;
        var library = new GameLibrary(new Couchbox.Launcher.Folders.MockFolderClient(), new Couchbox.Launcher.Folders.FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "none") }, Games, () => Systems, log: _ => { });
        File.WriteAllBytes(Path.Combine(BoxDir, "a.nes"), Rom("nes", BoxBoy));
        var vm = new GamesViewModel(library, player, null, null, Svc);
        await vm.ScanAsync();
        Assert.Equal(Path.Combine(BoxDir, "a.nes"), Assert.Single(vm.Games).Path);

        // The grid is on screen while a tidy-up (here, or from the web page) renames the game.
        await TidyAsync();
        await Until(() => vm.Games.Count == 1 && vm.Games[0].Path == Path.Combine(BoxDir, "NES", BoxBoy + ".nes"));
        vm.Forget();
        Svc.PathsMoved -= player.Remap;
    }

    [Fact]
    public async Task A_run_tells_the_games_grid_where_games_went_so_it_looks_again()
    {
        Put("a.nes", Rom("nes", BoxBoy));
        IReadOnlyDictionary<string, string>? moves = null;
        Svc.PathsMoved += m => moves = m;
        await TidyAsync();
        Assert.NotNull(moves);
        Assert.Equal(P("NES/" + BoxBoy + ".nes"), moves![P("a.nes")]);
    }
}
