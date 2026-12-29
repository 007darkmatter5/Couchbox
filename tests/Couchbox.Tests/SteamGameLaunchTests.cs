using Couchbox.Launcher.Apps;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Steam 1.1 / Couchbox 0.6.70: a game tile starts Steam without a window and asks it to run the game; the keep-running choice.</summary>
public class SteamGameLaunchTests : SteamTestBase
{
    private static readonly string[] Wrapper = ["--ambient-caps=-all", "--inh-caps=-all", "/usr/bin/flatpak"];

    [Fact]
    public async Task A_game_tile_starts_steam_without_a_window_and_asks_it_for_the_game()
    {
        Assert.Equal(SteamOutcome.Started, await Player.LaunchAsync(default, "620", "Portal 2"));
        var started = Assert.Single(Runner.Started);
        Assert.Equal([.. Wrapper, "run", "--installation=couchbox", "--env=XCURSOR_THEME=couchbox-blank", "--env=XCURSOR_PATH=/run/host/share/icons", "com.valvesoftware.Steam", "-silent", "steam://rungameid/620"], started.Args);
        Assert.DoesNotContain("-gamepadui", started.Args);
        Assert.Contains(Log, l => l.Contains("steam://rungameid/620"));
        Assert.Equal("620", Player.CurrentGame);
        Assert.Equal("Opening Portal 2…", Player.CardText);
        Assert.True(Player.IsInFront);
    }

    [Fact]
    public async Task The_game_card_stays_while_the_game_is_starting_even_after_a_long_wait_and_goes_when_the_game_is_up()
    {
        await Player.LaunchAsync(default, "620", "Portal 2");
        Time.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal("Opening Portal 2…", Player.CardText);
        RunningGames.Add("620");
        await Player.GameTickAsync();
        Assert.Equal(string.Empty, Player.CardText);
    }

    [Theory]
    [InlineData("")]
    [InlineData("62 0")]
    [InlineData("620;rm")]
    [InlineData("../1")]
    public async Task A_game_id_that_is_not_plain_digits_never_reaches_a_command_line(string id)
    {
        Assert.Equal(SteamOutcome.Unavailable, await Player.LaunchAsync(default, id, "x"));
        Assert.Empty(Runner.Started);
        Assert.False(Player.IsRunning);
    }

    [Fact]
    public async Task The_steam_tile_still_starts_big_picture()
    {
        await Player.LaunchAsync();
        Assert.Contains("-gamepadui", Runner.Started[0].Args);
        Assert.Null(Player.CurrentGame);
        Assert.Equal("Opening Steam…", Player.CardText);
    }

    [Fact]
    public async Task When_the_game_quits_Steam_is_stopped_and_the_screen_goes_back_to_Home()
    {
        await Player.LaunchAsync(default, "620", "Portal 2");
        RunningGames.Add("620");
        await Player.GameTickAsync();
        Assert.True(Player.IsInFront);
        RunningGames.Remove("620");
        await Player.GameTickAsync();
        Assert.True(Player.IsInFront);      // one missed look is not the end
        await Player.GameTickAsync();
        await Until(() => Kills.Count > 0);
        Assert.Equal(SteamApp.AppId, Kills[0]);
        Assert.Contains(Log, l => l.Contains("game 620 ended"));
        Assert.Null(Player.CurrentGame);
    }

    [Fact]
    public async Task A_game_seen_again_after_one_missed_look_is_still_running()
    {
        await Player.LaunchAsync(default, "620", "Portal 2");
        RunningGames.Add("620");
        await Player.GameTickAsync();
        RunningGames.Remove("620");
        await Player.GameTickAsync();
        RunningGames.Add("620");
        await Player.GameTickAsync();
        RunningGames.Remove("620");
        await Player.GameTickAsync();
        Assert.True(Player.IsInFront);
        Assert.Empty(Kills);
    }

    [Fact]
    public async Task A_game_that_never_starts_gives_Steams_own_window_back_so_a_login_or_error_can_be_seen()
    {
        await Player.LaunchAsync(default, "620", "Portal 2");
        await Player.GameTickAsync();
        Assert.Empty(Windows.Calls);
        Time.Advance(TimeSpan.FromSeconds(91));
        await Player.GameTickAsync();
        Assert.Equal(["show :0"], Windows.Calls);
        Assert.Null(Player.CurrentGame);
        Assert.True(Player.IsInFront);
        Assert.Contains(Log, l => l.Contains("did not start"));
    }

    [Fact]
    public async Task The_leave_keys_in_a_game_stop_Steam_and_the_game_when_Steam_is_not_kept_running()
    {
        await Player.LaunchAsync(default, "620", "Portal 2");
        RunningGames.Add("620");
        Input.Press();
        await Player.LastLeave;
        await Until(() => Kills.Count > 0);
        Assert.Empty(GameKills);
        Assert.Empty(Windows.Calls);
    }

    [Fact]
    public async Task With_Steam_kept_running_leaving_a_game_ends_only_the_game_and_Steam_stays_hidden()
    {
        Prefs.SetKeepRunning(true);
        await Player.LaunchAsync(default, "620", "Portal 2");
        RunningGames.Add("620");
        Input.Press();
        await Player.LastLeave;
        Assert.Equal(["620"], GameKills);
        Assert.True(Player.IsHidden);
        Assert.False(Player.IsInFront);
        Assert.True(Player.IsRunning);
        Assert.Empty(Kills);
        Assert.Null(Gate.Owner);
        Assert.Null(Player.CurrentGame);
    }

    [Fact]
    public async Task With_Steam_kept_running_a_game_that_quits_leaves_Steam_hidden_and_a_download_does_not_matter()
    {
        Prefs.SetKeepRunning(true);
        await Player.LaunchAsync(default, "620", "Portal 2");
        RunningGames.Add("620");
        await Player.GameTickAsync();
        RunningGames.Remove("620");
        await Player.GameTickAsync();
        await Player.GameTickAsync();
        await Until(() => Player.IsHidden);
        Assert.Empty(Kills);
        await Player.PollAsync();
        Assert.True(Player.IsRunning);
    }

    [Fact]
    public async Task A_hidden_Steam_gets_the_game_request_and_its_window_stays_hidden()
    {
        await Player.LaunchAsync();
        Downloads = new SteamDownloadState(true, false, [SteamDownloadInfo.None with { Active = true }]);
        Input.Press();
        await Player.LastLeave;
        Windows.Calls.Clear();
        Assert.Equal(SteamOutcome.Shown, await Player.LaunchAsync(default, "620", "Portal 2"));
        Assert.Empty(Windows.Calls);
        Assert.Equal(2, Runner.Started.Count);
        Assert.Equal([.. Wrapper, "run", "--installation=couchbox", "com.valvesoftware.Steam", "steam://rungameid/620"], Runner.Started[1].Args);
        Assert.Single(Runner.Started.Where(s => s.Args.Contains("-gamepadui")));
        Assert.True(Player.IsInFront);
        Assert.Equal("Opening Portal 2…", Player.CardText);
    }

    [Fact]
    public async Task Another_app_holding_the_gate_makes_a_game_tile_busy()
    {
        Gate.TryEnter(RunGate.Plex);
        Assert.Equal(SteamOutcome.Busy, await Player.LaunchAsync(default, "620", "Portal 2"));
        Assert.Empty(Runner.Started);
    }
}

public class SteamKeepRunningTests : SteamTestBase
{
    private static readonly string[] Wrapper = ["--ambient-caps=-all", "--inh-caps=-all", "/usr/bin/flatpak"];

    [Fact]
    public async Task Turned_on_it_starts_Steam_without_a_window_and_leaves_it_hidden_with_the_gate_free()
    {
        Assert.True(await Player.StartBackgroundAsync());
        var started = Assert.Single(Runner.Started);
        Assert.Equal([.. Wrapper, "run", "--installation=couchbox", "--env=XCURSOR_THEME=couchbox-blank", "--env=XCURSOR_PATH=/run/host/share/icons", "com.valvesoftware.Steam", "-silent"], started.Args);
        Assert.True(Player.IsRunning);
        Assert.True(Player.IsHidden);
        Assert.False(Player.IsInFront);
        Assert.Null(Gate.Owner);
        Assert.False(Input.Watching);
    }

    [Fact]
    public async Task It_does_nothing_when_Steam_is_not_signed_in_or_is_already_running()
    {
        SignedIn = false;
        Assert.False(await Player.StartBackgroundAsync());
        Assert.Empty(Runner.Started);
        SignedIn = true;
        Assert.True(await Player.StartBackgroundAsync());
        Assert.False(await Player.StartBackgroundAsync());
        Assert.Single(Runner.Started);
    }

    [Fact]
    public async Task It_does_not_start_while_the_Store_helper_is_working_on_Steam()
    {
        AppsBusy = _ => Task.FromResult(true);
        Assert.False(await Player.StartBackgroundAsync());
        Assert.Empty(Runner.Started);
        Assert.Null(Gate.Owner);
    }

    [Fact]
    public async Task Choosing_the_Steam_tile_with_a_background_Steam_asks_it_to_open_Big_Picture_since_it_has_no_window_to_show()
    {
        await Player.StartBackgroundAsync();
        Windows.Calls.Clear();
        Windows.ShowResult = 0;
        Assert.Equal(SteamOutcome.Shown, await Player.LaunchAsync());
        Assert.Equal(2, Runner.Started.Count);
        Assert.Equal([.. Wrapper, "run", "--installation=couchbox", "com.valvesoftware.Steam", "-gamepadui"], Runner.Started[1].Args);
        Assert.True(Player.IsInFront);
    }

    [Fact]
    public async Task A_background_Steam_that_shows_a_window_anyway_gets_it_hidden_again_and_the_keyboard_back()
    {
        await Player.StartBackgroundAsync();
        Windows.Calls.Clear();
        Windows.HideResult = 0;
        Player.SentinelTick();
        Assert.Equal(["hide :0"], Windows.Calls);
        Assert.Equal(0, Focus.Restores);
        Windows.HideResult = 1;
        Player.SentinelTick();
        Assert.Equal(1, Focus.Restores);
        Assert.Contains(Log, l => l.Contains("showed a window"));
    }

    [Fact]
    public async Task The_sentinel_does_nothing_for_a_Steam_that_is_in_front_stopped_or_not_running()
    {
        Player.SentinelTick();
        Assert.Empty(Windows.Calls);
        await Player.LaunchAsync();
        Player.SentinelTick();
        Assert.Empty(Windows.Calls);
    }

    [Fact]
    public async Task Leaving_with_the_choice_on_starts_the_sentinel_and_picking_Steam_again_stops_it()
    {
        Prefs.SetKeepRunning(true);
        await Player.LaunchAsync();
        Input.Press();
        await Player.LastLeave;
        Windows.Calls.Clear();
        Player.SentinelTick();
        Assert.Equal(["hide :0"], Windows.Calls);
        await Player.LaunchAsync();
        Windows.Calls.Clear();
        Player.SentinelTick();
        Assert.Empty(Windows.Calls);
    }

    [Fact]
    public async Task Turned_off_a_hidden_Steam_is_stopped_but_one_that_is_downloading_is_left_to_finish()
    {
        await Player.StartBackgroundAsync();
        Downloads = new SteamDownloadState(true, false, [SteamDownloadInfo.None with { Active = true }]);
        await Player.ApplyKeepRunningAsync(false);
        Assert.Empty(Kills);
        Assert.True(Player.IsHidden);
        Downloads = SteamDownloadState.Idle;
        await Player.PollAsync();
        await Until(() => Kills.Count > 0);
    }

    [Fact]
    public async Task Turned_off_with_nothing_downloading_a_hidden_Steam_is_stopped_at_once()
    {
        await Player.StartBackgroundAsync();
        await Player.ApplyKeepRunningAsync(false);
        await Until(() => Kills.Count > 0);
    }

    [Fact]
    public async Task Leaving_Big_Picture_with_the_choice_on_hides_Steam_even_with_nothing_downloading()
    {
        Prefs.SetKeepRunning(true);
        await Player.LaunchAsync();
        Input.Press();
        await Player.LastLeave;
        Assert.Equal(["hide :0"], Windows.Calls);
        Assert.True(Player.IsHidden);
        Assert.Empty(Kills);
        Assert.Null(Gate.Owner);
    }

    [Fact]
    public async Task With_the_choice_off_nothing_changes_leaving_with_nothing_downloading_stops_Steam()
    {
        Assert.False(Prefs.KeepRunning);
        await Player.LaunchAsync();
        Input.Press();
        await Player.LastLeave;
        await Until(() => Kills.Count > 0);
        Assert.False(Player.IsHidden);
    }

    [Fact]
    public async Task The_background_service_starts_Steam_after_the_boot_delay_only_when_the_choice_is_on_and_follows_changes()
    {
        var service = new SteamBackground(Player, Prefs, TimeSpan.FromMilliseconds(30));
        await service.StartAsync(default);
        await Task.Delay(300);
        Assert.Empty(Runner.Started);
        Prefs.SetKeepRunning(true);
        await Until(() => Runner.Started.Count == 1);
        Assert.True(Player.IsHidden);
        Prefs.SetKeepRunning(false);
        await Until(() => Kills.Count > 0);
        await service.StopAsync(default);
    }

    [Fact]
    public async Task The_background_service_starts_Steam_at_boot_when_the_choice_is_already_on()
    {
        Prefs.SetKeepRunning(true);
        var service = new SteamBackground(Player, Prefs, TimeSpan.FromMilliseconds(30));
        await service.StartAsync(default);
        await Until(() => Runner.Started.Count == 1);
        Assert.Contains("-silent", Runner.Started[0].Args);
        await service.StopAsync(default);
    }
}

public class SteamGameProcessesTests : IDisposable
{
    private readonly DirectoryInfo _proc = Directory.CreateTempSubdirectory("couchbox-proc-");

    public void Dispose() => _proc.Delete(true);

    private void Process(int pid, params string[] argv)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_proc.FullName, pid.ToString()));
        File.WriteAllText(Path.Combine(dir.FullName, "cmdline"), string.Join('\0', argv) + "\0");
    }

    [Fact]
    public void A_game_is_running_when_Steams_reaper_has_launched_its_app_id()
    {
        Process(100, "/home/x/ubuntu12_32/reaper", "SteamLaunch", "AppId=620", "--", "/usr/bin/game");
        Process(101, "/usr/bin/bash");
        Process(102, "/home/x/ubuntu12_32/reaper", "SteamLaunch", "AppId=6200", "--", "/usr/bin/other");
        Assert.Equal([100], SteamGameProcesses.Find("620", _proc.FullName));
        Assert.Equal([102], SteamGameProcesses.Find("6200", _proc.FullName));
        Assert.Empty(SteamGameProcesses.Find("440", _proc.FullName));
        Assert.Empty(SteamGameProcesses.Find("../1", _proc.FullName));
        Assert.Empty(SteamGameProcesses.Find("620", Path.Combine(_proc.FullName, "nope")));
    }
}
