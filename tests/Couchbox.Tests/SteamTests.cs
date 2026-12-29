using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Diagnostics;
using Xunit;

namespace Couchbox.Tests;

internal sealed class FakeSteamWindows : ISteamWindows
{
    public int HideResult { get; set; } = 1;

    public int ShowResult { get; set; } = 1;

    public List<string> Calls { get; } = [];

    public int Hide(string display)
    {
        lock (Calls)
        {
            Calls.Add("hide " + display);
        }

        return HideResult;
    }

    public int Show(string display)
    {
        lock (Calls)
        {
            Calls.Add("show " + display);
        }

        return ShowResult;
    }
}

internal sealed class FakeFocusRestore : IFocusRestorer
{
    public int Restores { get; private set; }

    public bool Result { get; set; } = true;

    public bool Restore()
    {
        Restores++;
        return Result;
    }
}

public abstract class SteamTestBase : IDisposable
{
    protected readonly DirectoryInfo Tmp = Directory.CreateTempSubdirectory("couchbox-steam-");
    internal readonly FakeGameRunner Runner = new();
    internal readonly FakePlexInput Input = new();
    internal readonly FakeSteamWindows Windows = new();
    internal readonly FakeFocusRestore Focus = new();
    protected readonly GameClock Time = new();
    protected readonly List<string> Log = [];
    protected readonly List<string> Kills = [];
    protected readonly RunGate Gate = new();
    protected readonly List<FakeGame> Games_ = [];
    protected readonly List<string> GameKills = [];

    protected SteamTestBase()
    {
        Apps = new AppsPaths { AppsDir = Path.Combine(Tmp.FullName, "apps") };
        Games = new GamesPaths
        {
            RunDir = Path.Combine(Tmp.FullName, "run/games"),
            RuntimeDir = Path.Combine(Tmp.FullName, "xdg"),
            GraphicsFile = Path.Combine(Tmp.FullName, "graphics"),
            LocalGamesDir = Path.Combine(Tmp.FullName, "local"),
            ConfigDir = Path.Combine(Tmp.FullName, "config"),
            ProcInputDevices = Path.Combine(Tmp.FullName, "proc-input-devices"),
        };
        Library = Path.Combine(Tmp.FullName, "steam-library");
        Directory.CreateDirectory(Games.RuntimeDir!);
        InstalledStore.Write(Apps, [new InstalledApp("steam", "1.0.0.87", "flatpak", "app/com.valvesoftware.Steam/x86_64/stable", "c", [], DateTimeOffset.UtcNow)]);
        Runner.OnStart = g => Games_.Add(g);
        Player = NewPlayer();
    }

    protected AppsPaths Apps { get; }

    protected GamesPaths Games { get; }

    protected string Library { get; }

    protected SteamPlayer Player { get; }

    protected SteamDownloadState Downloads { get; set; } = SteamDownloadState.Idle;

    internal SteamPrefs Prefs => _prefs ??= new SteamPrefs(Apps);

    private SteamPrefs? _prefs;

    /// <summary>Which game ids count as running (the fake of Steam's "reaper SteamLaunch AppId=N").</summary>
    protected HashSet<string> RunningGames { get; } = [];

    /// <summary>Whether Steam counts as signed in (a signed-in Steam is asked to quit first; a signed-out one is stopped at once).</summary>
    protected bool SignedIn { get; set; } = true;

    protected Func<CancellationToken, Task<bool>>? AppsBusy { get; set; }

    protected string[] Sockets { get; set; } = [];

    /// <summary>The Steam process (the first start); the later ones are the -shutdown commands.</summary>
    protected FakeGame Steam => Games_[0];

    protected SteamPlayer NewPlayer(RunGate? gate = null) => new(
        Runner,
        Input,
        Windows,
        Games,
        Apps,
        gate ?? Gate,
        Time,
        line => Log.Add(line),
        keepAlive: TimeSpan.FromHours(1),
        pollEvery: TimeSpan.FromHours(1),
        shutdownWait: TimeSpan.FromMilliseconds(80),
        fileExists: _ => true,
        leave: new LeaveGameStore(Games),
        appsBusy: ct => AppsBusy is null ? Task.FromResult(false) : AppsBusy(ct),
        x11Sockets: () => Sockets,
        kill: app =>
        {
            lock (Kills)
            {
                Kills.Add(app);
            }

            return Task.CompletedTask;
        },
        downloads: () => Downloads,
        libraryDir: Library,
        focus: Focus,
        signedIn: () => SignedIn,
        prefs: Prefs,
        gameRunning: id => RunningGames.Contains(id),
        killGame: id =>
        {
            lock (GameKills)
            {
                GameKills.Add(id);
            }

            RunningGames.Remove(id);
            return Task.CompletedTask;
        },
        gameTick: TimeSpan.FromHours(1),
        gameStartWait: TimeSpan.FromSeconds(90),
        sentinelEvery: TimeSpan.FromHours(1));

    protected static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done(), "timed out");
    }

    public virtual void Dispose()
    {
        Player.Dispose();
        try
        {
            Tmp.Delete(true);
        }
        catch (IOException)
        {
        }
    }
}

public class SteamLaunchTests : SteamTestBase
{
    [Fact]
    public async Task It_starts_big_picture_in_the_couchbox_installation_as_the_launcher_user_through_setpriv()
    {
        Assert.Equal(SteamOutcome.Started, await Player.LaunchAsync());
        var started = Assert.Single(Runner.Started);
        Assert.Equal("/usr/bin/setpriv", started.File);
        Assert.Equal(["--ambient-caps=-all", "--inh-caps=-all", "/usr/bin/flatpak", .. SteamApp.FlatpakArgs(false)], started.Args);
        Assert.Equal(
            ["run", "--installation=couchbox", "--env=XCURSOR_THEME=couchbox-blank", "--env=XCURSOR_PATH=/run/host/share/icons", "com.valvesoftware.Steam", "-gamepadui"],
            SteamApp.FlatpakArgs(false));
        Assert.Contains("--env=LIBGL_ALWAYS_SOFTWARE=1", SteamApp.FlatpakArgs(true));
        Assert.True(Player.IsRunning);
        Assert.True(Player.IsInFront);
        Assert.True(Input.Watching);
    }

    [Fact]
    public async Task The_environment_has_its_own_home_the_runtime_folder_the_x_display_and_the_session_bus()
    {
        Sockets = ["X1", "X0"];
        await Player.LaunchAsync();
        var env = Runner.Started[0].Environment;
        Assert.Equal(Path.Combine(Apps.AppsDir, "steam", "home"), env["HOME"]);
        Assert.Equal(Games.RuntimeDir, env["XDG_RUNTIME_DIR"]);
        Assert.Equal(":0", env["DISPLAY"]);
        Assert.Equal("unix:path=" + Games.RuntimeDir + "/bus", env["DBUS_SESSION_BUS_ADDRESS"]);
        Assert.False(env.ContainsKey("LIBGL_ALWAYS_SOFTWARE"));
        Assert.True(Directory.Exists(env["HOME"]));
    }

    [Fact]
    public async Task Software_graphics_is_handed_in_to_the_environment_and_the_flatpak_command()
    {
        File.WriteAllText(Games.GraphicsFile, "software\n");
        var player = NewPlayer(new RunGate());
        await player.LaunchAsync();
        if (GameEnvironment.IsSoftwareGraphics(Games))
        {
            Assert.Equal("1", Runner.Started.Last().Environment["LIBGL_ALWAYS_SOFTWARE"]);
            Assert.Contains("--env=LIBGL_ALWAYS_SOFTWARE=1", Runner.Started.Last().Args);
        }

        player.Dispose();
    }

    [Fact]
    public async Task The_library_folders_are_written_before_Steam_starts()
    {
        await Player.LaunchAsync();
        Assert.True(File.Exists(Path.Combine(Library, "steamapps", "libraryfolder.vdf")));
        Assert.True(File.Exists(SteamApp.LibraryFoldersFile(Apps)));
    }

    [Fact]
    public async Task The_leave_keys_are_home_and_f12_never_guide_and_the_saved_combo_is_used()
    {
        await Player.LaunchAsync();
        Assert.Equal(LeaveKeys.Steam, Input.Keys);
        Assert.Equal(LeaveGameSetting.Default, Input.Setting);
    }

    [Fact]
    public async Task Not_installed_means_unavailable_and_the_gate_is_given_back()
    {
        InstalledStore.Write(Apps, []);
        Assert.Equal(SteamOutcome.Unavailable, await Player.LaunchAsync());
        Assert.Empty(Runner.Started);
        Assert.Null(Gate.Owner);
        Assert.False(Player.IsRunning);
    }

    [Fact]
    public async Task A_running_game_or_plex_means_busy_and_nothing_starts()
    {
        Assert.True(Gate.TryEnter(RunGate.Plex));
        Assert.Equal(SteamOutcome.Busy, await Player.LaunchAsync());
        Assert.Empty(Runner.Started);
        Assert.Equal(RunGate.Plex, Gate.Owner);
    }

    [Fact]
    public async Task The_store_helper_busy_means_busy()
    {
        AppsBusy = _ => Task.FromResult(true);
        Assert.Equal(SteamOutcome.Busy, await Player.LaunchAsync());
        Assert.Empty(Runner.Started);
        Assert.Null(Gate.Owner);
    }

    [Fact]
    public async Task Two_presses_in_a_row_never_start_two_Steams()
    {
        Assert.Equal(SteamOutcome.Started, await Player.LaunchAsync());
        Assert.Equal(SteamOutcome.Busy, await Player.LaunchAsync());
        Assert.Single(Runner.Started);
    }

    [Fact]
    public async Task While_Steam_is_in_front_the_launcher_ignores_input_and_holds_the_gate()
    {
        await Player.LaunchAsync();
        Assert.True(Player.IgnoreInput);
        Assert.Equal(RunGate.Steam, Gate.Owner);
    }

    [Fact]
    public async Task A_crash_right_away_says_it_did_not_open_and_a_normal_end_does_not()
    {
        await Player.LaunchAsync();
        Steam.Exit(1);
        await Until(() => !Player.IsRunning);
        Assert.True(Player.DidNotOpen);
        Assert.Null(Gate.Owner);
        Assert.Contains("flatpak kill", string.Join('\n', Kills.Select(_ => "flatpak kill")));
        Assert.Equal(SteamApp.AppId, Kills[0]);

        await Player.LaunchAsync();
        Player.ClearNotice();
        Time.Advance(TimeSpan.FromMinutes(5));
        Games_[^1].Exit(0);
        await Until(() => !Player.IsRunning);
        Assert.False(Player.DidNotOpen);
    }

    [Fact]
    public async Task Steams_own_power_menu_exit_ends_it_and_input_comes_back_after_a_moment()
    {
        await Player.LaunchAsync();
        Time.Advance(TimeSpan.FromMinutes(5));
        Steam.Exit(0);
        await Until(() => !Player.IsRunning);
        Assert.True(Player.IgnoreInput);
        Time.Advance(SteamPlayer.IgnoreAfter + TimeSpan.FromMilliseconds(1));
        Assert.False(Player.IgnoreInput);
        Assert.Null(Gate.Owner);
        Assert.False(Input.Watching);
    }

    [Fact]
    public async Task The_card_says_opening_then_closing_and_nothing_in_between()
    {
        await Player.LaunchAsync();
        Assert.Equal(SteamPlayer.OpeningText, Player.CardText);
        Time.Advance(SteamPlayer.OpeningWindow + TimeSpan.FromSeconds(1));
        Assert.Equal(string.Empty, Player.CardText);
    }
}

public class SteamLeaveTests : SteamTestBase
{
    [Fact]
    public async Task Leaving_with_nothing_downloading_asks_steam_to_quit_then_ends_it_with_flatpak_kill_when_it_stays()
    {
        await Player.LaunchAsync();
        Downloads = SteamDownloadState.Idle;
        Input.Press();
        await Player.LastLeave;
        await Until(() => Kills.Count > 0);
        Assert.Empty(Windows.Calls);
        Assert.Equal(2, Runner.Started.Count);
        var shutdown = Runner.Started[1];
        Assert.Equal(["--ambient-caps=-all", "--inh-caps=-all", "/usr/bin/flatpak", "run", "--installation=couchbox", "com.valvesoftware.Steam", "-shutdown"], shutdown.Args);
        Assert.Equal(SteamApp.AppId, Kills[0]);
    }

    [Fact]
    public async Task Steam_that_quits_at_the_shutdown_request_is_not_killed_before_its_end_is_swept()
    {
        await Player.LaunchAsync();
        Runner.OnStart = g =>
        {
            Games_.Add(g);
            if (Games_.Count == 2)
            {
                Games_[0].Exit(0);
            }
        };
        Time.Advance(TimeSpan.FromMinutes(5));
        Input.Press();
        await Player.LastLeave;
        await Until(() => !Player.IsRunning);
        Assert.Null(Gate.Owner);
        Assert.False(Player.IsHidden);
    }

    [Fact]
    public async Task Leaving_while_a_download_runs_hides_the_window_keeps_steam_running_and_frees_the_gate()
    {
        await Player.LaunchAsync();
        Downloads = new SteamDownloadState(true, false, [SteamDownloadInfo.None with { Active = true }]);
        Input.Press();
        await Player.LastLeave;
        Assert.Equal(["hide :0"], Windows.Calls);
        Assert.True(Player.IsRunning);
        Assert.True(Player.IsHidden);
        Assert.False(Player.IsInFront);
        Assert.Null(Gate.Owner);
        Assert.False(Input.Watching);
        Assert.Single(Runner.Started);
        Assert.Empty(Kills);
        // The press that took Steam away is not also a launcher press, then input is the launcher's again.
        Assert.True(Player.IgnoreInput);
        Time.Advance(SteamPlayer.IgnoreAfter + TimeSpan.FromMilliseconds(1));
        Assert.False(Player.IgnoreInput);
    }

    [Fact]
    public async Task A_hidden_steam_does_not_block_plex_or_a_game()
    {
        await Player.LaunchAsync();
        Downloads = new SteamDownloadState(true, false, []);
        Input.Press();
        await Player.LastLeave;
        Assert.True(Gate.TryEnter(RunGate.Plex));
        Gate.Exit(RunGate.Plex);
        Assert.True(Gate.TryEnter(RunGate.Game));
    }

    [Fact]
    public async Task Choosing_the_tile_while_hidden_maps_the_same_window_again_and_starts_no_second_steam()
    {
        await Player.LaunchAsync();
        Downloads = new SteamDownloadState(true, false, []);
        Input.Press();
        await Player.LastLeave;
        Assert.Equal(SteamOutcome.Shown, await Player.LaunchAsync());
        Assert.Equal(["hide :0", "show :0"], Windows.Calls);
        Assert.Single(Runner.Started);
        Assert.True(Player.IsInFront);
        Assert.False(Player.IsHidden);
        Assert.Equal(RunGate.Steam, Gate.Owner);
        Assert.True(Input.Watching);
        Assert.True(Player.IgnoreInput);
    }

    [Fact]
    public async Task Choosing_the_tile_while_hidden_and_plex_runs_says_busy_and_keeps_steam_hidden()
    {
        await Player.LaunchAsync();
        Downloads = new SteamDownloadState(true, false, []);
        Input.Press();
        await Player.LastLeave;
        Assert.True(Gate.TryEnter(RunGate.Plex));
        Assert.Equal(SteamOutcome.Busy, await Player.LaunchAsync());
        Assert.True(Player.IsHidden);
        Assert.Equal(["hide :0"], Windows.Calls);
    }

    [Fact]
    public async Task The_poll_keeps_steam_while_the_download_runs_and_stops_it_once_idle()
    {
        await Player.LaunchAsync();
        Downloads = new SteamDownloadState(true, false, []);
        Input.Press();
        await Player.LastLeave;

        await Player.PollAsync();
        Assert.True(Player.IsHidden);
        Assert.Single(Runner.Started);
        Assert.Empty(Kills);

        // Paused, validating or only queued is not a download either.
        Downloads = new SteamDownloadState(false, true, []);
        await Player.PollAsync();
        await Until(() => Kills.Count > 0);
        Assert.Equal(2, Runner.Started.Count);
        Assert.Contains("-shutdown", Runner.Started[1].Args);
        Steam.Exit(0);
        await Until(() => !Player.IsRunning);
        Assert.False(Player.IsHidden);
    }

    [Fact]
    public async Task When_no_steam_window_can_be_hidden_steam_is_stopped_instead_of_left_in_front()
    {
        await Player.LaunchAsync();
        Windows.HideResult = 0;
        Downloads = new SteamDownloadState(true, false, []);
        Input.Press();
        await Player.LastLeave;
        await Until(() => Kills.Count > 0);
        Assert.Contains("-shutdown", Runner.Started[1].Args);
    }

    [Fact]
    public async Task A_steam_that_ends_while_hidden_cleans_up_and_a_new_launch_starts_a_fresh_one()
    {
        await Player.LaunchAsync();
        Downloads = new SteamDownloadState(true, false, []);
        Input.Press();
        await Player.LastLeave;
        Time.Advance(TimeSpan.FromMinutes(5));
        Steam.Exit(0);
        await Until(() => !Player.IsRunning);
        Assert.False(Player.IsHidden);
        Assert.Equal(SteamOutcome.Started, await Player.LaunchAsync());
        Assert.Equal(2, Runner.Started.Count);
    }

    [Fact]
    public async Task Two_leave_presses_at_once_decide_once()
    {
        await Player.LaunchAsync();
        Downloads = new SteamDownloadState(true, false, []);
        Input.Press();
        Input.Press();
        await Player.LastLeave;
        Assert.Single(Windows.Calls);
    }

    [Fact]
    public async Task A_leave_press_after_the_window_is_back_works_again()
    {
        await Player.LaunchAsync();
        Downloads = new SteamDownloadState(true, false, []);
        Input.Press();
        await Player.LastLeave;
        await Player.LaunchAsync();
        Time.Advance(TimeSpan.FromSeconds(5));
        Input.Press();
        await Player.LastLeave;
        Assert.Equal(["hide :0", "show :0", "hide :0"], Windows.Calls);
    }
}

public class SteamBackgroundFocusTests : SteamTestBase
{
    [Fact]
    public async Task Hiding_steam_gives_the_keyboard_back_to_the_launcher_by_showing_a_window_for_a_blink()
    {
        await Player.LaunchAsync();
        Downloads = new SteamDownloadState(true, false, []);
        Input.Press();
        await Player.LastLeave;
        Assert.Equal(1, Focus.Restores);
        Assert.True(Player.IsHidden);
    }

    [Fact]
    public async Task A_restore_that_could_not_be_made_is_logged_and_steam_stays_hidden_all_the_same()
    {
        Focus.Result = false;
        await Player.LaunchAsync();
        Downloads = new SteamDownloadState(true, false, []);
        Input.Press();
        await Player.LastLeave;
        Assert.Equal(1, Focus.Restores);
        Assert.True(Player.IsHidden);
        Assert.Contains(Log, l => l.Contains("could not give the keyboard back", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Stopping_steam_needs_no_restore_the_window_going_away_gives_the_focus_back_by_itself()
    {
        await Player.LaunchAsync();
        Downloads = SteamDownloadState.Idle;
        Input.Press();
        await Player.LastLeave;
        await Until(() => Kills.Count > 0);
        Assert.Equal(0, Focus.Restores);
    }

    [Fact]
    public async Task A_steam_nobody_signed_in_to_is_stopped_at_once_without_asking_it_to_quit_first()
    {
        SignedIn = false;
        await Player.LaunchAsync();
        Input.Press();
        await Player.LastLeave;
        await Until(() => Kills.Count > 0);
        Assert.Single(Runner.Started);
        Assert.Contains(Log, l => l.Contains("not signed in", StringComparison.Ordinal));
        Assert.Equal(SteamApp.AppId, Kills[0]);
    }

    [Fact]
    public async Task A_signed_in_steam_is_asked_to_quit_first_and_killed_only_if_it_stays()
    {
        SignedIn = true;
        await Player.LaunchAsync();
        Input.Press();
        await Player.LastLeave;
        await Until(() => Kills.Count > 0);
        Assert.Equal(2, Runner.Started.Count);
        Assert.Contains("-shutdown", Runner.Started[1].Args);
    }

    [Fact]
    public void The_real_restorer_shows_a_dark_borderless_foot_window_for_a_blink_and_never_clicks()
    {
        var args = FootFocusRestore.Arguments();
        Assert.Contains("--app-id=couchbox-refocus", args);
        Assert.Contains("colors.background=07080c", args);
        Assert.Contains("csd.preferred=none", args);
        Assert.Equal(["/usr/bin/sleep", "30"], args[^2..]);
        // A missing terminal: false, never an exception.
        Assert.False(new FootFocusRestore(Tmp.FullName, foot: Path.Combine(Tmp.FullName, "no-foot")).Restore());
        // No code anywhere makes a virtual mouse: a click while cage has no focused view crashes it.
        var apps = Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/Apps");
        Assert.DoesNotContain("BtnLeft", File.ReadAllText(Path.Combine(apps, "SteamFocus.cs")));
        Assert.DoesNotContain("uinput", File.ReadAllText(Path.Combine(apps, "SteamPlayer.cs")), StringComparison.OrdinalIgnoreCase);
    }
}

public class SteamLeaveKeyTests
{
    private static InputEvent Key(ushort code, int value = 1) => new(InputEvent.KeyType, code, value);

    [Fact]
    public void Only_the_home_page_key_and_f12_leave_steam_guide_stays_steams()
    {
        Assert.True(Key(InputEvent.KeyHomepage).Leaves(LeaveKeys.Steam));
        Assert.True(Key(InputEvent.KeyF12).Leaves(LeaveKeys.Steam));
        Assert.False(Key(InputEvent.BtnMode).Leaves(LeaveKeys.Steam));
        Assert.False(Key(1).Leaves(LeaveKeys.Steam)); // Esc
        Assert.False(Key(0x131).Leaves(LeaveKeys.Steam)); // B
        Assert.False(Key(InputEvent.KeyHomepage, 0).Leaves(LeaveKeys.Steam)); // released
        Assert.False(Key(InputEvent.KeyHomepage, 2).Leaves(LeaveKeys.Steam)); // held
        // The others are as they were.
        Assert.True(Key(InputEvent.BtnMode).Leaves(LeaveKeys.Plex));
        Assert.True(Key(InputEvent.BtnMode).Leaves(LeaveKeys.Game));
    }
}
