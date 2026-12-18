using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Controls;
using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Focus;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.24: game sound device, the sound test, the hold-to-leave combo and the Retro Games settings page (moved into Retro Games in 0.6.35).</summary>
public abstract class SoundComboBase : IDisposable
{
    protected readonly DirectoryInfo Tmp = Directory.CreateTempSubdirectory("couchbox-soundcombo-");

    protected SoundComboBase()
    {
        Sound = new SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound"), RunDir = Path.Combine(Tmp.FullName, "run") };
        Games = new GamesPaths
        {
            RunDir = Path.Combine(Tmp.FullName, "run/games"),
            ConfigDir = Path.Combine(Tmp.FullName, "config"),
            RuntimeDir = Path.Combine(Tmp.FullName, "xdg"),
        };
        Apps = new AppsPaths { AppsDir = Path.Combine(Tmp.FullName, "apps") };
        Directory.CreateDirectory(Sound.SoundDir);
    }

    protected SoundPaths Sound { get; }

    protected GamesPaths Games { get; }

    protected AppsPaths Apps { get; }

    protected void Output(string text) => File.WriteAllText(Sound.OutputFile, text);

    protected void InstallGames() => InstalledStore.Write(Apps, [new InstalledApp("games", "1", "retroarch", "x", "c", [], DateTimeOffset.UnixEpoch)]);

    public void Dispose() => Tmp.Delete(true);
}

public class GameAudioTests : SoundComboBase
{
    [Theory]
    [InlineData("state=ok\ncard=sofhdadsp\ncard_index=0\ndevice=4\nkind=hdmi\nlabel=TV\n", "plughw:CARD=sofhdadsp,DEV=4")]
    [InlineData("state=ok\ncard=Intel\ndevice=0\nkind=analog\n", "plughw:CARD=Intel,DEV=0")]
    [InlineData("state=ok\ncard=vc4hdmi0\ndevice=0\n", "sysdefault:CARD=vc4hdmi0")]
    [InlineData("state=ok\ncard=vc4-hdmi-1\ndevice=0\n", "sysdefault:CARD=vc4-hdmi-1")]
    [InlineData("state=ok\ncard=VC4-HDMI\n", "sysdefault:CARD=VC4-HDMI")]
    [InlineData("state=ok\ncard=Device\ndevice=99\n", "plughw:CARD=Device,DEV=99")]
    public void A_chosen_output_becomes_an_explicit_device(string file, string device)
    {
        Output(file);
        Assert.Equal(device, GameAudio.Device(Sound));
    }

    [Theory]
    [InlineData("state=none\n")]
    [InlineData("state=ok\ncard=Intel;rm\ndevice=0\n")]
    [InlineData("state=ok\ncard=\ndevice=0\n")]
    [InlineData("state=ok\ncard=Intel\ndevice=100\n")]
    [InlineData("state=ok\ncard=Intel\ndevice=-1\n")]
    [InlineData("state=ok\ncard=Intel\ndevice=x\n")]
    [InlineData("state=ok\ncard=Intel\n")]
    [InlineData("state=ok\ndevice=0\n")]
    [InlineData("state=ok\ncard=this-card-name-is-far-too-long-to-be-real\ndevice=0\n")]
    [InlineData("card=Intel\ndevice=0\n")]
    [InlineData("garbage")]
    public void Anything_else_gives_no_device(string file)
    {
        Output(file);
        Assert.Null(GameAudio.Device(Sound));
    }

    [Fact]
    public void A_missing_or_oversize_file_gives_no_device()
    {
        Assert.Null(GameAudio.Device(Sound));
        Output("state=ok\ncard=Intel\ndevice=0\n" + new string('x', SoundTestService.MaxBytes));
        Assert.Null(GameAudio.Device(Sound));
    }

    [Fact]
    public void The_label_comes_with_the_device()
    {
        Output("state=ok\ncard=Intel\ndevice=0\nlabel=TV (S90F) over HDMI\n");
        var output = GameAudio.Read(Sound)!;
        Assert.Equal("TV (S90F) over HDMI", output.Label);
    }
}

public class RetroArchAudioConfigTests
{
    [Fact]
    public void The_device_line_is_only_there_when_one_was_given_and_never_default()
    {
        var apps = new AppsPaths();
        var without = RetroArchConfig.Build(apps);
        Assert.DoesNotContain("audio_device", without);
        Assert.Contains("audio_driver = \"alsa\"\n", without);

        var with = RetroArchConfig.Build(apps, "plughw:CARD=Intel,DEV=0");
        Assert.Contains("audio_device = \"plughw:CARD=Intel,DEV=0\"\n", with);
        Assert.DoesNotContain("\"default\"", with);
    }

    [Fact]
    public void Sound_is_switched_on_unmuted_and_synced()
    {
        var cfg = RetroArchConfig.Build(new AppsPaths());
        Assert.Contains("audio_enable = \"true\"\n", cfg);
        Assert.Contains("audio_mute_enable = \"false\"\n", cfg);
        Assert.Contains("audio_sync = \"true\"\n", cfg);
    }

    [Fact]
    public void Vsync_is_off_and_the_audio_latency_is_96_ms_so_a_software_rendered_4K_TV_keeps_its_sound()
    {
        var cfg = RetroArchConfig.Build(new AppsPaths());
        Assert.Contains("video_vsync = \"false\"\n", cfg);
        Assert.Contains("audio_latency = \"96\"\n", cfg);
        Assert.Contains("audio_rate_control = \"false\"\n", cfg);
        Assert.Equal(cfg, RetroArchConfig.Build(new AppsPaths(), "plughw:CARD=Intel,DEV=0").Replace("audio_device = \"plughw:CARD=Intel,DEV=0\"\n", string.Empty));
    }

    [Theory]
    [InlineData("a\"b")]
    [InlineData("a\nb")]
    [InlineData("")]
    public void An_odd_device_is_not_written(string device)
    {
        Assert.DoesNotContain("audio_device", RetroArchConfig.Build(new AppsPaths(), device));
    }

    [Fact]
    public void The_menu_toggle_combos_stay_off()
    {
        var cfg = RetroArchConfig.Build(new AppsPaths(), "plughw:CARD=Intel,DEV=0");
        Assert.Contains("input_menu_toggle_gamepad_combo = \"0\"\n", cfg);
        Assert.Contains("input_enable_hotkey = \"f15\"\n", cfg);
    }
}

public class GamePlayerSoundTests : PlayerTestBase
{
    [Fact]
    public async Task The_chosen_device_reaches_the_config_and_the_log_and_the_leave_setting_reaches_the_watcher()
    {
        Directory.CreateDirectory(Path.Combine(Tmp.FullName, "sound"));
        File.WriteAllText(Path.Combine(Tmp.FullName, "sound", "output"), "state=ok\ncard=vc4hdmi0\ndevice=0\n");
        Assert.Equal(LaunchOutcome.Started, await Player.LaunchAsync(Rom));
        Assert.Contains("audio_device = \"sysdefault:CARD=vc4hdmi0\"\n", File.ReadAllText(Games.ConfigFile));
        Assert.Contains("couchbox-games: game sound goes to sysdefault:CARD=vc4hdmi0", Log);
        Assert.Equal(LeaveGameSetting.Default, Input.LastSetting);
        Assert.DoesNotContain(Log, l => l.Contains("Secret"));
    }

    [Fact]
    public async Task With_no_output_chosen_there_is_no_device_line()
    {
        Assert.Equal(LaunchOutcome.Started, await Player.LaunchAsync(Rom));
        Assert.DoesNotContain("audio_device", File.ReadAllText(Games.ConfigFile));
        Assert.Contains("couchbox-games: no sound output chosen", Log);
    }
}

public class GameSoundTestTests : SoundComboBase
{
    private sealed class Proc(int code, string errors) : IRunningGame
    {
        public Task<int> Exited { get; } = code < 0 ? new TaskCompletionSource<int>().Task : Task.FromResult(code);

        public string ErrorText => errors;

        public bool Terminated { get; private set; }

        public Task TerminateAsync()
        {
            Terminated = true;
            return Task.CompletedTask;
        }
    }

    private sealed class Runner(Proc? proc) : IGameRunner
    {
        public List<(string File, string[] Args, Dictionary<string, string> Env)> Started { get; } = [];

        public IRunningGame? Start(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> environment)
        {
            Started.Add((file, [.. args], new Dictionary<string, string>(environment)));
            return proc;
        }
    }

    private readonly List<string> _log = [];

    private GameSoundTest Make(Runner runner, bool playing = false, TimeSpan? limit = null, bool chime = true)
    {
        var chimePath = Path.Combine(Tmp.FullName, "chime-src.wav");
        if (chime)
        {
            File.WriteAllText(chimePath, "RIFF");
        }

        return new GameSoundTest(runner, Games, Apps, () => playing, Sound, _ => true, chimePath, limit, _log.Add);
    }

    private void Ready()
    {
        InstallGames();
        Output("state=ok\ncard=Intel\ndevice=0\nlabel=TV over HDMI\n");
    }

    [Fact]
    public async Task It_runs_the_game_command_shape_with_the_game_environment_and_device()
    {
        Ready();
        var runner = new Runner(new Proc(0, string.Empty));
        var result = await Make(runner).RunAsync();
        Assert.True(result.Played);
        Assert.Equal("Played the test sound on TV over HDMI. If you heard it, games have sound too.", result.Message);

        var (file, args, env) = Assert.Single(runner.Started);
        Assert.Equal("/usr/bin/setpriv", file);
        Assert.Equal(["--ambient-caps=-all", "--inh-caps=-all", "/usr/bin/flatpak"], args[..3]);
        Assert.Equal(
        [
            "run", "--installation=couchbox", "--nofilesystem=host", $"--filesystem={Games.RunDir}:ro", "--command=python3",
            "org.libretro.RetroArch", Path.Combine(Games.RunDir, "sound-test.py"), "plughw:CARD=Intel,DEV=0", Path.Combine(Games.RunDir, "chime.wav"),
        ],
        args[3..]);
        Assert.Equal(Games.RuntimeDir, env["XDG_RUNTIME_DIR"]);
        Assert.Equal("wayland-0", env["WAYLAND_DISPLAY"]);
        Assert.Contains("couchbox-games: sound test exit=0", _log);
    }

    [Fact]
    public async Task The_script_and_chime_are_written_fresh_into_the_run_folder()
    {
        Ready();
        Directory.CreateDirectory(Games.RunDir);
        File.WriteAllText(Path.Combine(Games.RunDir, "sound-test.py"), "tampered");
        await Make(new Runner(new Proc(0, string.Empty))).RunAsync();
        var script = File.ReadAllText(Path.Combine(Games.RunDir, "sound-test.py"));
        Assert.Equal(GameSoundTest.Script, script);
        Assert.Contains("snd_pcm_open", script);
        Assert.Equal("RIFF", File.ReadAllText(Path.Combine(Games.RunDir, "chime.wav")));
        Assert.Empty(Directory.GetFiles(Games.RunDir, "*.tmp"));
    }

    [Theory]
    [InlineData(2, "Device or resource busy", "Another program is using the sound right now. Try again in a moment.")]
    [InlineData(2, "No such device", "Couldn't play the test sound.")]
    [InlineData(3, "", "Couldn't play the test sound.")]
    [InlineData(4, "", "Couldn't play the test sound.")]
    [InlineData(1, "error: app/org.libretro.RetroArch/x86_64/stable not installed", "Install Retro Games from the Store first.")]
    [InlineData(1, "", "Couldn't play the test sound.")]
    public async Task Exit_codes_and_errors_become_plain_messages(int code, string errors, string message)
    {
        Ready();
        var result = await Make(new Runner(new Proc(code, errors))).RunAsync();
        Assert.False(result.Played);
        Assert.Equal(message, result.Message);
        Assert.Contains($"couchbox-games: sound test exit={code}", _log);
    }

    [Fact]
    public async Task No_output_chosen_means_nothing_is_started()
    {
        InstallGames();
        Output("state=none\n");
        var runner = new Runner(new Proc(0, string.Empty));
        var result = await Make(runner).RunAsync();
        Assert.Equal("No sound output was found on this box.", result.Message);
        Assert.Empty(runner.Started);
    }

    [Fact]
    public async Task Without_the_games_app_it_says_to_install_it()
    {
        Output("state=ok\ncard=Intel\ndevice=0\n");
        var runner = new Runner(new Proc(0, string.Empty));
        Assert.Equal("Install Retro Games from the Store first.", (await Make(runner).RunAsync()).Message);
        Assert.Empty(runner.Started);
    }

    [Fact]
    public async Task Not_while_a_game_is_running()
    {
        Ready();
        var runner = new Runner(new Proc(0, string.Empty));
        var result = await Make(runner, playing: true).RunAsync();
        Assert.False(result.Played);
        Assert.Equal(GameSoundTest.GameRunningText, result.Message);
        Assert.Empty(runner.Started);
    }

    [Fact]
    public async Task A_test_that_hangs_is_stopped_after_the_time_limit()
    {
        Ready();
        var hung = new Proc(-1, string.Empty);
        var result = await Make(new Runner(hung), limit: TimeSpan.FromMilliseconds(50)).RunAsync();
        Assert.True(hung.Terminated);
        Assert.Equal("Couldn't play the test sound.", result.Message);
    }

    [Fact]
    public async Task Only_one_test_runs_at_a_time()
    {
        Ready();
        var hung = new Proc(-1, string.Empty);
        var test = Make(new Runner(hung), limit: TimeSpan.FromMilliseconds(400));
        var first = test.RunAsync();
        Assert.True(test.IsRunning);
        Assert.Equal(GameSoundTest.PlayingText, (await test.RunAsync()).Message);
        await first;
        Assert.False(test.IsRunning);
    }

    [Fact]
    public async Task A_runner_that_cannot_start_says_to_install_games()
    {
        Ready();
        var result = await Make(new Runner(null)).RunAsync();
        Assert.Equal("Install Retro Games from the Store first.", result.Message);
    }

    [Fact]
    public async Task A_missing_chime_is_a_plain_failure()
    {
        Ready();
        var runner = new Runner(new Proc(0, string.Empty));
        Assert.Equal("Couldn't play the test sound.", (await Make(runner, chime: false).RunAsync()).Message);
        Assert.Empty(runner.Started);
    }

    [Fact]
    public void The_script_uses_alsa_through_ctypes_and_the_agreed_exit_codes()
    {
        Assert.Contains("ctypes.CDLL(\"libasound.so.2\")", GameSoundTest.Script);
        Assert.Contains("return 2", GameSoundTest.Script);
        Assert.Contains("return 3", GameSoundTest.Script);
        Assert.Contains("snd_pcm_drain", GameSoundTest.Script);
    }
}

public class LeaveComboResolveTests
{
    private static DeviceKeys Pad(IEnumerable<int> codes, ushort vendor = 0, ushort product = 0) => new(DeviceKeys.Bitmap(codes), vendor, product);

    private static readonly LeaveGameSetting StartSelect = LeaveGameSetting.Default;
    private static readonly LeaveGameSetting LbRb = new(LeaveChoice.LbRb);

    [Fact]
    public void A_pad_with_start_and_select_uses_them()
    {
        var pad = Pad([0x130, 0x131, 0x136, 0x137, 0x13a, 0x13b, 0x13c]);
        Assert.Equal(((ushort)0x13b, (ushort)0x13a), LeaveCombo.Resolve(StartSelect, pad));
        Assert.Equal(((ushort)0x136, (ushort)0x137), LeaveCombo.Resolve(LbRb, pad));
    }

    [Fact]
    public void The_xbox_one_s_bluetooth_id_uses_its_raw_indexes()
    {
        var pad = Pad([0x130, 0x131, 0x133, 0x134, 0x135, 0x136, 0x137, 0x138, 0x139], 0x045e, 0x02e0);
        Assert.Equal(((ushort)0x137, (ushort)0x136), LeaveCombo.Resolve(StartSelect, pad));
        Assert.Equal(((ushort)0x134, (ushort)0x135), LeaveCombo.Resolve(LbRb, pad));
    }

    [Fact]
    public void Start_and_select_bits_win_over_the_xbox_id()
    {
        var pad = Pad([0x13a, 0x13b, 0x136, 0x137], 0x045e, 0x02e0);
        Assert.Equal(((ushort)0x13b, (ushort)0x13a), LeaveCombo.Resolve(StartSelect, pad));
    }

    [Fact]
    public void A_generic_joystick_class_pad_uses_base3_and_base4()
    {
        var pad = Pad([0x120, 0x121, 0x122, 0x123, 0x124, 0x125, 0x126, 0x127, 0x128, 0x129], 0x0079, 0x0011);
        Assert.Equal(((ushort)0x129, (ushort)0x128), LeaveCombo.Resolve(StartSelect, pad));
        Assert.Equal(((ushort)0x124, (ushort)0x125), LeaveCombo.Resolve(LbRb, pad));
    }

    [Fact]
    public void A_pad_that_matches_nothing_does_not_take_the_named_choices_but_takes_custom()
    {
        var pad = Pad([0x130, 0x131]);
        Assert.Null(LeaveCombo.Resolve(StartSelect, pad));
        Assert.Null(LeaveCombo.Resolve(LbRb, pad));
        Assert.Equal(((ushort)0x130, (ushort)0x131), LeaveCombo.Resolve(new LeaveGameSetting(LeaveChoice.Custom, 0x130, 0x131), pad));
        Assert.Null(LeaveCombo.Resolve(new LeaveGameSetting(LeaveChoice.Custom, 0x130, 0x132), pad));
    }

    [Fact]
    public void Keyboards_remotes_and_mice_never_take_part()
    {
        // KEY_ESC, KEY_ENTER, KEY_HOMEPAGE and a mouse's BTN_LEFT/RIGHT (0x110, 0x111 are in the range, so they count as buttons).
        var keyboard = Pad([1, 28, 172, 158]);
        Assert.False(keyboard.IsPad);
        Assert.Null(LeaveCombo.Resolve(StartSelect, keyboard));
        Assert.Null(LeaveCombo.Resolve(new LeaveGameSetting(LeaveChoice.Custom, 0x130, 0x131), keyboard));
        Assert.Null(LeaveCombo.Resolve(StartSelect, Pad([])));
        Assert.Null(LeaveCombo.Resolve(StartSelect, Pad([0x13a, 0x13b], 0, 0) is var p && !p.IsPad ? p : new DeviceKeys(new byte[8], 0, 0)));
    }

    [Fact]
    public void The_bitmap_reader_is_safe_with_out_of_range_codes()
    {
        var keys = Pad([0x130]);
        Assert.False(keys.Has(-1));
        Assert.False(keys.Has(5000));
        Assert.True(keys.Has(0x130));
    }
}

public class ComboDetectorTests
{
    private static readonly (ushort, ushort) Pair = (0x13b, 0x13a);

    private static InputEvent Key(int code, int value) => new(1, (ushort)code, value);

    private static TimeSpan T(double seconds) => TimeSpan.FromSeconds(seconds);

    private static ComboDetector Make(params string[] devices)
    {
        var detector = new ComboDetector();
        foreach (var device in devices)
        {
            detector.Add(device, Pair);
        }

        return detector;
    }

    [Fact]
    public void Both_held_for_two_seconds_fires_once()
    {
        var d = Make("a");
        d.Feed("a", Key(0x13b, 1), T(10));
        d.Feed("a", Key(0x13a, 1), T(10.2));
        Assert.False(d.Check(T(12.1)));
        Assert.True(d.Check(T(12.2)));
        Assert.False(d.Check(T(20)));
    }

    [Fact]
    public void It_does_not_fire_at_1_9_seconds()
    {
        var d = Make("a");
        d.Feed("a", Key(0x13b, 1), T(0));
        d.Feed("a", Key(0x13a, 1), T(0));
        Assert.False(d.Check(T(1.9)));
        Assert.True(d.Check(T(2.0)));
    }

    [Fact]
    public void A_tap_never_fires()
    {
        var d = Make("a");
        d.Feed("a", Key(0x13b, 1), T(0));
        d.Feed("a", Key(0x13a, 1), T(0.1));
        d.Feed("a", Key(0x13b, 0), T(0.3));
        d.Feed("a", Key(0x13a, 0), T(0.35));
        Assert.False(d.Check(T(5)));
    }

    [Fact]
    public void Letting_go_of_either_cancels_and_pressing_again_starts_over()
    {
        var d = Make("a");
        d.Feed("a", Key(0x13b, 1), T(0));
        d.Feed("a", Key(0x13a, 1), T(0));
        d.Feed("a", Key(0x13a, 0), T(1.5));
        Assert.False(d.Check(T(3)));
        d.Feed("a", Key(0x13a, 1), T(3));
        Assert.False(d.Check(T(4.9)));
        Assert.True(d.Check(T(5.0)));
    }

    [Fact]
    public void It_does_not_fire_again_until_both_were_released()
    {
        var d = Make("a");
        d.Feed("a", Key(0x13b, 1), T(0));
        d.Feed("a", Key(0x13a, 1), T(0));
        Assert.True(d.Check(T(2)));

        // One let go and pressed again while the other stays down: still the same hold.
        d.Feed("a", Key(0x13a, 0), T(3));
        d.Feed("a", Key(0x13a, 1), T(3.1));
        Assert.False(d.Check(T(10)));

        d.Feed("a", Key(0x13a, 0), T(11));
        d.Feed("a", Key(0x13b, 0), T(11));
        d.Feed("a", Key(0x13b, 1), T(12));
        d.Feed("a", Key(0x13a, 1), T(12));
        Assert.False(d.Check(T(13.9)));
        Assert.True(d.Check(T(14)));
    }

    [Fact]
    public void A_button_of_another_device_does_not_count()
    {
        var d = Make("a", "b");
        d.Feed("a", Key(0x13b, 1), T(0));
        d.Feed("b", Key(0x13a, 1), T(0));
        Assert.False(d.Check(T(10)));
    }

    [Fact]
    public void Repeats_and_other_keys_are_ignored()
    {
        var d = Make("a");
        d.Feed("a", Key(0x13b, 1), T(0));
        d.Feed("a", Key(0x13a, 2), T(0)); // a repeat alone is not a press
        d.Feed("a", Key(0x130, 1), T(0));
        Assert.False(d.Check(T(10)));
        d.Feed("a", Key(0x13a, 1), T(10));
        d.Feed("a", Key(0x13a, 2), T(11)); // repeats do not restart the timer
        Assert.True(d.Check(T(12)));
    }

    [Fact]
    public void A_dropped_sync_or_a_removed_device_clears_the_state()
    {
        var d = Make("a", "b");
        foreach (var device in new[] { "a", "b" })
        {
            d.Feed(device, Key(0x13b, 1), T(0));
            d.Feed(device, Key(0x13a, 1), T(0));
        }

        d.Feed("a", new InputEvent(0, 3, 0), T(1));
        d.Remove("b");
        Assert.False(d.Check(T(5)));

        // After the drop a new press is needed.
        d.Feed("a", Key(0x13b, 1), T(6));
        Assert.False(d.Check(T(9)));
    }

    [Fact]
    public void An_unknown_device_is_ignored()
    {
        var d = Make("a");
        d.Feed("zzz", Key(0x13b, 1), T(0));
        d.Feed("zzz", Key(0x13a, 1), T(0));
        Assert.False(d.Check(T(5)));
    }
}

public class ComboRecorderTests
{
    private static InputEvent Key(int code, int value) => new(1, (ushort)code, value);

    private static TimeSpan T(double s) => TimeSpan.FromSeconds(s);

    [Fact]
    public void Two_pad_buttons_held_two_seconds_are_found_smaller_code_first()
    {
        var r = new ComboRecorder();
        r.Feed("a", Key(0x137, 1), T(0));
        r.Feed("a", Key(0x130, 1), T(0.5));
        Assert.Null(r.Check(T(2.4)));
        Assert.Equal(((ushort)0x130, (ushort)0x137), r.Check(T(2.5)));
    }

    [Fact]
    public void A_third_button_or_a_release_starts_the_count_again()
    {
        var r = new ComboRecorder();
        r.Feed("a", Key(0x130, 1), T(0));
        r.Feed("a", Key(0x131, 1), T(0));
        r.Feed("a", Key(0x132, 1), T(1));
        Assert.Null(r.Check(T(5)));
        r.Feed("a", Key(0x132, 0), T(5));
        Assert.Null(r.Check(T(6.9)));
        Assert.NotNull(r.Check(T(7)));
    }

    [Fact]
    public void Keys_outside_the_pad_range_and_other_devices_do_not_count()
    {
        var r = new ComboRecorder();
        r.Feed("kbd", Key(1, 1), T(0));
        r.Feed("kbd", Key(28, 1), T(0));
        r.Feed("a", Key(0x130, 1), T(0));
        r.Feed("b", Key(0x131, 1), T(0));
        Assert.Null(r.Check(T(10)));
        r.Feed("a", Key(0x300, 1), T(0));
        Assert.Null(r.Check(T(10)));
    }

    [Fact]
    public void A_dropped_sync_forgets_the_device()
    {
        var r = new ComboRecorder();
        r.Feed("a", Key(0x130, 1), T(0));
        r.Feed("a", Key(0x131, 1), T(0));
        r.Feed("a", new InputEvent(0, 3, 0), T(1));
        Assert.Null(r.Check(T(10)));
    }
}

public class LeaveGameStoreTests : SoundComboBase
{
    private LeaveGameStore Store => new(Games);

    private void Raw(string text)
    {
        Directory.CreateDirectory(Games.ConfigDir);
        File.WriteAllText(Games.LeaveFile, text);
    }

    [Fact]
    public void Missing_means_start_select()
    {
        Assert.Equal(LeaveGameSetting.Default, Store.Load());
        Assert.Equal(LeaveChoice.StartSelect, Store.Load().Choice);
    }

    [Fact]
    public void It_round_trips_every_choice_and_keeps_the_custom_pair()
    {
        foreach (var setting in new[]
        {
            new LeaveGameSetting(LeaveChoice.StartSelect),
            new LeaveGameSetting(LeaveChoice.LbRb),
            new LeaveGameSetting(LeaveChoice.Custom, 0x130, 0x2ff),
            new LeaveGameSetting(LeaveChoice.LbRb, 0x100, 0x131),
        })
        {
            Assert.True(Store.Save(setting));
            Assert.Equal(setting, Store.Load());
        }

        Assert.Empty(Directory.GetFiles(Games.ConfigDir, "*.tmp"));
    }

    [Fact]
    public void The_file_is_private_to_the_launcher_user()
    {
        Store.Save(LeaveGameSetting.Default);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Games.LeaveFile));
        }
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"choice\":\"banana\"}")]
    [InlineData("{\"choice\":3}")]
    [InlineData("{\"choice\":\"custom\"}")]
    [InlineData("{\"choice\":\"custom\",\"custom\":[304,304]}")]
    [InlineData("{\"choice\":\"custom\",\"custom\":[255,304]}")]
    [InlineData("{\"choice\":\"custom\",\"custom\":[304,768]}")]
    [InlineData("{\"choice\":\"custom\",\"custom\":[304]}")]
    [InlineData("{\"choice\":\"lb-rb\",\"custom\":\"x\"}")]
    [InlineData("{\"choice\":\"lb-rb\",\"custom\":[1.5,2.5]}")]
    public void Anything_bad_is_the_default(string text)
    {
        Raw(text);
        Assert.Equal(LeaveGameSetting.Default, Store.Load());
    }

    [Fact]
    public void An_oversize_file_is_the_default()
    {
        Raw("{\"choice\":\"lb-rb\"}" + new string(' ', LeaveGameStore.MaxBytes));
        Assert.Equal(LeaveGameSetting.Default, Store.Load());
    }

    [Fact]
    public void An_invalid_setting_is_not_saved()
    {
        Assert.False(Store.Save(new LeaveGameSetting(LeaveChoice.Custom, 0x130, 0x130)));
        Assert.False(Store.Save(new LeaveGameSetting(LeaveChoice.Custom)));
        Assert.False(File.Exists(Games.LeaveFile));
    }

    [Fact]
    public void Custom_codes_must_be_in_the_pad_range_and_different()
    {
        Assert.True(LeaveGameSetting.ValidPair(0x100, 0x2ff));
        Assert.False(LeaveGameSetting.ValidPair(0xff, 0x130));
        Assert.False(LeaveGameSetting.ValidPair(0x130, 0x300));
        Assert.False(LeaveGameSetting.ValidPair(0x130, 0x130));
    }
}

public class GameSettingsPageTests : SoundComboBase
{
    private sealed class Recorder : IComboRecorder
    {
        public TaskCompletionSource<(ushort, ushort)?> Result { get; } = new();

        public int Calls { get; private set; }

        public TimeSpan Timeout { get; private set; }

        public async Task<(ushort A, ushort B)?> RecordAsync(TimeSpan timeout, CancellationToken ct)
        {
            Calls++;
            Timeout = timeout;
            using var _ = ct.Register(() => Result.TrySetResult(null));
            return await Result.Task;
        }
    }

    private sealed class Fake : IGameRunner
    {
        public IRunningGame? Start(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> environment) => null;
    }

    private sealed class Held : IGameRunner
    {
        public TaskCompletionSource<int> Exit { get; } = new();

        public IRunningGame? Start(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> environment) => new Game(Exit.Task);

        private sealed class Game(Task<int> exited) : IRunningGame
        {
            public Task<int> Exited => exited;

            public string ErrorText => string.Empty;

            public Task TerminateAsync() => Task.CompletedTask;
        }
    }

    private readonly Recorder _recorder = new();

    private GameSettingsPageModel Make(IGameRunner? runner = null, bool ready = false)
    {
        var chime = Path.Combine(Tmp.FullName, "chime-src.wav");
        if (ready)
        {
            File.WriteAllText(chime, "RIFF");
            InstallGames();
            Output("state=ok\ncard=Intel\ndevice=0\nlabel=Analog audio\n");
        }

        var test = new GameSoundTest(runner ?? new Fake(), Games, Apps, () => false, Sound, _ => true, chime, null, _ => { });
        return new GameSettingsPageModel(new LeaveGameStore(Games), _recorder, test);
    }

    [Fact]
    public void The_rows_name_the_two_seconds()
    {
        var page = Make();
        Assert.Equal(
            ["Leave a game: Hold Start + Select for 2 seconds", "Record your own buttons", "Test game sound", "Send sound to: Use box default", "Box art", "Systems", "Controls", "ROMs folder", "Games library", "Updates: Up to date"],
            page.Rows.Select(GameSettingsPageModel.Text));
        Assert.Contains("Xbox/Guide button, Home, Back and Esc still work", GameSettingsPageModel.HelpText);
    }

    [Fact]
    public void Select_and_right_step_forward_left_steps_back_and_it_is_saved_at_once()
    {
        var page = Make();
        Assert.True(page.Handle(NavCommand.Select));
        Assert.Equal(LeaveChoice.LbRb, new LeaveGameStore(Games).Load().Choice);
        Assert.Equal("Leave a game: Hold LB + RB for 2 seconds", GameSettingsPageModel.Text(page.Rows[0]));

        // Without a recorded pair it wraps straight back to Start + Select.
        page.Handle(NavCommand.Right);
        Assert.Equal(LeaveChoice.StartSelect, new LeaveGameStore(Games).Load().Choice);
        page.Handle(NavCommand.Left);
        Assert.Equal(LeaveChoice.LbRb, page.Setting.Choice);
    }

    [Fact]
    public void Your_own_buttons_are_only_offered_once_recorded()
    {
        new LeaveGameStore(Games).Save(new LeaveGameSetting(LeaveChoice.StartSelect, 0x130, 0x131));
        var page = Make();
        page.Handle(NavCommand.Right);
        page.Handle(NavCommand.Right);
        Assert.Equal(LeaveChoice.Custom, page.Setting.Choice);
        Assert.Equal("Leave a game: Hold your own buttons for 2 seconds", GameSettingsPageModel.Text(page.Rows[0]));
        page.Handle(NavCommand.Right);
        Assert.Equal(LeaveChoice.StartSelect, page.Setting.Choice);
        page.Handle(NavCommand.Left);
        Assert.Equal(LeaveChoice.Custom, page.Setting.Choice);
    }

    [Fact]
    public void Up_and_down_move_and_back_home_menu_are_left_to_the_launcher()
    {
        var page = Make();
        page.Handle(NavCommand.Down);
        Assert.Equal(1, page.Focus);
        page.Handle(NavCommand.Down);
        page.Handle(NavCommand.Down);
        Assert.Equal(GameSettingsPageModel.SoundRow, page.Focus);
        page.Handle(NavCommand.Down);
        Assert.Equal(GameSettingsPageModel.BoxArtRow, page.Focus);
        page.Handle(NavCommand.Down);
        Assert.Equal(GameSettingsPageModel.SystemsRow, page.Focus);
        // The three entries moved here from the Retro Games page come in this order: Controls, ROMs folder, Games library.
        page.Handle(NavCommand.Down);
        Assert.Equal(GameSettingsPageModel.ControlsRow, page.Focus);
        page.Handle(NavCommand.Down);
        Assert.Equal(GameSettingsPageModel.RomsFolderRow, page.Focus);
        page.Handle(NavCommand.Down);
        Assert.Equal(GameSettingsPageModel.LibraryRow, page.Focus);
        page.Handle(NavCommand.Down);
        Assert.Equal(GameSettingsPageModel.UpdatesRow, page.Focus);
        page.Handle(NavCommand.Down);
        Assert.Equal(GameSettingsPageModel.UpdatesRow, page.Focus);
        for (var i = 0; i < 7; i++)
        {
            page.Handle(NavCommand.Up);
        }

        Assert.Equal(GameSettingsPageModel.TestRow, page.Focus);
        page.Handle(NavCommand.Up);
        Assert.Equal(1, page.Focus);
        Assert.False(page.Handle(NavCommand.Back));
        Assert.False(page.Handle(NavCommand.Home));
        Assert.False(page.HandleEscape());
    }

    [Fact]
    public async Task Recording_saves_the_pair_and_switches_to_your_own_buttons()
    {
        var page = Make();
        page.FocusRow(1);
        page.Handle(NavCommand.Select);
        Assert.True(page.Recording);
        Assert.Equal(GameSettingsPageModel.RecordingText, page.Status);
        Assert.Equal(TimeSpan.FromSeconds(15), _recorder.Timeout);

        _recorder.Result.SetResult(((ushort)0x130, (ushort)0x137));
        await page.Pending;
        Assert.False(page.Recording);
        Assert.Equal("Saved. Hold those two buttons for 2 seconds to leave a game.", page.Status);
        Assert.Equal(new LeaveGameSetting(LeaveChoice.Custom, 0x130, 0x137), new LeaveGameStore(Games).Load());
    }

    [Fact]
    public async Task While_recording_every_command_is_swallowed_and_esc_cancels()
    {
        var page = Make();
        page.FocusRow(1);
        page.Handle(NavCommand.Select);
        foreach (var command in Enum.GetValues<NavCommand>())
        {
            Assert.True(page.Handle(command), command.ToString());
        }

        Assert.True(page.Recording);
        Assert.Equal(1, page.Focus);
        Assert.Equal(LeaveChoice.StartSelect, page.Setting.Choice);

        Assert.True(page.HandleEscape());
        await page.Pending;
        Assert.False(page.Recording);
        Assert.Equal("Recording cancelled.", page.Status);
        Assert.False(File.Exists(Games.LeaveFile));
    }

    [Fact]
    public async Task Nothing_held_in_time_changes_nothing()
    {
        var page = Make();
        page.FocusRow(1);
        page.Handle(NavCommand.Select);
        _recorder.Result.SetResult(null);
        await page.Pending;
        Assert.Equal("No buttons were held. Nothing changed.", page.Status);
        Assert.False(File.Exists(Games.LeaveFile));
        Assert.False(page.Recording);
    }

    [Fact]
    public async Task The_page_ends_its_recording_when_it_is_left()
    {
        var page = Make();
        page.FocusRow(1);
        page.Handle(NavCommand.Select);
        page.Dispose();
        await page.Pending;
        Assert.False(page.Recording);
        Assert.False(File.Exists(Games.LeaveFile));
    }

    [Fact]
    public async Task Test_game_sound_shows_playing_then_the_result()
    {
        var held = new Held();
        var page = Make(held, ready: true);
        page.FocusRow(2);
        page.Handle(NavCommand.Select);
        Assert.True(page.Testing);
        Assert.Equal("Playing…", page.Status);

        held.Exit.SetResult(0);
        await page.Pending;
        Assert.False(page.Testing);
        Assert.Equal("Played the test sound on Analog audio. If you heard it, games have sound too.", page.Status);
    }

    [Fact]
    public async Task Test_game_sound_with_no_output_says_so()
    {
        var page = Make();
        page.FocusRow(2);
        page.Handle(NavCommand.Select);
        await page.Pending;
        Assert.False(page.Testing);
        Assert.Equal(GameSoundTest.NoOutputText, page.Status);
    }

    [Fact]
    public async Task A_bad_record_result_is_not_saved()
    {
        var page = Make();
        page.FocusRow(1);
        page.Handle(NavCommand.Select);
        _recorder.Result.SetResult(((ushort)0x130, (ushort)0x130));
        await page.Pending;
        Assert.False(File.Exists(Games.LeaveFile));
        Assert.Equal(GameSettingsPageModel.NothingHeldText, page.Status);
    }
}

public class GameSettingsNavigationTests
{
    private static LauncherNavigation At(string path, bool locked = false)
    {
        var session = new Couchbox.Launcher.Pin.PinSession();
        var nav = new LauncherNavigation(session);
        nav.SyncFromPath(path);
        if (!locked)
        {
            session.Unlock();
        }

        return nav;
    }

    [Fact]
    public void The_main_settings_menu_never_has_retro_games_or_box_art_installed_or_not()
    {
        var nav = new LauncherNavigation();
        foreach (var tailscale in new[] { false, true })
        {
            foreach (var install in new[] { false, true })
            {
                nav.SetTailscaleInstalled(tailscale);
                nav.SetInstallOffered(install);
                Assert.DoesNotContain("game-settings", nav.Menu);
                Assert.DoesNotContain("boxart", nav.Menu);
                Assert.DoesNotContain("games-settings", nav.Menu);
            }
        }

        Assert.DoesNotContain("game-settings", LauncherNavigation.MenuEntries);
        Assert.DoesNotContain("boxart", LauncherNavigation.MenuEntries);
        Assert.Equal(12, LauncherNavigation.MenuEntries.Length);
    }

    [Fact]
    public void The_routes_are_under_games_behind_the_pin_and_the_old_ones_are_just_Home()
    {
        var nav = At("/games/settings", locked: true);
        Assert.Equal(LauncherScreen.GameSettings, nav.Screen);
        Assert.Equal("/games/settings", nav.Path);
        Assert.True(nav.NeedsPin);

        nav.SyncFromPath("/games/box-art");
        Assert.Equal(LauncherScreen.BoxArt, nav.Screen);
        Assert.Equal("/games/box-art", nav.Path);
        Assert.True(nav.NeedsPin);

        foreach (var old in new[] { "/settings/games", "/settings/box-art" })
        {
            nav.SyncFromPath(old);
            Assert.Equal(LauncherScreen.Home, nav.Screen);
        }
    }

    [Fact]
    public void Back_from_the_page_returns_to_Retro_Games_with_the_Settings_button_and_the_pin_locks_again()
    {
        var session = new Couchbox.Launcher.Pin.PinSession();
        var nav = new LauncherNavigation(session);
        nav.Go(LauncherScreen.GameSettings);
        Assert.True(nav.NeedsPin);
        session.Unlock();
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Games, nav.Screen);
        Assert.Equal(GamesViewModel.SettingsId, nav.TakeGamesReturnEntry());
        Assert.False(session.IsUnlocked);
    }

    [Fact]
    public void Esc_on_the_pin_pad_in_front_of_the_page_returns_to_Retro_Games_the_same_way()
    {
        var nav = At("/games/settings", locked: true);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Games, nav.Screen);
        Assert.Equal(GamesViewModel.SettingsId, nav.TakeGamesReturnEntry());

        var boxArt = At("/games/box-art", locked: true);
        boxArt.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Games, boxArt.Screen);
        Assert.Equal(GamesViewModel.SettingsId, boxArt.TakeGamesReturnEntry());
    }

    [Fact]
    public void Home_goes_Home_from_the_page_and_from_box_art_and_locks_the_pin()
    {
        foreach (var path in new[] { "/games/settings", "/games/box-art" })
        {
            var session = new Couchbox.Launcher.Pin.PinSession();
            var nav = new LauncherNavigation(session);
            nav.SyncFromPath(path);
            session.Unlock();
            nav.Apply(NavCommand.Home);
            Assert.Equal(LauncherScreen.Home, nav.Screen);
            Assert.False(session.IsUnlocked);
            Assert.Null(nav.TakeGamesReturnEntry());
            Assert.False(nav.TakeGameSettingsReturn());
        }
    }

    [Fact]
    public void Home_leaves_even_while_box_art_or_the_page_keeps_Back_for_itself()
    {
        foreach (var path in new[] { "/games/settings", "/games/box-art" })
        {
            var nav = At(path);
            nav.Page = new KeepsBack();
            nav.Apply(NavCommand.Back);
            Assert.Equal(path == "/games/settings" ? LauncherScreen.GameSettings : LauncherScreen.BoxArt, nav.Screen);
            nav.Apply(NavCommand.Home);
            Assert.Equal(LauncherScreen.Home, nav.Screen);
        }
    }

    [Fact]
    public void Back_from_box_art_returns_to_the_page_with_the_Box_art_row_but_an_inner_view_keeps_Back_first()
    {
        var nav = At("/games/box-art");
        var page = new KeepsBack();
        nav.Page = page;
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.BoxArt, nav.Screen);
        Assert.Equal(1, page.Seen);
        page.Keep = false;
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.GameSettings, nav.Screen);
        Assert.True(nav.TakeGameSettingsReturn());
        Assert.False(nav.TakeGameSettingsReturn());
    }

    [Fact]
    public void The_menu_key_from_the_page_goes_back_through_Retro_Games_to_Home_then_Settings()
    {
        var nav = At("/games/box-art");
        nav.Apply(NavCommand.OpenSettings);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
    }

    [Fact]
    public void Without_Retro_Games_the_two_addresses_go_Home_and_with_it_they_open()
    {
        foreach (var path in new[] { "/games/settings", "/games/box-art" })
        {
            var gone = new LauncherNavigation(new Couchbox.Launcher.Pin.PinSession()) { GamesInstalledCheck = () => false };
            gone.SyncFromPath(path);
            Assert.Equal(LauncherScreen.Home, gone.Screen);
            Assert.True(gone.GamesPathBlocked);
            Assert.Equal("/", gone.Path);
            Assert.False(gone.NeedsPin);

            var here = new LauncherNavigation(new Couchbox.Launcher.Pin.PinSession()) { GamesInstalledCheck = () => true };
            here.SyncFromPath(path);
            Assert.NotEqual(LauncherScreen.Home, here.Screen);
            Assert.False(here.GamesPathBlocked);
        }
    }

    private sealed class KeepsBack : INavPage
    {
        public bool Keep { get; set; } = true;

        public int Seen { get; private set; }

        public bool Handle(NavCommand command)
        {
            if (command != NavCommand.Back)
            {
                return false;
            }

            Seen++;
            return Keep;
        }

        public bool HandleText(string key) => false;
    }

    private static (LauncherNavigation Nav, ControlsPageModel Model) Controls(bool gamesInstalled)
    {
        var dir = Path.Combine(Path.GetTempPath(), "cbx-ctl624-" + Guid.NewGuid().ToString("N"));
        var nav = new LauncherNavigation();
        nav.SyncFromPath("/settings/controls");
        var model = new ControlsPageModel(ControlsPageKind.Menu, new ControlsStore(new ControlsPaths { Directory = dir }), nav, gamesInstalled);
        nav.Page = model;
        return (nav, model);
    }

    [Fact]
    public void The_controls_menu_has_the_same_three_buttons_even_with_games()
    {
        Assert.Equal(["Mouse buttons", "Controller buttons", "Remote buttons"], Controls(false).Model.Rows.Select(r => r.Label));
        Assert.Equal(["Mouse buttons", "Controller buttons", "Remote buttons"], Controls(true).Model.Rows.Select(r => r.Label));
        var (nav, model) = Controls(true);
        for (var i = 0; i < 4; i++)
        {
            nav.Apply(NavCommand.Down);
        }

        Assert.Equal(2, model.Focus);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.ControlsRemote, nav.Screen);

        var (nav2, _) = Controls(true);
        nav2.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.ControlsMouse, nav2.Screen);
    }

    [Fact]
    public void A_saved_button_index_never_lands_past_the_last_button()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cbx-ctl624-" + Guid.NewGuid().ToString("N"));
        var nav = new LauncherNavigation { ControlsIndex = 5 };
        foreach (var games in new[] { false, true })
        {
            var model = new ControlsPageModel(ControlsPageKind.Menu, new ControlsStore(new ControlsPaths { Directory = dir }), nav, games);
            Assert.Equal(2, model.Focus);
        }
    }
}
