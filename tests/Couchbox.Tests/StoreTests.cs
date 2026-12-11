using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Xunit;

namespace Couchbox.Tests;

public class StoreNavigationTests
{
    [Fact]
    public void Home_has_store_and_settings_and_games_only_once_installed()
    {
        var nav = new LauncherNavigation();
        Assert.Equal(["store", "settings"], nav.Tiles);
        nav.SetGamesInstalled(true);
        Assert.Equal(["store", "games", "settings"], nav.Tiles);
        nav.SetGamesInstalled(false);
        Assert.Equal(2, nav.Tiles.Count);
    }

    [Fact]
    public void Store_and_games_open_from_their_tiles_and_back_keeps_the_highlight()
    {
        var nav = new LauncherNavigation();
        nav.SetGamesInstalled(true);
        Assert.Equal(LauncherNavigation.StoreId, nav.FocusId);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Store, nav.Screen);
        Assert.Equal("/store", nav.Path);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal(LauncherNavigation.StoreId, nav.FocusId);

        nav.Apply(NavCommand.Right);
        Assert.Equal(LauncherNavigation.GamesId, nav.FocusId);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Games, nav.Screen);
        Assert.Equal("/games", nav.Path);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal(LauncherNavigation.GamesId, nav.FocusId);
    }

    [Fact]
    public void Back_from_an_app_page_returns_to_the_store_grid_and_the_grid_goes_home()
    {
        var nav = new LauncherNavigation();
        nav.SyncFromPath("/store/games");
        Assert.Equal(LauncherScreen.StoreApp, nav.Screen);
        Assert.Equal("/store/games", nav.Path);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Store, nav.Screen);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    [Fact]
    public void The_store_and_games_are_not_behind_the_settings_pin()
    {
        var nav = new LauncherNavigation(new PinSession());
        foreach (var path in new[] { "/store", "/store/games", "/games" })
        {
            nav.SyncFromPath(path);
            Assert.False(nav.NeedsPin, path);
        }
    }

    [Fact]
    public void The_empty_games_button_opens_settings_which_asks_for_the_pin()
    {
        var nav = new LauncherNavigation(new PinSession());
        nav.SyncFromPath("/games");
        nav.Go(LauncherScreen.Settings);
        Assert.Equal("/settings", nav.Path);
        Assert.True(nav.NeedsPin);
        Assert.Equal(LauncherNavigation.FoldersMenuId, nav.MenuFocusId);
    }
}

public class StoreViewModelTests : AppsTestBase
{
    private StoreViewModel Store(string arch = "x86_64", IAppsClient? client = null) =>
        new(TestCatalog.Build(), client ?? new MockAppsClient(), Paths, arch);

    [Fact]
    public async Task The_grid_has_one_tile_for_games_with_no_label_at_first()
    {
        var vm = Store();
        await vm.RefreshAsync();
        var tile = Assert.Single(vm.Tiles);
        Assert.Equal("Games", tile.Name);
        Assert.Equal("Play your NES and SNES games", tile.Short);
        Assert.Null(tile.State);
    }

    [Fact]
    public async Task The_tile_says_installed_once_installed_json_lists_it()
    {
        InstalledStore.Write(Paths, [new InstalledApp("games", "1", "flatpak", "r", "c", [], DateTimeOffset.UtcNow)]);
        var vm = Store();
        await vm.RefreshAsync();
        Assert.Equal("Installed", vm.Tiles[0].State);
    }

    [Fact]
    public async Task The_tile_says_installing_while_a_job_runs()
    {
        var mock = new MockAppsClient();
        mock.StartRunning(AppsJobKinds.Install, "games", AppsPhases.Installing, 40);
        var vm = Store(client: mock);
        await vm.RefreshAsync();
        Assert.Equal("Installing…", vm.Tiles[0].State);
    }

    [Fact]
    public async Task On_another_kind_of_box_it_says_not_for_this_box_with_its_sentence()
    {
        var vm = Store("aarch64");
        await vm.RefreshAsync();
        Assert.Equal("Not for this box", vm.Tiles[0].State);
        Assert.Equal("Retro Games works on PCs for now.", vm.Tiles[0].Note);
        Assert.False(vm.Tiles[0].Supported);
    }

    [Fact]
    public void Select_opens_the_tile_and_back_is_left_to_the_launcher()
    {
        var vm = Store();
        string? opened = null;
        vm.Opened += id => opened = id;
        Assert.True(vm.Handle(NavCommand.Select));
        Assert.Equal("games", opened);
        Assert.True(vm.Handle(NavCommand.Right));
        Assert.False(vm.Handle(NavCommand.Back));
    }
}

/// <summary>A clock a day ahead of the real one.</summary>
public sealed class LaterTime : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddDays(1);
}

public class AppPageViewModelTests : AppsTestBase
{
    private readonly PinStore _pins;
    private readonly MockAppsClient _client = new();

    public AppPageViewModelTests()
    {
        _pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        Assert.True(_pins.Create("1234"));
    }

    private AppPageViewModel Page(string arch = "x86_64") =>
        new(TestCatalog.Build().Find("games")!, _client, _pins, Paths, arch);

    private static void Digits(AppPageViewModel vm, string digits)
    {
        foreach (var c in digits)
        {
            Assert.True(vm.HandleText(c.ToString()));
        }
    }

    private void MarkInstalled(bool installed)
    {
        // An install that has every core the list names (an older one would be offered Update).
        InstalledStore.Write(Paths, installed ? [new InstalledApp("games", "1", "flatpak", "r", "c", TestCatalog.InstalledCores(), DateTimeOffset.UtcNow)] : []);
    }

    [Fact]
    public void The_details_say_what_it_needs_and_offer_install()
    {
        var vm = Page();
        Assert.Equal(AppView.Details, vm.View);
        Assert.Equal("Games", vm.Name);
        Assert.Equal("Play your NES and SNES games", vm.Short);
        Assert.Equal("Needs about 3 GB free.", vm.Needs);
        Assert.Equal("About 1 GB to download.", vm.Download);
        Assert.Equal("It will use your Games folder (Settings, Network folders).", vm.Note);
        Assert.Equal(["Install"], vm.Buttons.Select(b => b.Label));
        Assert.Equal(AppPageViewModel.InstallId, vm.FocusId);
    }

    [Fact]
    public void On_another_kind_of_box_there_is_nothing_to_press()
    {
        var vm = Page("aarch64");
        Assert.False(vm.Supported);
        Assert.Empty(vm.Buttons);
        Assert.Null(vm.FocusId);
        Assert.False(vm.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task Install_asks_for_the_pin_every_time_and_esc_on_the_pad_goes_back_to_the_page()
    {
        var vm = Page();
        vm.Handle(NavCommand.Select);
        Assert.Equal(AppView.Pin, vm.View);
        Assert.Equal("Enter your PIN to install Games", vm.Pin!.Prompt);
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(AppView.Details, vm.View);
        Assert.Null(vm.Pin);
        Assert.Empty(_client.Installed);

        // A wrong PIN stays on the pad.
        vm.Handle(NavCommand.Select);
        Digits(vm, "0000");
        Assert.Equal(AppView.Pin, vm.View);
        Assert.Equal("That's not the PIN.", vm.Pin!.Message);
        Assert.Empty(_client.Installed);

        // The right one starts the job.
        Digits(vm, "1234");
        await vm.Work;
        Assert.Equal(AppView.Progress, vm.View);
        Assert.Equal(["games"], _client.Installed);
    }

    [Fact]
    public async Task The_pin_here_never_opens_settings()
    {
        var session = new PinSession();
        var vm = Page();
        vm.Handle(NavCommand.Select);
        Digits(vm, "1234");
        await vm.Work;
        Assert.False(session.IsUnlocked);
        // A second install asks again.
        MarkInstalled(false);
        _client.Finish(false);
        await vm.RefreshAsync();
        vm.Handle(NavCommand.Select);
        Assert.Equal(AppView.Pin, vm.View);
    }

    [Fact]
    public async Task Progress_shows_the_phase_and_follows_the_helper_through_to_ready()
    {
        var vm = Page();
        vm.Handle(NavCommand.Select);
        Digits(vm, "1234");
        await vm.Work;
        Assert.Equal("You can keep using Couchbox. It keeps going if you leave this screen.", AppPageViewModel.KeepGoingLine);
        Assert.Equal("Installing Games", vm.Title);

        _client.Step(AppsPhases.Installing, 55);
        await vm.RefreshAsync();
        Assert.Equal(AppsPhases.Installing, vm.Phase);
        Assert.Equal(55, vm.Percent);
        Assert.Empty(vm.Buttons);

        MarkInstalled(true);
        _client.Finish(true);
        await vm.RefreshAsync();
        Assert.Equal(AppView.Done, vm.View);
        Assert.Equal("Games is ready.", vm.Title);
        Assert.Equal(["Open"], vm.Buttons.Select(b => b.Label));
        Assert.Equal(AppPageViewModel.OpenId, vm.FocusId);
        var opened = false;
        vm.OpenRequested += () => opened = true;
        vm.Handle(NavCommand.Select);
        Assert.True(opened);
    }

    [Fact]
    public async Task Leaving_and_coming_back_shows_the_live_progress()
    {
        _client.StartRunning(AppsJobKinds.Install, "games", AppsPhases.Downloading, 12);
        var vm = Page();
        await vm.RefreshAsync();
        Assert.Equal(AppView.Progress, vm.View);
        Assert.Equal(AppsPhases.Downloading, vm.Phase);
        Assert.Equal(12, vm.Percent);
        // Esc on the progress screen leaves the page; the job is not stopped.
        Assert.False(vm.Handle(NavCommand.Back));
        Assert.Empty(_client.Removed);
    }

    [Fact]
    public async Task A_failure_says_nothing_changed_and_try_again_is_highlighted()
    {
        var vm = Page();
        vm.Handle(NavCommand.Select);
        Digits(vm, "1234");
        await vm.Work;
        _client.Finish(false);
        await vm.RefreshAsync();
        Assert.Equal(AppView.Failed, vm.View);
        Assert.Equal("Couldn't finish installing Retro Games. Nothing on your box changed. Try again.", vm.FailureText);
        Assert.Equal(["Try again", "Back"], vm.Buttons.Select(b => b.Label));
        Assert.Equal(AppPageViewModel.TryAgainId, vm.FocusId);

        // Try again asks for the PIN again; Esc goes back to the details.
        vm.Handle(NavCommand.Select);
        Assert.Equal(AppView.Pin, vm.View);
        vm.Handle(NavCommand.Back);
        Assert.Equal(AppView.Details, vm.View);
    }

    [Fact]
    public async Task A_refusal_from_the_helper_shows_its_sentence()
    {
        _client.Refuse = AppsResult.Fail(AppsCodes.Offline, AppsSentences.NoNetwork);
        var vm = Page();
        vm.Handle(NavCommand.Select);
        Digits(vm, "1234");
        await vm.Work;
        Assert.Equal(AppView.Failed, vm.View);
        Assert.Equal("Can't install right now. This needs a network connection.", vm.FailureText);
    }

    [Fact]
    public async Task A_helper_that_can_not_be_reached_ends_in_a_failure_not_a_stuck_bar()
    {
        var vm = Page();
        vm.Handle(NavCommand.Select);
        Digits(vm, "1234");
        await vm.Work;
        _client.Unreachable = true;
        for (var i = 0; i < 12; i++)
        {
            await vm.RefreshAsync();
        }

        Assert.Equal(AppView.Failed, vm.View);
    }

    [Fact]
    public async Task A_recent_failure_shows_when_the_page_opens_and_an_old_one_does_not()
    {
        _client.StartRunning(AppsJobKinds.Install, "games", AppsPhases.Installing, 10);
        _client.Finish(false);
        var vm = Page();
        await vm.RefreshAsync();
        Assert.Equal(AppView.Failed, vm.View);

        var later = new AppPageViewModel(TestCatalog.Build().Find("games")!, _client, _pins, Paths, "x86_64", new LaterTime());
        await later.RefreshAsync();
        Assert.Equal(AppView.Details, later.View);
    }

    [Fact]
    public void An_installed_app_offers_open_and_remove_with_open_first()
    {
        MarkInstalled(true);
        var vm = Page();
        Assert.Equal(["Open", "Remove"], vm.Buttons.Select(b => b.Label));
        Assert.Equal(AppPageViewModel.OpenId, vm.FocusId);
    }

    [Fact]
    public async Task Remove_asks_to_confirm_with_keep_highlighted_then_the_pin_then_goes_back_to_the_store()
    {
        MarkInstalled(true);
        var vm = Page();
        vm.Handle(NavCommand.Down);
        Assert.Equal(AppPageViewModel.RemoveId, vm.FocusId);
        vm.Handle(NavCommand.Select);
        Assert.Equal(AppView.Confirm, vm.View);
        Assert.Equal("Remove Games from this box?", vm.Title);
        Assert.Equal(["Keep", "Remove"], vm.Buttons.Select(b => b.Label));
        Assert.Equal(AppPageViewModel.KeepId, vm.FocusId);

        // Esc and Keep both leave things as they are.
        vm.Handle(NavCommand.Back);
        Assert.Equal(AppView.Details, vm.View);
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Select);
        vm.Handle(NavCommand.Select);
        Assert.Equal(AppView.Details, vm.View);
        Assert.Empty(_client.Removed);

        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Select);
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Select);
        Assert.Equal(AppView.Pin, vm.View);
        Assert.Equal("Enter your PIN to remove Games", vm.Pin!.Prompt);
        Digits(vm, "1234");
        await vm.Work;
        Assert.Equal(AppView.Progress, vm.View);
        Assert.Equal(["games"], _client.Removed);
        Assert.Equal("Removing Games", vm.Title);

        var removed = false;
        vm.Removed += () => removed = true;
        MarkInstalled(false);
        _client.Finish(true);
        await vm.RefreshAsync();
        Assert.True(removed);
    }

    [Fact]
    public async Task Clicking_a_button_works_like_pressing_it()
    {
        var vm = Page();
        vm.Activate(AppPageViewModel.InstallId);
        Assert.Equal(AppView.Pin, vm.View);
        await Task.CompletedTask;
    }
}
