using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Look;
using Xunit;

namespace Couchbox.Tests.Look;

/// <summary>Settings > Background, the view model: a temp folder tree stands in for the share.</summary>
public sealed class BackgroundViewModelTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-bgvm-");
    private readonly string _share;
    private readonly LookStore _store;

    public BackgroundViewModelTests()
    {
        _share = Path.Combine(_tmp.FullName, "share");
        Directory.CreateDirectory(_share);
        _store = new LookStore(new LookPaths { Directory = Path.Combine(_tmp.FullName, "look") });
    }

    public void Dispose()
    {
        try
        {
            _tmp.Delete(true);
        }
        catch (IOException)
        {
        }
    }

    private static Func<CancellationToken, Task<IReadOnlyList<BackgroundRoot>>> Roots(params BackgroundRoot[] roots) =>
        _ => Task.FromResult<IReadOnlyList<BackgroundRoot>>(roots);

    private BackgroundViewModel Make(BackgroundLimits? limits = null, Func<string, BackgroundListing>? list = null) =>
        new(_store, Roots(new BackgroundRoot("Family", _share)), limits, list);

    private static async Task Settled(BackgroundViewModel vm)
    {
        for (var i = 0; i < 400 && vm.Busy is not null; i++)
        {
            await Task.Delay(10);
        }

        Assert.Null(vm.Busy);
    }

    private static async Task Press(BackgroundViewModel vm, NavCommand command)
    {
        vm.Handle(command);
        await Settled(vm);
    }

    private static string[] Names(BackgroundViewModel vm) => [.. vm.Rows.Select(r => r.Name)];

    // share/ alpha/ (b.PNG, A.jpg, c.jpeg, d.gif, e.txt, .hidden.png, .hiddendir/), Zeta/, link -> Zeta, pic.png, Pic2.JPG, notes.txt, .secret.jpg
    private void MakeTree()
    {
        var alpha = Directory.CreateDirectory(Path.Combine(_share, "alpha")).FullName;
        Directory.CreateDirectory(Path.Combine(_share, "Zeta"));
        Directory.CreateDirectory(Path.Combine(alpha, ".hiddendir"));
        File.WriteAllBytes(Path.Combine(alpha, "b.PNG"), TestPictures.Png(8, 8, TestPictures.Solid(200, 30, 30)));
        File.WriteAllBytes(Path.Combine(alpha, "A.jpg"), TestPictures.Jpeg(8, 8, TestPictures.Solid(30, 200, 30)));
        File.WriteAllBytes(Path.Combine(alpha, "c.jpeg"), TestPictures.Jpeg(8, 8, TestPictures.Solid(30, 30, 200)));
        File.WriteAllText(Path.Combine(alpha, "d.gif"), "x");
        File.WriteAllText(Path.Combine(alpha, "e.txt"), "x");
        File.WriteAllBytes(Path.Combine(alpha, ".hidden.png"), TestPictures.Png(8, 8, TestPictures.Solid(1, 2, 3)));
        File.WriteAllBytes(Path.Combine(_share, "pic.png"), TestPictures.Png(8, 8, TestPictures.Solid(9, 9, 9)));
        File.WriteAllBytes(Path.Combine(_share, "Pic2.JPG"), TestPictures.Jpeg(8, 8, TestPictures.Solid(9, 9, 9)));
        File.WriteAllText(Path.Combine(_share, "notes.txt"), "x");
        File.WriteAllBytes(Path.Combine(_share, ".secret.jpg"), TestPictures.Jpeg(8, 8, TestPictures.Solid(9, 9, 9)));
        Directory.CreateSymbolicLink(Path.Combine(_share, "link"), Path.Combine(_share, "Zeta"));
    }

    [Fact]
    public void The_main_view_says_what_it_is_for_and_offers_only_choose_without_a_picture()
    {
        var vm = Make();
        Assert.Equal(BackgroundView.Main, vm.View);
        Assert.Equal("Pick a picture from a network folder to use as the Home background.", BackgroundViewModel.HelpText);
        Assert.Equal([BackgroundViewModel.ChooseId], vm.MainItems);
        Assert.False(vm.HasPicture);
    }

    [Fact]
    public async Task Reset_shows_only_with_a_picture_and_puts_the_default_back()
    {
        Assert.Equal(LookFailure.None, await _store.SaveAsync(TestPictures.Png(8, 8, TestPictures.Solid(5, 5, 5))));
        var vm = Make();
        Assert.Equal([BackgroundViewModel.ChooseId, BackgroundViewModel.ResetId], vm.MainItems);

        vm.Handle(NavCommand.Down);
        Assert.Equal(BackgroundViewModel.ResetId, vm.MainFocusId);
        vm.Handle(NavCommand.Select);
        // The picture is gone a moment before the status line is set: wait for the last thing the reset does.
        for (var i = 0; i < 200 && vm.Status is null; i++)
        {
            await Task.Delay(10);
        }

        Assert.Null(_store.Current);
        Assert.Equal("Background reset to the default.", vm.Status);
        Assert.Equal([BackgroundViewModel.ChooseId], vm.MainItems);
        Assert.Equal(BackgroundViewModel.ChooseId, vm.MainFocusId);
    }

    [Fact]
    public async Task Choose_lists_the_network_folders_by_display_name_and_back_returns_to_the_main_view()
    {
        var vm = Make();
        await Press(vm, NavCommand.Select);
        Assert.Equal(BackgroundView.Browse, vm.View);
        Assert.Equal("Network folders", vm.Title);
        Assert.Equal(["Family"], Names(vm));
        Assert.DoesNotContain(_share, string.Join("|", vm.Rows.Select(r => r.Name)));

        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(BackgroundView.Main, vm.View);
        Assert.False(vm.Handle(NavCommand.Back), "Back from the main view is the launcher's");
    }

    [Fact]
    public async Task With_no_network_folders_it_says_so()
    {
        var vm = new BackgroundViewModel(_store, Roots());
        await Press(vm, NavCommand.Select);
        Assert.True(vm.NoFolders);
        Assert.Equal("No network folders yet. Add one in Settings, Network folders.", BackgroundViewModel.NoFoldersText);
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public async Task Inside_a_folder_it_shows_folders_then_pictures_sorted_without_hidden_or_other_files()
    {
        MakeTree();
        var vm = Make();
        await Press(vm, NavCommand.Select);
        await Press(vm, NavCommand.Select);
        Assert.Equal("Family", vm.Title);
        Assert.Equal(["alpha", "Zeta", "pic.png", "Pic2.JPG"], Names(vm));
        Assert.False(vm.Truncated);

        await Press(vm, NavCommand.Select);
        Assert.Equal("alpha", vm.Title);
        Assert.Equal(["A.jpg", "b.PNG", "c.jpeg"], Names(vm));
    }

    [Fact]
    public async Task Back_goes_up_one_level_at_a_time_then_to_the_main_view()
    {
        MakeTree();
        var vm = Make();
        await Press(vm, NavCommand.Select);
        await Press(vm, NavCommand.Select);
        await Press(vm, NavCommand.Select);
        Assert.Equal("alpha", vm.Title);

        vm.Handle(NavCommand.Back);
        Assert.Equal("Family", vm.Title);
        vm.Handle(NavCommand.Back);
        Assert.Equal("Network folders", vm.Title);
        Assert.Equal(BackgroundView.Browse, vm.View);
        vm.Handle(NavCommand.Back);
        Assert.Equal(BackgroundView.Main, vm.View);
    }

    [Fact]
    public async Task The_title_is_a_folder_name_never_a_path()
    {
        MakeTree();
        var vm = Make();
        await Press(vm, NavCommand.Select);
        await Press(vm, NavCommand.Select);
        await Press(vm, NavCommand.Select);
        Assert.DoesNotContain("/", vm.Title);
    }

    [Fact]
    public async Task A_folder_shows_at_most_500_entries_and_says_so()
    {
        for (var i = 0; i < 501; i++)
        {
            File.WriteAllBytes(Path.Combine(_share, $"p{i:D3}.png"), []);
        }

        var vm = Make();
        await Press(vm, NavCommand.Select);
        await Press(vm, NavCommand.Select);
        Assert.Equal(500, vm.Rows.Count);
        Assert.True(vm.Truncated);
        Assert.Equal("Showing the first 500.", BackgroundViewModel.TruncatedText);
    }

    [Fact]
    public async Task The_arrows_move_the_highlight_and_stop_at_the_ends()
    {
        MakeTree();
        var vm = Make();
        await Press(vm, NavCommand.Select);
        await Press(vm, NavCommand.Select);
        vm.Handle(NavCommand.Up);
        Assert.Equal(0, vm.FocusIndex);
        for (var i = 0; i < 10; i++)
        {
            vm.Handle(NavCommand.Down);
        }

        Assert.Equal(3, vm.FocusIndex);
        vm.Handle(NavCommand.Left);
        Assert.Equal(2, vm.FocusIndex);
    }

    [Fact]
    public async Task Choosing_a_picture_copies_it_to_the_box_and_shows_the_main_view()
    {
        MakeTree();
        var vm = Make();
        await Press(vm, NavCommand.Select);
        await Press(vm, NavCommand.Select);
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Down);
        Assert.Equal("pic.png", vm.Rows[vm.FocusIndex].Name);
        await Press(vm, NavCommand.Select);

        Assert.Equal(BackgroundView.Main, vm.View);
        Assert.Equal("Background changed.", vm.Status);
        Assert.NotNull(_store.Current);
        Assert.True(File.Exists(_store.Current!.Path));
        Assert.Equal([BackgroundViewModel.ChooseId, BackgroundViewModel.ResetId], vm.MainItems);
    }

    [Fact]
    public async Task A_mouse_click_on_a_row_does_what_select_does()
    {
        MakeTree();
        var vm = Make();
        vm.ActivateMain(BackgroundViewModel.ChooseId);
        await Settled(vm);
        vm.ActivateRow(0);
        await Settled(vm);
        Assert.Equal(["alpha", "Zeta", "pic.png", "Pic2.JPG"], Names(vm));
        vm.ActivateRow(2);
        await Settled(vm);
        for (var i = 0; i < 200 && vm.View == BackgroundView.Browse; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal("Background changed.", vm.Status);
    }

    [Fact]
    public async Task A_file_over_12_MB_gives_the_too_big_sentence_and_changes_nothing()
    {
        var big = Path.Combine(_share, "huge.png");
        using (var f = File.Create(big))
        {
            f.SetLength((12L * 1024 * 1024) + 4096);
        }

        var vm = Make();
        await Press(vm, NavCommand.Select);
        await Press(vm, NavCommand.Select);
        await Press(vm, NavCommand.Select);
        for (var i = 0; i < 200 && vm.View == BackgroundView.Browse; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(BackgroundView.Main, vm.View);
        Assert.Equal("That picture file is too big. Please pick one under 12 MB.", vm.Status);
        Assert.Null(_store.Current);
    }

    [Fact]
    public async Task A_junk_file_named_png_gives_the_plain_sentence()
    {
        File.WriteAllText(Path.Combine(_share, "fake.png"), "this is not a picture at all");
        var vm = Make();
        await Press(vm, NavCommand.Select);
        await Press(vm, NavCommand.Select);
        await Press(vm, NavCommand.Select);
        for (var i = 0; i < 200 && vm.View == BackgroundView.Browse; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(LookText.For(LookFailure.NotAPicture), vm.Status);
        Assert.Null(_store.Current);
    }

    [Fact]
    public async Task A_listing_that_hangs_times_out_with_the_generic_sentence_and_the_screen_stays_usable()
    {
        using var gate = new ManualResetEventSlim(false);
        var vm = Make(new BackgroundLimits { ListTimeout = TimeSpan.FromMilliseconds(150) }, _ =>
        {
            gate.Wait(TimeSpan.FromSeconds(20));
            return new BackgroundListing([], false);
        });
        try
        {
            await Press(vm, NavCommand.Select);
            await Press(vm, NavCommand.Select);
            Assert.Equal("Couldn't open that folder.", vm.Error);
            Assert.Equal("Network folders", vm.Title);
            Assert.Equal(["Family"], Names(vm));
            Assert.DoesNotContain(_share, vm.Error);
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task A_folder_that_cannot_be_read_gives_the_generic_sentence()
    {
        var vm = Make(null, _ => throw new UnauthorizedAccessException("/secret/path"));
        await Press(vm, NavCommand.Select);
        await Press(vm, NavCommand.Select);
        Assert.Equal("Couldn't open that folder.", vm.Error);
        Assert.DoesNotContain("secret", vm.Error);
    }

    [Fact]
    public async Task Back_works_while_waiting_and_the_late_answer_is_ignored()
    {
        using var gate = new ManualResetEventSlim(false);
        var vm = Make(null, _ =>
        {
            gate.Wait(TimeSpan.FromSeconds(20));
            return new BackgroundListing([new BackgroundRow("late", "x", true)], false);
        });
        try
        {
            await Press(vm, NavCommand.Select);
            vm.Handle(NavCommand.Select);
            Assert.Equal("Looking...", vm.Busy);
            Assert.Equal("Network folders", vm.Title);

            // Back gives up the wait and stays on the first level.
            Assert.True(vm.Handle(NavCommand.Back));
            Assert.Null(vm.Busy);
            Assert.Equal(["Family"], Names(vm));

            gate.Set();
            await Task.Delay(200);
            Assert.Equal(["Family"], Names(vm));
            Assert.Equal("Network folders", vm.Title);
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task Back_while_the_first_level_is_loading_returns_to_the_main_view()
    {
        using var gate = new ManualResetEventSlim(false);
        var vm = new BackgroundViewModel(_store, async _ =>
        {
            await Task.Run(() => gate.Wait(TimeSpan.FromSeconds(20)));
            return [new BackgroundRoot("Late", _share)];
        });
        try
        {
            vm.Handle(NavCommand.Select);
            Assert.Equal("Looking...", vm.Busy);
            vm.Handle(NavCommand.Back);
            Assert.Equal(BackgroundView.Main, vm.View);
            gate.Set();
            await Task.Delay(200);
            Assert.Equal(BackgroundView.Main, vm.View);
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task Only_online_folders_are_offered_by_their_display_name_at_their_mount_points()
    {
        static FolderItem Item(string id, string name, FolderState state) => new(id, name, "smb", "read", null, state, null, false);
        var folders = new MockFolderClient(
            Item("a1", "Movies", FolderState.Online),
            Item("b2", "Old NAS", FolderState.Offline),
            Item("c3", "Locked", FolderState.WrongPassword),
            Item("d4", "Music", FolderState.Checking));
        var paths = new FolderPaths { SharesDir = Path.Combine(_tmp.FullName, "shares") };

        var roots = await BackgroundViewModel.RootsFrom(folders, paths)(CancellationToken.None);

        Assert.Equal(["Movies", "Music"], roots.Select(r => r.Name));
        Assert.Equal(Path.Combine(paths.SharesDir, "a1"), roots[0].Path);
    }

    [Fact]
    public async Task When_the_folder_service_cannot_be_reached_there_are_no_folders_to_show()
    {
        var folders = new MockFolderClient { Unreachable = true };
        var roots = await BackgroundViewModel.RootsFrom(folders, new FolderPaths())(CancellationToken.None);
        Assert.Empty(roots);
    }
}
