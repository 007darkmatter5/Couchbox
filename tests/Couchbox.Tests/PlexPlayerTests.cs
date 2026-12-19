using System.Buffers.Binary;
using System.Text.Json;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Diagnostics;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Stands in for the evdev watcher: remembers which key set it was asked for and lets a test press a leave key.</summary>
internal sealed class FakePlexInput : IGameInput
{
    private Action? _callback;

    public bool Watching { get; private set; }

    public LeaveKeys? Keys { get; private set; }

    public LeaveGameSetting? Setting { get; private set; }

    public IDisposable Watch(Action endKeyPressed, LeaveGameSetting leave) => Watch(endKeyPressed, leave, LeaveKeys.Game);

    public IDisposable Watch(Action endKeyPressed, LeaveGameSetting leave, LeaveKeys keys)
    {
        _callback = endKeyPressed;
        Setting = leave;
        Keys = keys;
        Watching = true;
        return new Stop(this);
    }

    public void Press() => _callback?.Invoke();

    private sealed class Stop(FakePlexInput owner) : IDisposable
    {
        public void Dispose() => owner.Watching = false;
    }
}

internal sealed class FakeInjector : IKeyInjector
{
    public List<(string Display, string[] Keys)> Chords { get; } = [];

    public bool Result { get; set; } = true;

    public Exception? Throw { get; set; }

    public bool TryChord(string display, IReadOnlyList<string> keys)
    {
        lock (Chords)
        {
            Chords.Add((display, keys.ToArray()));
        }

        if (Throw is not null)
        {
            throw Throw;
        }

        return Result;
    }

    public int Count
    {
        get
        {
            lock (Chords)
            {
                return Chords.Count;
            }
        }
    }
}

public abstract class PlexTestBase : IDisposable
{
    protected readonly DirectoryInfo Tmp = Directory.CreateTempSubdirectory("couchbox-plex-");
    internal readonly FakeGameRunner Runner = new();
    internal readonly FakePlexInput Input = new();
    internal readonly FakeInjector Injector = new();
    protected readonly GameClock Time = new();
    protected readonly List<string> Log = [];
    protected readonly List<string> Kills = [];
    protected readonly RunGate Gate = new();

    protected PlexTestBase()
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
        Sound = new SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound") };
        Directory.CreateDirectory(Sound.SoundDir);
        Directory.CreateDirectory(Games.RuntimeDir!);
        InstalledStore.Write(Apps, [new InstalledApp("plex", "1.70.1", "flatpak", "app/tv.plex.PlexHTPC/x86_64/stable", "c", [], DateTimeOffset.UtcNow)]);
        Player = NewPlayer();
    }

    protected AppsPaths Apps { get; }

    protected GamesPaths Games { get; }

    protected SoundPaths Sound { get; }

    protected PlexPlayer Player { get; }

    protected string[] Sockets { get; set; } = [];

    protected Func<CancellationToken, Task<bool>>? AppsBusy { get; set; }

    protected PlexPlayer NewPlayer(RunGate? gate = null) => new(
        Runner,
        Input,
        Injector,
        Games,
        Apps,
        gate ?? Gate,
        Time,
        line => Log.Add(line),
        TimeSpan.FromHours(1),
        fileExists: _ => true,
        leave: new LeaveGameStore(Games),
        sound: Sound,
        appsBusy: ct => AppsBusy is null ? Task.FromResult(false) : AppsBusy(ct),
        x11Sockets: () => Sockets,
        kill: app =>
        {
            lock (Kills)
            {
                Kills.Add(app);
            }

            return Task.CompletedTask;
        });

    protected static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done(), "timed out");
    }

    protected string DataRoot => Path.Combine(Apps.PlexHomeDir, ".var", "app", "tv.plex.PlexHTPC");

    public virtual void Dispose()
    {
        Player.Dispose();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Tmp.Refresh();
                Tmp.Delete(true);
                return;
            }
            catch (Exception e) when (e is DirectoryNotFoundException or IOException)
            {
                if (attempt >= 5)
                {
                    return;
                }

                Thread.Sleep(100 * attempt);
            }
        }
    }
}

public class PlexLaunchTests : PlexTestBase
{
    [Fact]
    public async Task It_starts_flatpak_run_of_plex_in_the_couchbox_installation_as_the_launcher_user_through_setpriv()
    {
        Assert.Equal(PlexOutcome.Started, await Player.LaunchAsync());
        var started = Assert.Single(Runner.Started);
        Assert.Equal("/usr/bin/setpriv", started.File);
        Assert.Equal(
            ["--ambient-caps=-all", "--inh-caps=-all", "/usr/bin/flatpak", .. PlexApp.FlatpakArgs(false, Apps)],
            started.Args);
        Assert.True(Player.IsRunning);
        Assert.True(Input.Watching);
    }

    [Fact]
    public async Task The_environment_is_home_on_the_data_partition_the_runtime_folder_and_the_x_display()
    {
        await Player.LaunchAsync();
        var env = Runner.Started[0].Environment;
        Assert.Equal(Path.Combine(Apps.AppsDir, "plex-player", "home"), env["HOME"]);
        Assert.Equal(Games.RuntimeDir, env["XDG_RUNTIME_DIR"]);
        Assert.Equal(":0", env["DISPLAY"]);
        Assert.False(env.ContainsKey("LIBGL_ALWAYS_SOFTWARE"));
        Assert.DoesNotContain("--env=LIBGL_ALWAYS_SOFTWARE=1", Runner.Started[0].Args);
        // Never the default launcher home, which is on the root slot.
        Assert.StartsWith(Apps.AppsDir, env["HOME"]);
    }

    [Fact]
    public async Task The_lowest_x_socket_is_the_display()
    {
        Sockets = ["X3", "X1", "X11", "notasocket", "X"];
        await Player.LaunchAsync();
        Assert.Equal(":1", Runner.Started[0].Environment["DISPLAY"]);
    }

    [Theory]
    [InlineData("renderer=software reason=fallback driver=i915\n", true)]
    [InlineData("renderer=hardware driver=i915\n", false)]
    public async Task Software_graphics_adds_the_software_switch_only_then(string line, bool software)
    {
        File.WriteAllText(Games.GraphicsFile, line);
        await Player.LaunchAsync();
        var started = Runner.Started[0];
        Assert.Equal(software, started.Environment.TryGetValue("LIBGL_ALWAYS_SOFTWARE", out var v) && v == "1");
        Assert.Equal(software, started.Args.Contains("--env=LIBGL_ALWAYS_SOFTWARE=1"));
    }

    [Fact]
    public async Task No_playback_tuning_is_added_to_the_command()
    {
        await Player.LaunchAsync();
        var text = string.Join(' ', Runner.Started[0].Args) + " " + string.Join(' ', Runner.Started[0].Environment.Select(p => p.Key + "=" + p.Value));
        Assert.DoesNotContain("vaapi", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("mpv", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("--filesystem", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_launch_while_one_runs_is_busy()
    {
        Assert.Equal(PlexOutcome.Started, await Player.LaunchAsync());
        Assert.Equal(PlexOutcome.Busy, await Player.LaunchAsync());
        Assert.Single(Runner.Started);
    }

    [Fact]
    public async Task Two_launches_at_once_start_only_one()
    {
        var results = await Task.WhenAll(Player.LaunchAsync(), Player.LaunchAsync(), Player.LaunchAsync());
        Assert.Equal(1, results.Count(r => r == PlexOutcome.Started));
        Assert.Single(Runner.Started);
    }

    [Fact]
    public async Task It_is_refused_while_a_game_runs_and_a_game_is_refused_while_plex_runs()
    {
        Assert.True(Gate.TryEnter(RunGate.Game));
        Assert.Equal(PlexOutcome.Busy, await Player.LaunchAsync());
        Assert.False(Player.IsRunning);
        Assert.Empty(Runner.Started);
        Gate.Exit(RunGate.Game);

        Assert.Equal(PlexOutcome.Started, await Player.LaunchAsync());
        Assert.False(Gate.TryEnter(RunGate.Game));
        Assert.Equal(RunGate.Plex, Gate.Owner);
    }

    [Fact]
    public async Task The_game_player_shares_the_gate_and_refuses_while_plex_runs()
    {
        var game = new GamePlayer(new FakeGameRunner(), new FakeInput(), Games, Apps, Time, _ => { }, TimeSpan.FromHours(1), fileExists: _ => true, gate: Gate);
        Assert.Equal(PlexOutcome.Started, await Player.LaunchAsync());
        var entry = new GameEntry("T", "nes", "NES", "fceumm_libretro.so", Path.Combine(Tmp.FullName, "x.nes"));
        Assert.Equal(LaunchOutcome.Busy, await game.LaunchAsync(entry));
        Assert.False(game.IsPlaying);
        game.Dispose();
    }

    [Fact]
    public async Task It_is_refused_while_the_helper_installs_updates_or_removes_plex()
    {
        AppsBusy = _ => Task.FromResult(true);
        Assert.Equal(PlexOutcome.Busy, await Player.LaunchAsync());
        Assert.False(Player.IsRunning);
        Assert.False(Player.IgnoreInput);
        Assert.Empty(Runner.Started);
        // The claim is given back: once the job is over it starts.
        AppsBusy = null;
        Assert.Equal(PlexOutcome.Started, await Player.LaunchAsync());
    }

    [Fact]
    public async Task It_is_unavailable_when_plex_is_not_installed_or_cannot_start()
    {
        InstalledStore.Write(Apps, []);
        Assert.Equal(PlexOutcome.Unavailable, await Player.LaunchAsync());
        Assert.False(Player.IsRunning);
        Assert.Null(Gate.Owner);

        InstalledStore.Write(Apps, [new InstalledApp("plex", "1", "flatpak", "r", "c", [], DateTimeOffset.UtcNow)]);
        var failing = new PlexPlayer(new NoStartRunner(), Input, Injector, Games, Apps, Gate, Time, _ => { }, kill: _ => Task.CompletedTask, sound: Sound);
        Assert.Equal(PlexOutcome.Unavailable, await failing.LaunchAsync());
        Assert.False(failing.IsRunning);
        Assert.Null(Gate.Owner);
    }

    private sealed class NoStartRunner : IGameRunner
    {
        public IRunningGame? Start(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> environment) => null;
    }

    [Fact]
    public async Task A_failed_file_write_is_logged_and_plex_still_starts()
    {
        // A file where the data folder has to be: every write fails.
        Directory.CreateDirectory(Apps.PlexHomeDir);
        File.WriteAllText(Path.Combine(Apps.PlexHomeDir, ".var"), "in the way");
        Assert.Equal(PlexOutcome.Started, await Player.LaunchAsync());
        Assert.Contains(Log, l => l.Contains("could not write", StringComparison.Ordinal));
    }

    [Fact]
    public async Task It_watches_for_the_plex_keys_with_the_saved_two_button_setting()
    {
        await Player.LaunchAsync();
        Assert.Equal(LeaveKeys.Plex, Input.Keys);
        Assert.Equal(LeaveGameSetting.Default, Input.Setting);
    }
}

public class PlexLeaveAndExitTests : PlexTestBase
{
    [Fact]
    public async Task A_leave_key_types_the_exit_chord_into_plex_on_its_display()
    {
        Sockets = ["X2"];
        await Player.LaunchAsync();
        Input.Press();
        await Player.LastInjection;
        var (display, keys) = Assert.Single(Injector.Chords);
        Assert.Equal(":2", display);
        Assert.Equal(["Control_L", "Shift_L", "F12"], keys);
        // Plex is not stopped: it shows its own question.
        Assert.False(Runner.Last!.Terminated);
        Assert.Empty(Kills);
        Assert.True(Player.IsRunning);
    }

    [Fact]
    public async Task Further_presses_within_a_second_are_ignored_and_later_ones_work()
    {
        await Player.LaunchAsync();
        Input.Press();
        Input.Press();
        Input.Press();
        await Player.LastInjection;
        Assert.Equal(1, Injector.Count);
        Time.Advance(TimeSpan.FromMilliseconds(900));
        Input.Press();
        Assert.Equal(1, Injector.Count);
        Time.Advance(TimeSpan.FromMilliseconds(200));
        Input.Press();
        await Player.LastInjection;
        Assert.Equal(2, Injector.Count);
    }

    [Fact]
    public async Task A_failing_or_throwing_injector_is_logged_and_never_throws()
    {
        await Player.LaunchAsync();
        Injector.Result = false;
        Input.Press();
        await Player.LastInjection;
        Assert.Contains(Log, l => l.Contains("could not ask Plex", StringComparison.Ordinal));
        Time.Advance(TimeSpan.FromSeconds(2));
        Injector.Throw = new InvalidOperationException("no display");
        Input.Press();
        await Player.LastInjection;
        Assert.Equal(2, Injector.Count);
        Assert.True(Player.IsRunning);
    }

    [Fact]
    public async Task A_press_with_nothing_running_does_nothing()
    {
        await Player.LaunchAsync();
        Runner.Last!.Exit(0);
        await Until(() => !Player.IsRunning);
        Input.Press();
        Assert.Equal(0, Injector.Count);
    }

    [Fact]
    public async Task When_plex_exits_everything_left_is_swept_with_flatpak_kill_and_input_stays_ignored_for_a_second()
    {
        await Player.LaunchAsync();
        Assert.True(Player.IgnoreInput);
        var changes = 0;
        Player.Changed += () => changes++;
        Runner.Last!.Exit(0);
        // Changed is the last thing the end does.
        await Until(() => Volatile.Read(ref changes) >= 1);
        Assert.False(Player.IsRunning);
        Assert.Equal(["tv.plex.PlexHTPC"], Kills);
        Assert.False(Input.Watching);
        Assert.False(Runner.Last.Terminated);
        Assert.Null(Gate.Owner);
        Assert.False(Player.DidNotOpen);

        Assert.True(Player.IgnoreInput);
        Time.Advance(TimeSpan.FromMilliseconds(900));
        Assert.True(Player.IgnoreInput);
        Time.Advance(TimeSpan.FromMilliseconds(200));
        Assert.False(Player.IgnoreInput);
    }

    [Fact]
    public async Task The_launcher_ignores_input_from_the_launch_on()
    {
        Assert.False(Player.IgnoreInput);
        await Player.LaunchAsync();
        Assert.True(Player.IgnoreInput);
    }

    [Fact]
    public async Task A_crash_right_after_start_says_plex_did_not_open()
    {
        await Player.LaunchAsync();
        Time.Advance(TimeSpan.FromSeconds(2));
        Runner.Last!.Exit(1);
        await Until(() => !Player.IsRunning);
        Assert.True(Player.DidNotOpen);
        Assert.Equal("Plex didn't open. Try again.", PlexPlayer.DidNotOpenText);
        Assert.Equal(["tv.plex.PlexHTPC"], Kills);
        Player.ClearNotice();
        Assert.False(Player.DidNotOpen);
    }

    [Fact]
    public async Task A_late_crash_a_clean_exit_or_an_exit_that_was_asked_for_is_not_a_failure()
    {
        await Player.LaunchAsync();
        Time.Advance(TimeSpan.FromSeconds(30));
        Runner.Last!.Exit(1);
        await Until(() => !Player.IsRunning);
        Assert.False(Player.DidNotOpen);

        await Player.LaunchAsync();
        Time.Advance(TimeSpan.FromSeconds(1));
        Runner.Last!.Exit(0);
        await Until(() => !Player.IsRunning);
        Assert.False(Player.DidNotOpen);

        await Player.LaunchAsync();
        Input.Press();
        await Player.LastInjection;
        Runner.Last!.Exit(1);
        await Until(() => !Player.IsRunning);
        Assert.False(Player.DidNotOpen);
    }

    [Fact]
    public async Task A_forced_stop_is_flatpak_kill_and_never_a_signal_to_the_process_tree()
    {
        await Player.LaunchAsync();
        var run = Runner.Last!;
        var stopping = Player.StopAsync();
        Assert.Equal(["tv.plex.PlexHTPC"], Kills);
        run.Exit(137);
        await stopping;
        await Until(() => !Player.IsRunning);
        Assert.False(run.Terminated);
        // Nothing to stop now.
        await Player.StopAsync();
        Assert.Equal(2, Kills.Count);
    }

    [Fact]
    public async Task Closing_the_launcher_while_plex_runs_uses_flatpak_kill_too()
    {
        await Player.LaunchAsync();
        var run = Runner.Last!;
        Player.Dispose();
        Assert.Equal(["tv.plex.PlexHTPC"], Kills);
        Assert.False(run.Terminated);
    }

    [Fact]
    public async Task A_new_launch_works_again_after_the_end()
    {
        await Player.LaunchAsync();
        Runner.Last!.Exit(0);
        await Until(() => !Player.IsRunning);
        Assert.Equal(PlexOutcome.Started, await Player.LaunchAsync());
        Assert.Equal(2, Runner.Started.Count);
    }
}

public class PlexLeaveKeysTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-plexkeys-");

    public void Dispose() => _dir.Delete(true);

    private static byte[] Event(ushort type, ushort code, int value)
    {
        var bytes = new byte[InputEvent.Size];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(16), type);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(18), code);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(20), value);
        return bytes;
    }

    // A plain file of events stands in for a device: the watcher reads it once and sees the end.
    private int Presses(LeaveKeys keys, ushort code, int value = 1, ushort type = 1)
    {
        var dir = Path.Combine(_dir.FullName, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "event0"), Event(type, code, value));
        var count = 0;
        var input = new EvdevGameInput(dir, TimeSpan.FromSeconds(30));
        using (input.Watch(() => Interlocked.Increment(ref count), LeaveGameSetting.Default, keys))
        {
            SpinWait.SpinUntil(() => Volatile.Read(ref count) > 0, TimeSpan.FromMilliseconds(600));
        }

        return count;
    }

    [Theory]
    [InlineData((ushort)0x13c)] // Guide (BTN_MODE)
    [InlineData((ushort)172)] // KEY_HOMEPAGE
    [InlineData((ushort)88)] // F12, the VM's Home
    public void Guide_home_and_f12_leave_plex(ushort code)
    {
        Assert.Equal(1, Presses(LeaveKeys.Plex, code));
    }

    [Theory]
    [InlineData((ushort)1)] // Esc
    [InlineData((ushort)158)] // Back
    [InlineData((ushort)0x130)] // a pad button
    [InlineData((ushort)28)] // Enter
    public void Esc_and_back_do_not_leave_plex_they_stay_back_inside_it(ushort code)
    {
        Assert.Equal(0, Presses(LeaveKeys.Plex, code));
    }

    [Theory]
    [InlineData((ushort)0x13c)]
    [InlineData((ushort)172)]
    [InlineData((ushort)88)]
    public void A_game_is_ended_by_guide_home_and_f12(ushort code)
    {
        Assert.Equal(1, Presses(LeaveKeys.Game, code));
    }

    [Theory]
    [InlineData((ushort)1)] // Esc
    [InlineData((ushort)158)] // Back
    public void Esc_and_back_do_not_end_a_game_either(ushort code)
    {
        Assert.Equal(0, Presses(LeaveKeys.Game, code));
    }

    [Fact]
    public void Only_a_key_going_down_counts()
    {
        Assert.Equal(0, Presses(LeaveKeys.Plex, 0x13c, value: 0)); // up
        Assert.Equal(0, Presses(LeaveKeys.Plex, 0x13c, value: 2)); // held
        Assert.Equal(0, Presses(LeaveKeys.Plex, 0x13c, type: 3)); // not a key event
    }

    [Fact]
    public void The_event_decides_by_its_key_set()
    {
        var home = new InputEvent(InputEvent.KeyType, InputEvent.KeyHomepage, InputEvent.Down);
        var esc = new InputEvent(InputEvent.KeyType, InputEvent.KeyEsc, InputEvent.Down);
        Assert.True(home.Leaves(LeaveKeys.Plex));
        Assert.True(home.Leaves(LeaveKeys.Game));
        Assert.False(esc.Leaves(LeaveKeys.Plex));
        Assert.False(esc.Leaves(LeaveKeys.Game));
    }
}

public class PlexFilesTests : PlexTestBase
{
    private static JsonElement Parse(string text) => JsonDocument.Parse(text).RootElement;

    private static string[] Actions(JsonElement v) => v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray().Select(x => x.GetString()!)] : [v.GetString()!];

    private static JsonElement Mapping(string file) => Parse(PlexFiles.PadMaps().Single(p => p.File == file).Text).GetProperty("mapping");

    private static (string?, string?) ShortLong(JsonElement e) => (e.GetProperty("short").GetString(), e.GetProperty("long").GetString());

    [Fact]
    public void The_keyboard_map_has_the_builtin_name_and_matcher_the_exit_chord_and_none_of_the_forbidden_keys()
    {
        var map = Parse(PlexFiles.KeyboardMap());
        Assert.Equal("Generic Keyboard", map.GetProperty("name").GetString());
        Assert.Equal("Keyboard.*", map.GetProperty("idmatcher").GetString());
        var mapping = map.GetProperty("mapping");
        var keys = mapping.EnumerateObject().Select(p => p.Name).ToList();
        Assert.Equal("exit", mapping.GetProperty("Ctrl\\+Shift\\+F12").GetString());
        foreach (var forbidden in new[] { "Home Page", "F12", "F11", "\\\\", "Alt\\+(Return|Enter)", "E", "H", "X", "P", "B", "M", "Home", "End" })
        {
            Assert.DoesNotContain(forbidden, keys);
        }

        Assert.DoesNotContain(keys, k => k.Contains("Home Page", StringComparison.Ordinal) || k.Contains("F11", StringComparison.Ordinal) || (k.Contains("F12", StringComparison.Ordinal) && k != "Ctrl\\+Shift\\+F12"));
        // Only the chord exits; no single letter key other than through the text pattern.
        Assert.Equal(["Ctrl\\+Shift\\+F12"], mapping.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() == "exit").Select(p => p.Name));
        Assert.DoesNotContain(keys, k => k.Length == 1 && char.IsLetter(k[0]));
        Assert.DoesNotContain(mapping.EnumerateObject(), p => p.Value.ToString().Contains("fullscreen", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_keyboard_map_uses_the_builtin_spellings()
    {
        var mapping = Parse(PlexFiles.KeyboardMap()).GetProperty("mapping");
        foreach (var (key, action) in new[]
        {
            ("Left", "left"), ("Right", "right"), ("Up", "up"), ("Down", "down"),
            ("(?:Shift\\+)?([A-Z0-9.])", "%1"), ("Shift\\+([A-Z])", "jump+%1"),
            ("Ctrl\\+F", "search"), ("\\[", "previous_pivot_tab"), ("\\]", "next_pivot_tab"),
            ("=", "increase_volume"), ("(Shift\\+)?\\+", "increase_volume"), ("\\-", "decrease_volume"),
            ("Media Play", "play_pause"), ("Media Previous", "skip_previous"), ("Media Next", "skip_next"),
            ("(Media Fast Forward)", "seek_forward"), ("(Media Rewind)", "seek_backward"),
        })
        {
            Assert.Equal(action, mapping.GetProperty(key).GetString());
        }

        Assert.Equal(("enter", "menu"), ShortLong(mapping.GetProperty("Return|Enter")));
        Assert.Equal(("back", "home"), ShortLong(mapping.GetProperty("Back|Esc|Backspace")));
        Assert.Equal(["space", "play_pause"], Actions(mapping.GetProperty("Space")));
        Assert.Equal(["page_up", "seek_forward"], Actions(mapping.GetProperty("PgUp")));
        Assert.Equal(["page_down", "seek_backward"], Actions(mapping.GetProperty("PgDown")));
    }

    [Fact]
    public void The_pad_files_have_the_builtin_names_and_the_matchers()
    {
        Assert.Equal(
            [
                ("xbox-one.json", "Xbox One", "Xbox One S Controller"),
                ("xbox-series.json", "Xbox Series X|S", "Xbox.*Series.*Controller"),
                ("dualshock4.json", "PlayStation DualShock 4", "^(?!.*Xbox).*Wireless Controller"),
                ("couchbox-xbox-wireless.json", "Couchbox Xbox Wireless Controller", "Xbox Wireless Controller"),
                ("couchbox-pads.json", "Couchbox game controller", PlexFiles.PadsMatcher),
            ],
            PlexFiles.PadMaps().Select(p => (p.File, Parse(p.Text).GetProperty("name").GetString()!, Parse(p.Text).GetProperty("idmatcher").GetString()!)));
    }

    [Fact]
    public void Every_map_file_is_valid_json_and_the_pad_axes_use_only_up_and_down()
    {
        JsonDocument.Parse(PlexFiles.KeyboardMap()).Dispose();
        foreach (var (file, text) in PlexFiles.PadMaps())
        {
            var m = Parse(text).GetProperty("mapping");
            var keys = m.EnumerateObject().Select(p => p.Name).ToList();
            Assert.Equal(["KEY_AXIS_0_UP", "KEY_AXIS_0_DOWN", "KEY_AXIS_1_UP", "KEY_AXIS_1_DOWN"], keys.Where(k => k.StartsWith("KEY_AXIS", StringComparison.Ordinal)));
            Assert.Equal("left", m.GetProperty("KEY_AXIS_0_UP").GetString());
            Assert.Equal("right", m.GetProperty("KEY_AXIS_0_DOWN").GetString());
            Assert.Equal("up", m.GetProperty("KEY_AXIS_1_UP").GetString());
            Assert.Equal("down", m.GetProperty("KEY_AXIS_1_DOWN").GetString());
            foreach (var (key, action) in new[] { ("KEY_HAT_UP", "up"), ("KEY_HAT_DOWN", "down"), ("KEY_HAT_LEFT", "left"), ("KEY_HAT_RIGHT", "right") })
            {
                Assert.Equal(action, m.GetProperty(key).GetString());
            }

            Assert.Equal(("enter", "menu"), ShortLong(m.GetProperty("KEY_BUTTON_0")));
            Assert.Equal(("back", "home"), ShortLong(m.GetProperty("KEY_BUTTON_1")));
            Assert.True(file.EndsWith(".json", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("xbox-one.json")]
    [InlineData("xbox-series.json")]
    [InlineData("couchbox-pads.json")]
    public void The_xpad_layout(string file)
    {
        var m = Mapping(file);
        Assert.Equal("play", m.GetProperty("KEY_BUTTON_2").GetString());
        Assert.Equal("search", m.GetProperty("KEY_BUTTON_3").GetString());
        Assert.Equal(["seek_backward", "previous_pivot_tab"], Actions(m.GetProperty("KEY_BUTTON_4")));
        Assert.Equal(["seek_forward", "next_pivot_tab"], Actions(m.GetProperty("KEY_BUTTON_5")));
        Assert.Equal("info", m.GetProperty("KEY_BUTTON_6").GetString());
        Assert.Equal("menu", m.GetProperty("KEY_BUTTON_7").GetString());
        Assert.Equal("cycle_audio", m.GetProperty("KEY_BUTTON_9").GetString());
        Assert.Equal("cycle_subtitles", m.GetProperty("KEY_BUTTON_10").GetString());
        Assert.False(m.TryGetProperty("KEY_BUTTON_8", out _)); // Guide
    }

    [Fact]
    public void The_dualshock_layout()
    {
        var m = Mapping("dualshock4.json");
        Assert.Equal("search", m.GetProperty("KEY_BUTTON_2").GetString());
        Assert.Equal("play", m.GetProperty("KEY_BUTTON_3").GetString());
        Assert.Equal(["seek_backward", "previous_pivot_tab"], Actions(m.GetProperty("KEY_BUTTON_4")));
        Assert.Equal(["seek_forward", "next_pivot_tab"], Actions(m.GetProperty("KEY_BUTTON_5")));
        Assert.Equal(["page_up", "step_backward"], Actions(m.GetProperty("KEY_BUTTON_6")));
        Assert.Equal(["page_down", "step_forward"], Actions(m.GetProperty("KEY_BUTTON_7")));
        Assert.Equal("info", m.GetProperty("KEY_BUTTON_8").GetString());
        Assert.Equal("menu", m.GetProperty("KEY_BUTTON_9").GetString());
        Assert.Equal("cycle_audio", m.GetProperty("KEY_BUTTON_11").GetString());
        Assert.Equal("cycle_subtitles", m.GetProperty("KEY_BUTTON_12").GetString());
        Assert.False(m.TryGetProperty("KEY_BUTTON_10", out _)); // PS button
    }

    [Fact]
    public void The_bluetooth_xbox_layout()
    {
        var m = Mapping("couchbox-xbox-wireless.json");
        Assert.Equal("play", m.GetProperty("KEY_BUTTON_3").GetString());
        Assert.Equal("search", m.GetProperty("KEY_BUTTON_4").GetString());
        Assert.Equal(["seek_backward", "previous_pivot_tab"], Actions(m.GetProperty("KEY_BUTTON_6")));
        Assert.Equal(["seek_forward", "next_pivot_tab"], Actions(m.GetProperty("KEY_BUTTON_7")));
        Assert.Equal("info", m.GetProperty("KEY_BUTTON_10").GetString());
        Assert.Equal("menu", m.GetProperty("KEY_BUTTON_11").GetString());
        Assert.Equal("cycle_audio", m.GetProperty("KEY_BUTTON_13").GetString());
        Assert.Equal("cycle_subtitles", m.GetProperty("KEY_BUTTON_14").GetString());
        Assert.False(m.TryGetProperty("KEY_BUTTON_12", out _)); // Guide
    }

    // Expected "" = none of our files takes the name (Plex's own maps decide then).
    [Theory]
    [InlineData("Xbox 360 Controller", "couchbox-pads.json")]
    [InlineData("Microsoft X-Box 360 pad", "couchbox-pads.json")]
    [InlineData("Xbox One Controller", "couchbox-pads.json")]
    [InlineData("Xbox One S Controller", "xbox-one.json")]
    [InlineData("Xbox Series X Controller", "xbox-series.json")]
    [InlineData("Xbox Wireless Controller", "couchbox-xbox-wireless.json")]
    [InlineData("Sony Interactive Entertainment Wireless Controller", "dualshock4.json")]
    [InlineData("Wireless Controller", "dualshock4.json")]
    [InlineData("DualSense Wireless Controller", "dualshock4.json")]
    [InlineData("Logitech Gamepad F310", "couchbox-pads.json")]
    [InlineData("Generic USB Gamepad", "couchbox-pads.json")]
    [InlineData("Some joystick", "couchbox-pads.json")]
    [InlineData("Xbox Wireless Series X Controller", "xbox-series.json")]
    [InlineData("8BitDo Pro 2", "")] // none of the words: no file of ours (the box's 8BitDo reports "Xbox Wireless Controller" anyway)
    [InlineData("AT Translated Set 2 keyboard", "")]
    [InlineData("Logitech USB Receiver", "")]
    public void Exactly_one_of_our_pad_files_matches_a_pad_name(string device, string expected)
    {
        var matches = PlexFiles.PadMaps().Where(p => Regex.IsMatch(device, Parse(p.Text).GetProperty("idmatcher").GetString()!)).Select(p => p.File).ToList();
        Assert.Equal(expected == "" ? [] : [expected], matches);
    }

    [Theory]
    [InlineData("plughw:CARD=Intel,DEV=3", "Intel", "3")]
    [InlineData("plughw:CARD=sofhdadsp,DEV=0", "sofhdadsp", "0")]
    [InlineData("plughw:CARD=A_b9,DEV=12", "A_b9", "12")]
    public void The_sound_setup_points_plain_alsa_at_the_chosen_card(string device, string card, string dev)
    {
        var text = PlexFiles.AsoundRc(device)!;
        Assert.Contains("type dmix", text);
        Assert.Contains("pcm \"hw:CARD=" + card + ",DEV=" + dev + "\"", text);
        Assert.Contains("slave.pcm \"couchbox_out\"", text);
        Assert.Contains("card \"" + card + "\"", text);
        Assert.DoesNotContain("slave.pcm \"hw:", text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sysdefault:CARD=vc4hdmi0")]
    [InlineData("plughw:CARD=In tel,DEV=0")]
    [InlineData("plughw:CARD=In\"tel,DEV=0")]
    [InlineData("plughw:CARD=Intel;x,DEV=0")]
    [InlineData("plughw:CARD=../x,DEV=0")]
    [InlineData("plughw:CARD=,DEV=0")]
    [InlineData("plughw:CARD=Intel,DEV=123")]
    [InlineData("plughw:CARD=Intel,DEV=-1")]
    [InlineData("plughw:CARD=Intel,DEV=")]
    [InlineData("plughw:CARD=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA,DEV=0")]
    [InlineData("hw:CARD=Intel,DEV=0\nextra")]
    public void A_card_or_device_that_is_not_plain_gets_no_sound_setup(string? device)
    {
        Assert.Null(PlexFiles.AsoundRc(device));
    }

    [Fact]
    public async Task A_launch_writes_the_six_maps_and_the_sound_setup_under_plexs_own_folder()
    {
        File.WriteAllText(Sound.OutputFile, "state=ok\ncard=Intel\ndevice=3\nkind=hdmi\n");
        await Player.LaunchAsync();
        var maps = Path.Combine(DataRoot, "data", "plex", "inputmaps");
        foreach (var name in new[] { "keyboard.json", "xbox-one.json", "xbox-series.json", "dualshock4.json", "couchbox-xbox-wireless.json", "couchbox-pads.json" })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(maps, name)));
            Assert.True(doc.RootElement.TryGetProperty("mapping", out _), name);
        }

        Assert.Equal(PlexFiles.KeyboardMap(), File.ReadAllText(Path.Combine(maps, "keyboard.json")));
        Assert.Contains("hw:CARD=Intel,DEV=3", File.ReadAllText(Path.Combine(DataRoot, "config", "alsa", "asoundrc")));
        Assert.Empty(Directory.EnumerateFiles(DataRoot, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task With_no_sound_output_a_stale_sound_setup_is_deleted()
    {
        var asound = Path.Combine(DataRoot, "config", "alsa", "asoundrc");
        Directory.CreateDirectory(Path.GetDirectoryName(asound)!);
        File.WriteAllText(asound, "pcm.!default { type plug slave.pcm \"hw:CARD=Old,DEV=0\" }");
        File.WriteAllText(Sound.OutputFile, "state=none\n");
        await Player.LaunchAsync();
        Assert.False(File.Exists(asound));
    }

    [Fact]
    public async Task A_changed_sound_pick_replaces_the_card()
    {
        File.WriteAllText(Sound.OutputFile, "state=ok\ncard=Intel\ndevice=3\n");
        await Player.LaunchAsync();
        Runner.Last!.Exit(0);
        await Until(() => !Player.IsRunning);
        File.WriteAllText(Sound.OutputFile, "state=ok\ncard=Other\ndevice=1\n");
        await Player.LaunchAsync();
        var text = File.ReadAllText(Path.Combine(DataRoot, "config", "alsa", "asoundrc"));
        Assert.Contains("CARD=Other,DEV=1", text);
        Assert.DoesNotContain("Intel", text, StringComparison.Ordinal);
    }

    private static string[] Common(string home)
    {
        var d = home + "/.var/app/tv.plex.PlexHTPC";
        return
        [
            "run", "--installation=couchbox", "--command=/app/bin/plex-bin",
            "--env=LD_LIBRARY_PATH=/app/lib/:/app", "--env=LC_ALL=C.UTF-8", "--env=QML_IMPORT_PATH=/app/qml/", "--env=QML2_IMPORT_PATH=/app/qml/",
            "--env=QT_PLUGIN_PATH=/app/plugins/", "--env=QTWEBENGINEPROCESS_PATH=/app/bin/QtWebEngineProcess", "--env=QTDIR=/app",
            "--env=QT_QPA_PLATFORM_PLUGIN_PATH=/app/plugins/platforms", "--env=FONTCONFIG_PATH=/etc/fonts", "--env=DISABLE_WAYLAND=1",
            "--env=PLEX_USERDATA_DIR=" + d + "/data/plex", "--env=PLEX_RESOURCE_PATH=/app/resources", "--env=PLEX_CACHE_DIR=" + d + "/cache",
            "--env=PLEX_STORAGE_INI_DIR=" + d + "/data/plex", "--env=PLEX_LOG_DIR=" + d + "/data/plex/Logs",
            "--env=PLEX_MEDIA_SERVER_RESOURCES=/app/resources",
        ];
    }

    // The blank pointer theme every flatpak game and Plex launch is given.
    private static readonly string[] Pointer = ["--env=XCURSOR_THEME=couchbox-blank", "--env=XCURSOR_PATH=/run/host/share/icons"];

    [Fact]
    public void The_launch_command_runs_plex_bin_with_the_launcher_scripts_environment()
    {
        var home = new AppsPaths().PlexHomeDir;
        Assert.Equal("/var/lib/couchbox/apps/plex-player/home", home);
        Assert.Equal([.. Common(home), .. Pointer, "tv.plex.PlexHTPC"], PlexApp.FlatpakArgs(false, new AppsPaths()));
        Assert.Equal([.. Common(home), .. Pointer, "--env=LIBGL_ALWAYS_SOFTWARE=1", "tv.plex.PlexHTPC"], PlexApp.FlatpakArgs(true, new AppsPaths()));
    }

    [Fact]
    public void The_launch_command_never_sets_the_broken_libva_path_and_has_no_empty_path_elements()
    {
        foreach (var software in new[] { false, true })
        {
            var args = PlexApp.FlatpakArgs(software, new AppsPaths());
            Assert.DoesNotContain(args, a => a.Contains("LIBVA", StringComparison.Ordinal));
            Assert.DoesNotContain(args, a => a.Contains("lib/dri", StringComparison.Ordinal));
            Assert.DoesNotContain(args, a => a.Contains("/..", StringComparison.Ordinal));
            Assert.Contains("--env=LD_LIBRARY_PATH=/app/lib/:/app", args);
        }
    }

    [Fact]
    public void The_launch_command_keeps_the_data_folders_of_before()
    {
        var apps = new AppsPaths();
        var d = apps.PlexHomeDir + "/.var/app/tv.plex.PlexHTPC";
        var args = PlexApp.FlatpakArgs(false, apps);
        Assert.Contains("--env=PLEX_USERDATA_DIR=" + d + "/data/plex", args);
        Assert.Contains("--env=PLEX_CACHE_DIR=" + d + "/cache", args);
        Assert.Contains("--env=PLEX_STORAGE_INI_DIR=" + d + "/data/plex", args);
        Assert.Contains("--env=PLEX_LOG_DIR=" + d + "/data/plex/Logs", args);
        Assert.Equal(d, PlexApp.DataRoot(apps));
    }

    [Fact]
    public void The_reviewed_htpc_commit_is_the_one_in_the_store_list()
    {
        var json = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "store/catalog.json"));
        var plex = Catalog.Parse(json).Find("plex")!;
        Assert.True(PlexApp.ReviewedHtpcCommit == plex.Flatpak!.Commit, "HTPC changed: re-check /app/bin/Plex and PlexApp.FlatpakArgs");
    }
}
