using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Couchbox.Apps.Emberhold;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Emberhold 0.2.0 (beta-only Store app, PCs only): its piece metadata, how it starts Emberhold.x86_64, and what its screen does.</summary>
public sealed class EmberholdTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-emberhold-");
    private readonly AppsPaths _apps;
    private readonly GamesPaths _games;
    private readonly string _piece;
    private readonly byte[] _program;
    private readonly List<string> _log = [];

    public EmberholdTests()
    {
        _apps = new AppsPaths { AppsDir = Path.Combine(_tmp.FullName, "apps") };
        _games = new GamesPaths
        {
            RunDir = Path.Combine(_tmp.FullName, "run/games"),
            RuntimeDir = Path.Combine(_tmp.FullName, "xdg"),
            GraphicsFile = Path.Combine(_tmp.FullName, "graphics"),
            LocalGamesDir = Path.Combine(_tmp.FullName, "local"),
            ConfigDir = Path.Combine(_tmp.FullName, "config"),
            ProcInputDevices = Path.Combine(_tmp.FullName, "proc-input-devices"),
        };
        Directory.CreateDirectory(_games.RuntimeDir!);
        File.WriteAllText(Path.Combine(_games.RuntimeDir!, "wayland-0"), string.Empty);
        // The Store makes the app's own folder when the app is installed.
        Directory.CreateDirectory(EmberholdEngine.AppDir(_apps));
        _piece = Path.Combine(_tmp.FullName, "pkgs", "emberhold", "0.2.0");
        Directory.CreateDirectory(_piece);
        _program = Elf(machine: 62);
        File.WriteAllBytes(Path.Combine(_piece, EmberholdEngine.BinaryName), _program);
        WriteManifest(_program);
    }

    public void Dispose() => _tmp.Delete(true);

    private static byte[] Elf(ushort machine, byte bits = 2, int size = 4096)
    {
        var bytes = new byte[size];
        bytes[0] = 0x7F;
        bytes[1] = (byte)'E';
        bytes[2] = (byte)'L';
        bytes[3] = (byte)'F';
        bytes[4] = bits;
        bytes[5] = 1;
        BitConverter.GetBytes(machine).CopyTo(bytes, 18);
        new Random(5).NextBytes(bytes.AsSpan(64));
        return bytes;
    }

    private void WriteManifest(byte[] program, string? sha = null) =>
        File.WriteAllText(Path.Combine(_piece, "app.json"), new JsonObject
        {
            ["id"] = "emberhold",
            ["files"] = new JsonArray(
                new JsonObject { ["name"] = "Couchbox.Apps.Emberhold.dll", ["sha256"] = new string('a', 64) },
                new JsonObject { ["name"] = EmberholdEngine.BinaryName, ["sha256"] = sha ?? Convert.ToHexString(SHA256.HashData(program)).ToLowerInvariant() }),
        }.ToJsonString());

    private static JsonObject Source() => JsonNode.Parse(File.ReadAllText(Path.Combine(Repo.Root(), "src/Couchbox.Apps.Emberhold/app.src.json")))!.AsObject();

    /// <summary>The game program a start command runs: the second argument of the start script.</summary>
    private static string Program(GameCommand command) => command.Args[1];

    private GameLaunchRequest Request(bool software = false) =>
        new(EmberholdEngine.Entry(_apps), _games, _apps, null, false, software, false, null, GameEnvironment.For(GameEnvironment.RuntimeDir(_games)), false, _log.Add);

    // ---- metadata ----

    [Fact]
    public void The_piece_is_emberhold_0_3_0_with_one_route_a_pinned_payload_and_no_emulators()
    {
        var src = Source();
        Assert.Equal("emberhold", src["id"]!.GetValue<string>());
        Assert.Equal("Emberhold", src["name"]!.GetValue<string>());
        Assert.Equal("0.2.0", src["version"]!.GetValue<string>());
        Assert.Equal(3, src["compat"]!.GetValue<int>());
        Assert.Equal("Couchbox.Apps.Emberhold.dll", src["assembly"]!.GetValue<string>());
        Assert.Equal(typeof(EmberholdApp).FullName, src["module"]!.GetValue<string>());
        Assert.Equal(["/emberhold"], src["routes"]!.AsArray().Select(r => r!.GetValue<string>()));
        Assert.Null(src["webRoutes"]);
        Assert.Null(src["emulators"]);
        var payload = src["payload"]!.AsObject();
        Assert.Equal(EmberholdEngine.BinaryName, payload["name"]!.GetValue<string>());
        Assert.Equal(80887616, payload["size"]!.GetValue<long>());
        Assert.Matches("^[0-9a-f]{64}$", payload["sha256"]!.GetValue<string>());
    }

    [Fact]
    public void The_code_and_the_piece_agree_on_the_id_and_the_module_registers_the_engine()
    {
        var module = new EmberholdApp();
        Assert.Equal(Source()["id"]!.GetValue<string>(), EmberholdApp.AppId);
        Assert.Equal("emberhold", module.Id);
        var services = new ServiceCollection();
        services.AddSingleton(_apps);
        module.ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        Assert.IsType<EmberholdEngine>(Assert.Single(provider.GetServices<IGameEngine>()));
    }

    [Fact]
    public void The_list_entry_is_beta_only_pc_only_and_needs_0_6_66_with_the_program_inside_the_size_limit()
    {
        var catalog = Catalog.Parse(File.ReadAllText(Path.Combine(Repo.Root(), "store", "catalog.json")));
        Assert.Null(catalog.Find("emberhold"));
        var app = catalog.BetaApps.Single(a => a.Id == "emberhold");
        Assert.True(app.IsPiece);
        Assert.Equal("Emberhold", app.Name);
        Assert.Equal(["x86_64"], app.Architectures);
        Assert.Equal("0.6.66", app.Package!.NeedsCouchbox);
        Assert.Equal("0.6.66", app.Package.TestedWith);
        Assert.Equal("0.2.0", app.Package.Version);
        Assert.Equal(3, app.Package.Compat);
        Assert.StartsWith("https://github.com/007darkmatter5/Couchbox/releases/download/emberhold-0.2.0/", app.Package.Url);
        Assert.InRange(app.Package.Size, 10_000_000, 64L * 1024 * 1024);
        Assert.NotNull(app.Tile);
        // Never offered when "Include beta apps" is off.
        Assert.DoesNotContain(catalog.WithBeta(false).Apps, a => a.Id == "emberhold");
        Assert.Contains(catalog.WithBeta(true).Apps, a => a.Id == "emberhold");
    }

    // ---- how it starts ----

    [Fact]
    public void Prepare_copies_the_program_makes_it_executable_and_starts_it_full_screen()
    {
        var command = new EmberholdEngine(_apps, _piece).Prepare(Request())!;
        // Through the start script (so Home saves the game), which starts the run copy full screen.
        var program = Path.Combine(EmberholdEngine.RunDir(_apps), "Emberhold.x86_64");
        Assert.Equal(EmberholdQuit.Shell, command.File);
        Assert.Equal([Path.Combine(EmberholdEngine.RunDir(_apps), EmberholdQuit.ScriptName), program, "--fullscreen"], command.Args);
        Assert.Equal(_program, File.ReadAllBytes(program));
        Assert.True(File.GetUnixFileMode(program).HasFlag(UnixFileMode.UserExecute | UnixFileMode.OtherExecute));
        // The piece's own file stays as it was (no execute bit is needed there).
        Assert.DoesNotContain(".part", string.Concat(Directory.GetFiles(EmberholdEngine.RunDir(_apps))));
        Assert.Contains("emberhold is starting", string.Join('\n', _log));
    }

    [Fact]
    public void Prepare_runs_on_cages_wayland_socket_with_saves_in_a_data_folder_that_goes_with_the_app_on_remove()
    {
        var env = new EmberholdEngine(_apps, _piece).Prepare(Request())!.Environment;
        var root = Path.Combine(EmberholdEngine.AppDir(_apps), "data");
        Assert.Equal("wayland-0", env["WAYLAND_DISPLAY"]);
        Assert.Equal(_games.RuntimeDir, env["XDG_RUNTIME_DIR"]);
        Assert.Equal(Path.Combine(root, "share"), env["XDG_DATA_HOME"]);
        Assert.Equal(Path.Combine(root, "config"), env["XDG_CONFIG_HOME"]);
        Assert.Equal(Path.Combine(root, "cache"), env["XDG_CACHE_HOME"]);
        Assert.Equal(Path.Combine(root, "home"), env["HOME"]);
        Assert.Equal("wayland", env["SDL_VIDEODRIVER"]);
        Assert.False(env.ContainsKey("DISPLAY"));
        Assert.False(env.ContainsKey("LIBGL_ALWAYS_SOFTWARE"));
        Assert.True(Directory.Exists(env["XDG_DATA_HOME"]));
        // Not the "keep" folder: the Store's Remove question says saved settings are deleted, so they must not outlive the app.
        Assert.NotEqual(AppsCore.KeepFolderName, Path.GetFileName(root));
        Assert.DoesNotContain("/" + AppsCore.KeepFolderName + "/", env["XDG_DATA_HOME"] + "/");
    }

    [Fact]
    public void Software_graphics_is_passed_on()
    {
        var env = new EmberholdEngine(_apps, _piece).Prepare(Request(software: true))!.Environment;
        Assert.Equal("1", env["LIBGL_ALWAYS_SOFTWARE"]);
    }

    [Fact]
    public void A_second_start_copies_nothing_and_a_new_piece_copies_again()
    {
        var engine = new EmberholdEngine(_apps, _piece);
        var target = Program(engine.Prepare(Request())!);
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(target, stamp);
        Assert.Equal(target, Program(engine.Prepare(Request())!));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(target));

        var newer = Elf(machine: 62, size: 8192);
        File.WriteAllBytes(Path.Combine(_piece, EmberholdEngine.BinaryName), newer);
        WriteManifest(newer);
        Assert.Equal(target, Program(engine.Prepare(Request())!));
        Assert.Equal(newer, File.ReadAllBytes(target));
    }

    [Fact]
    public void A_copy_that_lost_its_execute_bit_gets_it_back()
    {
        var engine = new EmberholdEngine(_apps, _piece);
        var target = Program(engine.Prepare(Request())!);
        File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        engine.Prepare(Request());
        Assert.True(File.GetUnixFileMode(target).HasFlag(UnixFileMode.UserExecute));
    }

    [Fact]
    public void A_program_that_does_not_match_its_listed_checksum_is_never_started_and_leaves_no_copy()
    {
        WriteManifest(_program, sha: new string('0', 64));
        Assert.Null(new EmberholdEngine(_apps, _piece).Prepare(Request()));
        Assert.False(File.Exists(Path.Combine(EmberholdEngine.RunDir(_apps), EmberholdEngine.BinaryName)));
        Assert.Contains("could not be made ready", string.Join('\n', _log));
    }

    [Fact]
    public void A_missing_program_a_missing_piece_or_a_program_for_another_machine_is_a_clean_no()
    {
        Assert.Null(new EmberholdEngine(_apps, null).Prepare(Request()));
        File.Delete(Path.Combine(_piece, EmberholdEngine.BinaryName));
        Assert.Null(new EmberholdEngine(_apps, _piece).Prepare(Request()));
        File.WriteAllBytes(Path.Combine(_piece, EmberholdEngine.BinaryName), Elf(machine: 183));
        Assert.Contains("not a 64-bit program", EmberholdEngine.Problem(Path.Combine(_piece, EmberholdEngine.BinaryName)));
        Assert.Null(new EmberholdEngine(_apps, _piece).Prepare(Request()));
        File.WriteAllBytes(Path.Combine(_piece, EmberholdEngine.BinaryName), Elf(machine: 62, bits: 1));
        Assert.NotNull(EmberholdEngine.Problem(Path.Combine(_piece, EmberholdEngine.BinaryName)));
        File.WriteAllText(Path.Combine(_piece, EmberholdEngine.BinaryName), "#!/bin/sh\n" + new string('x', 100));
        Assert.Equal("not a Linux program", EmberholdEngine.Problem(Path.Combine(_piece, EmberholdEngine.BinaryName)));
        Assert.Equal("the program is missing", EmberholdEngine.Problem(Path.Combine(_piece, "nope")));
    }

    [Fact]
    public void The_engine_handles_only_emberhold_and_is_not_a_games_page_system()
    {
        var engine = new EmberholdEngine(_apps, _piece);
        Assert.True(engine.Handles(EmberholdEngine.Entry(_apps)));
        Assert.False(engine.Handles(new GameEntry("X", "nes", "NES", "core", "/x.nes")));
        Assert.False(engine.SupportsLoadingCard);
        Assert.Equal("emberhold", engine.Id);
        Assert.False(engine.IsInstalled(new GameSystem("emberhold", "Emberhold", [], "core")));
        Assert.Equal(EmberholdEngine.AppDir(_apps), EmberholdEngine.Entry(_apps).Folder);
    }

    [Fact]
    public void Prepare_writes_the_start_script_and_the_quit_helper_into_the_run_folder_and_they_go_with_the_app()
    {
        new EmberholdEngine(_apps, _piece).Prepare(Request());
        var run = EmberholdEngine.RunDir(_apps);
        Assert.Equal(EmberholdQuit.StartScript, File.ReadAllText(Path.Combine(run, EmberholdQuit.ScriptName)));
        Assert.Equal(EmberholdQuit.QuitHelper, File.ReadAllText(Path.Combine(run, EmberholdQuit.HelperName)));
        Assert.StartsWith(EmberholdEngine.AppDir(_apps), run);
        Assert.DoesNotContain(".part", string.Concat(Directory.GetFiles(run)));
        // It presses the game's own keys on a virtual keyboard (not a pad: a second pad confuses the Home screen's gamepad list): Esc, Up, Enter.
        Assert.Matches("(?s)tap\\(fd, KEY_ESC.*tap\\(fd, KEY_UP.*tap\\(fd, KEY_ENTER", EmberholdQuit.QuitHelper);
        Assert.DoesNotContain("Microsoft X-Box", EmberholdQuit.QuitHelper);
        Assert.DoesNotContain("ABS_", EmberholdQuit.QuitHelper);
    }

    private static (int Exit, string Output) Bash(string script, params string[] args)
    {
        var info = new System.Diagnostics.ProcessStartInfo(EmberholdQuit.Shell) { RedirectStandardOutput = true, UseShellExecute = false };
        info.ArgumentList.Add(script);
        foreach (var a in args)
        {
            info.ArgumentList.Add(a);
        }

        using var process = System.Diagnostics.Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    [Fact]
    public void The_start_script_passes_the_games_arguments_and_exit_code_through()
    {
        var script = EmberholdQuit.Write(Path.Combine(_tmp.FullName, "s1"));
        var fake = Path.Combine(_tmp.FullName, "fake-game.sh");
        File.WriteAllText(fake, "#!/bin/bash\necho \"args: $*\"\nexit 3\n");
        File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var (exit, output) = Bash(script, fake, "--fullscreen");
        Assert.Equal(3, exit);
        Assert.Equal("args: --fullscreen", output.Trim());
    }

    [Fact]
    public async Task On_TERM_the_game_ignores_it_and_the_script_stops_it_at_once_when_the_helper_cannot_run()
    {
        // No python3 helper next to the script (a box without it): the old behaviour, the game ends right away. Here the game
        // would run for a minute, and ignoring TERM is what the script arranges.
        var run = Path.Combine(_tmp.FullName, "s2");
        var script = EmberholdQuit.Write(run);
        File.Delete(Path.Combine(run, EmberholdQuit.HelperName));
        var fake = Path.Combine(_tmp.FullName, "slow-game.sh");
        File.WriteAllText(fake, "#!/bin/bash\ngrep SigIgn /proc/$$/status > \"$1\"\nexec sleep 60\n");
        File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var marker = Path.Combine(_tmp.FullName, "sigign.txt");
        var info = new System.Diagnostics.ProcessStartInfo(EmberholdQuit.Shell) { UseShellExecute = false };
        info.ArgumentList.Add(script);
        info.ArgumentList.Add(fake);
        info.ArgumentList.Add(marker);
        info.Environment["HOME"] = Path.Combine(_tmp.FullName, "home");
        Directory.CreateDirectory(info.Environment["HOME"]!);
        using var process = System.Diagnostics.Process.Start(info)!;
        await Until(() => File.Exists(marker) && new FileInfo(marker).Length > 0);
        // SIGTERM is signal 15: bit 14 of the SigIgn mask is set in the game.
        var mask = Convert.ToUInt64(File.ReadAllText(marker).Split(':')[1].Trim(), 16);
        Assert.NotEqual(0UL, mask & (1UL << 14));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(0, kill(process.Id, 15));
        Assert.True(process.WaitForExit(8000), "the script did not end after TERM");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(6), "took " + watch.Elapsed);
        Assert.Contains("TERM", File.ReadAllText(Path.Combine(_tmp.FullName, "quit.log")));
    }

    [Fact]
    public async Task On_TERM_a_game_that_leaves_on_its_own_after_the_helper_acted_ends_the_script_with_the_games_exit_status()
    {
        // A stand-in helper (the real one needs /dev/uinput) that "presses the quit button": it tells the fake game to leave with status 0.
        var run = Path.Combine(_tmp.FullName, "s3");
        var script = EmberholdQuit.Write(run);
        File.WriteAllText(Path.Combine(run, EmberholdQuit.HelperName), "import os, signal, time\ntime.sleep(0.3)\nos.kill(int(__import__('sys').argv[1]), signal.SIGUSR1)\n");
        var fake = Path.Combine(_tmp.FullName, "polite-game.sh");
        File.WriteAllText(fake, "#!/bin/bash\ntrap 'exit 0' USR1\necho up > \"$1\"\nwhile true; do sleep 0.1; done\n");
        File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var marker = Path.Combine(_tmp.FullName, "up.txt");
        var info = new System.Diagnostics.ProcessStartInfo(EmberholdQuit.Shell) { UseShellExecute = false };
        info.ArgumentList.Add(script);
        info.ArgumentList.Add(fake);
        info.ArgumentList.Add(marker);
        info.Environment["HOME"] = Path.Combine(_tmp.FullName, "home3");
        Directory.CreateDirectory(info.Environment["HOME"]!);
        using var process = System.Diagnostics.Process.Start(info)!;
        await Until(() => File.Exists(marker));
        await Task.Delay(300);
        Assert.Equal(0, kill(process.Id, 15));
        Assert.True(process.WaitForExit(8000), "the script did not end after TERM");
        Assert.Equal(0, process.ExitCode);
        Assert.Contains("the game has ended", File.ReadAllText(Path.Combine(_tmp.FullName, "quit.log")));
    }

    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int signal);

    // ---- the screen ----

    private GamePlayer Player(FakeGameRunner runner, FakeInput input, GameClock time) =>
        new(runner, input, _games, _apps, time, _log.Add, TimeSpan.FromHours(1), fileExists: _ => true,
            sound: new Couchbox.Launcher.Diagnostics.SoundPaths { SoundDir = Path.Combine(_tmp.FullName, "sound") },
            engines: () => [new EmberholdEngine(_apps, _piece)]);

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done(), "timed out");
    }

    [Fact]
    public async Task Opening_the_tile_starts_emberhold_then_shows_Playing_and_goes_Home_when_it_quits_with_exit_0()
    {
        var runner = new FakeGameRunner();
        using var player = Player(runner, new FakeInput(), new GameClock());
        using var page = new EmberholdPageModel(player, _apps);
        var left = 0;
        page.LeaveRequested += () => left++;
        var start = page.StartAsync();
        Assert.Equal(EmberholdState.Opening, page.State);
        Assert.Equal(EmberholdPageModel.OpeningText, page.CardText);
        await start;
        Assert.Equal(EmberholdState.Playing, page.State);
        Assert.Equal(EmberholdPageModel.PlayingText, page.CardText);
        var started = Assert.Single(runner.Started);
        Assert.Equal(EmberholdQuit.Shell, started.File);
        Assert.EndsWith("/run/emberhold-start.sh", started.Args[0]);
        Assert.EndsWith("/run/Emberhold.x86_64", started.Args[1]);
        Assert.Equal("--fullscreen", started.Args[2]);
        Assert.Equal(0, left);

        runner.Last!.Exit(0); // Quit in the pause panel: get_tree().quit()
        await Until(() => left == 1);
        Assert.Equal(EmberholdState.Done, page.State);
        Assert.False(player.IsPlaying);
        Assert.False(player.DidNotStart);
        Assert.Contains("the game ended, exit=0", string.Join('\n', _log));
    }

    [Fact]
    public async Task Opening_twice_starts_one_game()
    {
        var runner = new FakeGameRunner();
        using var player = Player(runner, new FakeInput(), new GameClock());
        using var page = new EmberholdPageModel(player, _apps);
        await page.StartAsync();
        await page.StartAsync();
        Assert.Single(runner.Started);
    }

    [Fact]
    public async Task When_it_cannot_start_the_screen_says_so_and_Back_to_Home_works_never_a_blank_screen()
    {
        File.Delete(Path.Combine(_piece, EmberholdEngine.BinaryName));
        var runner = new FakeGameRunner();
        using var player = Player(runner, new FakeInput(), new GameClock());
        using var page = new EmberholdPageModel(player, _apps);
        var left = 0;
        page.LeaveRequested += () => left++;
        await page.StartAsync();
        Assert.Equal(EmberholdState.Failed, page.State);
        Assert.True(page.ShowBack);
        Assert.Equal(EmberholdPageModel.DidNotStartText, page.Problem);
        Assert.Empty(runner.Started);
        Assert.False(player.IsPlaying);
        Assert.True(page.Handle(NavCommand.Down));
        Assert.Equal(0, left);
        Assert.True(page.Handle(NavCommand.Select));
        Assert.Equal(1, left);
        // Back and Home are the launcher's.
        Assert.False(page.Handle(NavCommand.Back));
        Assert.False(page.Handle(NavCommand.Home));
    }

    [Fact]
    public async Task Without_cages_wayland_socket_it_fails_cleanly()
    {
        File.Delete(Path.Combine(_games.RuntimeDir!, "wayland-0"));
        using var player = Player(new FakeGameRunner(), new FakeInput(), new GameClock());
        using var page = new EmberholdPageModel(player, _apps);
        await page.StartAsync();
        Assert.Equal(EmberholdState.Failed, page.State);
        Assert.Equal(EmberholdPageModel.DidNotStartText, page.Problem);
    }

    [Fact]
    public async Task A_start_that_dies_at_once_with_an_error_shows_the_failure_line_instead_of_a_hang()
    {
        var runner = new FakeGameRunner();
        var time = new GameClock();
        using var player = Player(runner, new FakeInput(), time);
        using var page = new EmberholdPageModel(player, _apps);
        var left = 0;
        page.LeaveRequested += () => left++;
        await page.StartAsync();
        runner.Last!.Exit(1);
        await Until(() => page.State == EmberholdState.Failed);
        Assert.Equal(EmberholdPageModel.DidNotStartText, page.Problem);
        Assert.Equal(0, left);
        Assert.False(player.DidNotStart); // the screen took it, so Home does not repeat it
    }

    [Fact]
    public async Task While_another_game_runs_it_says_so_and_does_not_start_a_second()
    {
        var runner = new FakeGameRunner();
        using var player = Player(runner, new FakeInput(), new GameClock());
        using var first = new EmberholdPageModel(player, _apps);
        await first.StartAsync();
        using var second = new EmberholdPageModel(player, _apps);
        await second.StartAsync();
        Assert.Equal(EmberholdState.Failed, second.State);
        Assert.Equal(EmberholdPageModel.BusyText, second.Problem);
        Assert.Single(runner.Started);
    }

    [Fact]
    public async Task Leaving_the_page_while_it_is_still_starting_does_not_leave_the_game_up_behind_Couchbox()
    {
        var runner = new FakeGameRunner();
        using var player = Player(runner, new FakeInput(), new GameClock());
        var page = new EmberholdPageModel(player, _apps);
        var start = page.StartAsync();
        page.Dispose();
        await start;
        Assert.Empty(runner.Started);
        Assert.False(player.IsPlaying);
    }

    [Fact]
    public void The_failure_line_is_plain_and_the_button_says_Back_to_Home()
    {
        Assert.Equal("Back to Home", EmberholdPageModel.BackButtonLabel);
        Assert.DoesNotContain("Retro Games", EmberholdPageModel.PlayingText + EmberholdPageModel.ClosingText + EmberholdPageModel.OpeningText);
        Assert.True(EmberholdPageModel.DidNotStartText.Length < 160);
    }
}
