using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.37: the generic "&lt;App&gt; updates" screen model (opened from an app's own settings).</summary>
public class AppUpdatePageModelTests : AppsTestBase
{
    private readonly ScriptedApps _client;
    private readonly FixedCatalogSource _catalog = new(TestCatalog.BuildWithArcade());
    private bool _game;
    private bool _osBusy;

    public AppUpdatePageModelTests()
    {
        _client = new ScriptedApps(Paths) { OnDone = () => InstallCores(AllCores()) };
    }

    private static List<InstalledCore> OldCores() =>
        [new("fceumm_libretro.so", TestCatalog.Sha(TestCatalog.Nes)), new("snes9x_libretro.so", TestCatalog.Sha(TestCatalog.Snes))];

    private static List<InstalledCore> AllCores() => [.. OldCores(), new("mame2010_libretro.so", TestCatalog.Sha(TestCatalog.Mame))];

    private void InstallCores(List<InstalledCore> cores) =>
        InstalledStore.Write(Paths, [new InstalledApp("games", "1", "flatpak", "r", "c", cores, DateTimeOffset.UtcNow)]);

    private AppUpdatePageModel Make(string id = "games", string arch = "x86_64", IAppsClient? client = null) => new(
        id, _catalog, client ?? _client, Paths, arch, () => _game, () => _osBusy,
        poll: TimeSpan.FromMilliseconds(1), limit: TimeSpan.FromSeconds(10));

    [Fact]
    public void Up_to_date_says_so_and_offers_only_Back_which_is_focusable()
    {
        InstallCores(AllCores());
        var page = Make();
        Assert.Equal("Games updates", page.Title);
        Assert.Equal("Up to date", page.StatusLine);
        Assert.False(page.CanUpdate);
        Assert.Equal(["Back"], page.Rows);
        var back = 0;
        page.BackRequested += () => back++;
        Assert.True(page.Handle(NavCommand.Select));
        Assert.Equal(1, back);
        // Back, Home and Menu are the launcher's.
        Assert.False(page.Handle(NavCommand.Back));
        Assert.False(page.Handle(NavCommand.Home));
    }

    [Fact]
    public void A_pending_update_shows_its_reason_and_an_Update_button()
    {
        InstallCores(OldCores());
        var page = Make();
        Assert.Equal("Update available: new arcade emulator", page.StatusLine);
        Assert.True(page.CanUpdate);
        Assert.Equal(["Update"], page.Rows);
    }

    [Fact]
    public async Task Update_sends_the_install_request_shows_progress_and_ends_Up_to_date()
    {
        InstallCores(OldCores());
        var page = Make();
        var seen = new List<string>();
        page.Changed += () => seen.Add(page.StatusLine);
        page.Handle(NavCommand.Select);
        Assert.Equal(AppUpdateView.Updating, page.View);
        Assert.StartsWith("Updating… ", page.StatusLine);
        Assert.False(page.CanUpdate);
        await page.Running;

        Assert.Equal(["games"], _client.Installs);
        Assert.Contains("Updating… 40%", seen);
        Assert.Equal("Up to date", page.StatusLine);
        Assert.Equal(AppUpdateView.Ready, page.View);
        Assert.Equal(["Back"], page.Rows);
        Assert.Empty(AppUpdates.Pending(_catalog.Catalog, InstalledStore.Read(Paths), "x86_64"));

        // Pressing again does nothing harmful: it is Back now.
        page.Handle(NavCommand.Select);
        Assert.Single(_client.Installs);
    }

    [Theory]
    [InlineData(AppsCodes.Offline, "Couldn't update. Check the network and try again.")]
    [InlineData(AppsCodes.Space, "Not enough room to update. Free some space and try again.")]
    [InlineData(AppsCodes.Failed, "Couldn't update. Try again.")]
    public async Task A_refused_update_says_why_in_plain_words_and_can_be_tried_again(string code, string text)
    {
        InstallCores(OldCores());
        _client.Refuse = AppsResult.Fail(code, "technical words");
        var page = Make();
        page.Handle(NavCommand.Select);
        await page.Running;
        Assert.Equal(text, page.StatusLine);
        Assert.Equal(["Update"], page.Rows);

        _client.Refuse = null;
        page.Handle(NavCommand.Select);
        await page.Running;
        Assert.Equal("Up to date", page.StatusLine);
    }

    [Fact]
    public async Task A_job_that_ends_failed_or_a_throwing_helper_shows_a_short_line_never_an_exception()
    {
        InstallCores(OldCores());
        _client.JobFails = true;
        var page = Make();
        page.Handle(NavCommand.Select);
        await page.Running;
        Assert.Equal(AppUpdatePageModel.FailedText, page.StatusLine);

        _client.JobFails = false;
        _client.Throw = new InvalidOperationException("boom");
        page.Handle(NavCommand.Select);
        await page.Running;
        Assert.Equal(AppUpdatePageModel.FailedText, page.StatusLine);
        Assert.DoesNotContain("boom", page.StatusLine);
    }

    [Fact]
    public void A_playing_game_and_a_busy_os_update_refuse_to_start_and_say_so()
    {
        InstallCores(OldCores());
        var page = Make();
        _game = true;
        page.Handle(NavCommand.Select);
        Assert.Equal("A game is playing. Update when it is over.", page.StatusLine);
        Assert.Equal(AppUpdateView.Ready, page.View);
        Assert.Empty(_client.Installs);

        _game = false;
        _osBusy = true;
        page.Handle(NavCommand.Select);
        Assert.Equal("Couchbox is updating. Try again in a few minutes.", page.StatusLine);
        Assert.Empty(_client.Installs);
        Assert.Equal(["Update"], page.Rows);
    }

    [Fact]
    public async Task Another_apps_job_running_is_waited_for_and_then_the_update_runs()
    {
        InstallCores(OldCores());
        _client.ExternalJob = true;
        var page = Make();
        page.Handle(NavCommand.Select);
        for (var i = 0; i < 200 && page.StatusLine != AppUpdatePageModel.WaitingText; i++)
        {
            await Task.Delay(5);
        }

        Assert.Equal("Waiting for another update to finish…", page.StatusLine);
        Assert.Empty(_client.Installs);
        _client.ExternalJob = false;
        await page.Running;
        Assert.Equal(["games"], _client.Installs);
        Assert.Equal("Up to date", page.StatusLine);
    }

    [Fact]
    public async Task An_apps_job_that_never_ends_is_given_up_on_with_a_failure_line()
    {
        InstallCores(OldCores());
        _client.ExternalJob = true;
        var page = new AppUpdatePageModel("games", _catalog, _client, Paths, "x86_64", poll: TimeSpan.FromMilliseconds(1), limit: TimeSpan.FromMilliseconds(30));
        page.Handle(NavCommand.Select);
        await page.Running;
        Assert.Equal(AppUpdatePageModel.FailedText, page.StatusLine);
        Assert.Empty(_client.Installs);
    }

    [Fact]
    public void Not_installed_and_a_Pi_show_Not_installed_with_Back_and_never_an_error()
    {
        var none = Make();
        Assert.Equal("Not installed.", none.StatusLine);
        Assert.Equal(["Back"], none.Rows);
        Assert.False(none.CanUpdate);

        InstallCores(OldCores());
        var pi = Make(arch: "aarch64");
        Assert.False(pi.Present);
        Assert.Equal("Not installed.", pi.StatusLine);
        Assert.Equal(["Back"], pi.Rows);
        Assert.Empty(_client.Installs);

        var unknown = Make("nothing-here");
        Assert.Equal("nothing-here updates", unknown.Title);
        Assert.Equal("Not installed.", unknown.StatusLine);
        pi.Handle(NavCommand.Select);
        Assert.Empty(_client.Installs);
    }

    [Fact]
    public async Task The_pending_state_is_read_again_after_a_job_and_by_Reload()
    {
        InstallCores(OldCores());
        var page = Make();
        Assert.True(page.CanUpdate);
        InstallCores(AllCores());
        Assert.True(page.CanUpdate);
        page.Reload();
        Assert.False(page.CanUpdate);
        Assert.Equal("Up to date", page.StatusLine);

        // The helper forgetting the job while the disk shows it worked counts as done.
        InstallCores(OldCores());
        var forgetful = new ScriptedApps(Paths) { OnDone = () => InstallCores(AllCores()), RunningPolls = 0 };
        var again = Make(client: forgetful);
        again.Handle(NavCommand.Select);
        await again.Running;
        Assert.Equal("Up to date", again.StatusLine);
    }

    [Fact]
    public async Task Leaving_the_page_stops_watching_and_never_throws()
    {
        InstallCores(OldCores());
        _client.RunningPolls = 100000;
        var page = Make();
        page.Handle(NavCommand.Select);
        page.Dispose();
        await page.Running.WaitAsync(TimeSpan.FromSeconds(10));
    }
}

/// <summary>0.6.37: the screen's route, PIN gating and the way back, in the launcher's navigation.</summary>
public class AppUpdatesNavigationTests
{
    private static LauncherNavigation At(string path, bool locked = false)
    {
        var session = new PinSession();
        var nav = new LauncherNavigation(session);
        nav.SyncFromPath(path);
        if (!locked)
        {
            session.Unlock();
        }

        return nav;
    }

    [Fact]
    public void The_route_is_apps_id_updates_and_it_is_behind_the_pin()
    {
        var nav = At("/apps/games/updates", locked: true);
        Assert.Equal(LauncherScreen.AppUpdates, nav.Screen);
        Assert.Equal("games", nav.AppUpdatesId);
        Assert.Equal("/apps/games/updates", nav.Path);
        Assert.True(nav.NeedsPin);

        nav.SyncFromPath("/apps/plex/updates");
        Assert.Equal(LauncherScreen.AppUpdates, nav.Screen);
        Assert.Equal("/apps/plex/updates", nav.Path);
    }

    [Theory]
    [InlineData("/apps/updates")]
    [InlineData("/apps//updates")]
    [InlineData("/apps/Games/updates")]
    [InlineData("/apps/a/b/updates")]
    [InlineData("/apps/games")]
    [InlineData("/apps/-x/updates")]
    [InlineData("/app-updates")]
    public void Anything_else_is_Home(string path)
    {
        Assert.Equal(LauncherScreen.Home, At(path).Screen);
    }

    [Fact]
    public void It_is_not_in_main_settings()
    {
        Assert.DoesNotContain("updates-app", LauncherNavigation.MenuEntries);
        Assert.Equal(11, LauncherNavigation.MenuEntries.Length);
        var nav = new LauncherNavigation();
        Assert.DoesNotContain(nav.Menu, m => m.Contains("app-updates") || m.Contains("games-updates"));
    }

    [Fact]
    public void Opened_from_settings_it_shows_only_behind_the_pin_and_a_locked_pad_Esc_goes_back_to_Retro_Games()
    {
        var session = new PinSession();
        var nav = new LauncherNavigation(session);
        nav.OpenAppUpdates("games");
        Assert.Equal("/apps/games/updates", nav.Path);
        Assert.True(nav.NeedsPin);
        Assert.False(session.IsUnlocked);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Games, nav.Screen);
        Assert.Equal(GamesViewModel.SettingsId, nav.TakeGamesReturnEntry());
    }

    [Fact]
    public void Back_returns_to_Retro_Games_settings_with_the_Updates_row_highlighted_once()
    {
        var nav = At("/apps/games/updates");
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.GameSettings, nav.Screen);
        Assert.True(nav.TakeGameSettingsUpdatesReturn());
        Assert.False(nav.TakeGameSettingsUpdatesReturn());
        Assert.False(nav.TakeGameSettingsReturn());
    }

    [Fact]
    public void Back_from_the_Retro_Games_settings_still_returns_to_Retro_Games_after_the_Updates_screen()
    {
        var session = new PinSession();
        var nav = new LauncherNavigation(session);
        nav.SyncFromPath("/games/settings");
        session.Unlock();
        nav.OpenAppUpdates("games");
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.GameSettings, nav.Screen);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Games, nav.Screen);
        Assert.Equal(GamesViewModel.SettingsId, nav.TakeGamesReturnEntry());
        Assert.False(session.IsUnlocked);
    }

    [Fact]
    public void Home_goes_Home_locks_the_pin_and_clears_the_return_marks_even_when_the_page_keeps_Back()
    {
        var session = new PinSession();
        var nav = new LauncherNavigation(session);
        nav.SyncFromPath("/apps/games/updates");
        session.Unlock();
        nav.Page = new Keeps();
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.AppUpdates, nav.Screen);
        nav.Apply(NavCommand.Home);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.False(session.IsUnlocked);
        Assert.Null(nav.TakeGamesReturnEntry());
        Assert.False(nav.TakeGameSettingsUpdatesReturn());
    }

    [Fact]
    public void The_menu_key_goes_back_through_Home_to_Settings()
    {
        var nav = At("/apps/games/updates");
        nav.Apply(NavCommand.OpenSettings);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
    }

    [Fact]
    public void Without_Retro_Games_the_games_screen_goes_Home_but_another_app_id_is_left_alone()
    {
        var nav = new LauncherNavigation { GamesInstalledCheck = () => false };
        nav.SyncFromPath("/apps/games/updates");
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.True(nav.GamesPathBlocked);

        nav.SyncFromPath("/apps/plex/updates");
        Assert.Equal(LauncherScreen.AppUpdates, nav.Screen);
        Assert.False(nav.GamesPathBlocked);

        var installed = new LauncherNavigation { GamesInstalledCheck = () => true };
        installed.SyncFromPath("/apps/games/updates");
        Assert.Equal(LauncherScreen.AppUpdates, installed.Screen);
    }

    [Fact]
    public void A_bad_id_is_never_taken_from_a_caller()
    {
        var nav = new LauncherNavigation();
        nav.OpenAppUpdates("../../etc");
        Assert.Equal("games", nav.AppUpdatesId);
    }

    private sealed class Keeps : INavPage
    {
        public bool Handle(NavCommand command) => command == NavCommand.Back;

        public bool HandleText(string key) => false;
    }
}
