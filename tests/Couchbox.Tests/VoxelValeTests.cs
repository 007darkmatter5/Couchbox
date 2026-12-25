using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Couchbox.Apps.VoxelVale;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Couchbox.Tests;

/// <summary>VoxelVale 0.2.0 (beta-only Store app, PCs only): its piece metadata, how it starts VoxelVale.x86_64, and what its screen does.</summary>
public sealed class VoxelValeTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-voxelvale-");
    private readonly AppsPaths _apps;
    private readonly GamesPaths _games;
    private readonly string _piece;
    private readonly byte[] _program;
    private readonly List<string> _log = [];

    public VoxelValeTests()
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
        Directory.CreateDirectory(VoxelValeEngine.AppDir(_apps));
        _piece = Path.Combine(_tmp.FullName, "pkgs", "voxelvale", "0.2.0");
        Directory.CreateDirectory(_piece);
        _program = Elf(machine: 62);
        File.WriteAllBytes(Path.Combine(_piece, VoxelValeEngine.BinaryName), _program);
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
            ["id"] = "voxelvale",
            ["files"] = new JsonArray(
                new JsonObject { ["name"] = "Couchbox.Apps.VoxelVale.dll", ["sha256"] = new string('a', 64) },
                new JsonObject { ["name"] = VoxelValeEngine.BinaryName, ["sha256"] = sha ?? Convert.ToHexString(SHA256.HashData(program)).ToLowerInvariant() }),
        }.ToJsonString());

    private static JsonObject Source() => JsonNode.Parse(File.ReadAllText(Path.Combine(Repo.Root(), "src/Couchbox.Apps.VoxelVale/app.src.json")))!.AsObject();

    private GameLaunchRequest Request(bool software = false) =>
        new(VoxelValeEngine.Entry(_apps), _games, _apps, null, false, software, false, null, GameEnvironment.For(GameEnvironment.RuntimeDir(_games)), false, _log.Add);

    // ---- metadata ----

    [Fact]
    public void The_piece_is_voxelvale_0_2_0_with_one_route_a_pinned_payload_and_no_emulators()
    {
        var src = Source();
        Assert.Equal("voxelvale", src["id"]!.GetValue<string>());
        Assert.Equal("VoxelVale", src["name"]!.GetValue<string>());
        Assert.Equal("0.2.0", src["version"]!.GetValue<string>());
        Assert.Equal(3, src["compat"]!.GetValue<int>());
        Assert.Equal("Couchbox.Apps.VoxelVale.dll", src["assembly"]!.GetValue<string>());
        Assert.Equal(typeof(VoxelValeApp).FullName, src["module"]!.GetValue<string>());
        Assert.Equal(["/voxelvale"], src["routes"]!.AsArray().Select(r => r!.GetValue<string>()));
        Assert.Null(src["webRoutes"]);
        Assert.Null(src["emulators"]);
        var payload = src["payload"]!.AsObject();
        Assert.Equal(VoxelValeEngine.BinaryName, payload["name"]!.GetValue<string>());
        Assert.Equal(76060584, payload["size"]!.GetValue<long>());
        Assert.Matches("^[0-9a-f]{64}$", payload["sha256"]!.GetValue<string>());
    }

    [Fact]
    public void The_code_and_the_piece_agree_on_the_id_and_the_module_registers_the_engine()
    {
        var module = new VoxelValeApp();
        Assert.Equal(Source()["id"]!.GetValue<string>(), VoxelValeApp.AppId);
        Assert.Equal("voxelvale", module.Id);
        var services = new ServiceCollection();
        services.AddSingleton(_apps);
        module.ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        Assert.IsType<VoxelValeEngine>(Assert.Single(provider.GetServices<IGameEngine>()));
    }

    [Fact]
    public void The_list_entry_is_beta_only_pc_only_and_needs_0_6_66_with_the_program_inside_the_size_limit()
    {
        var catalog = Catalog.Parse(File.ReadAllText(Path.Combine(Repo.Root(), "store", "catalog.json")));
        Assert.Null(catalog.Find("voxelvale"));
        var app = catalog.BetaApps.Single(a => a.Id == "voxelvale");
        Assert.True(app.IsPiece);
        Assert.Equal("VoxelVale", app.Name);
        Assert.Equal(["x86_64"], app.Architectures);
        Assert.Equal("0.6.66", app.Package!.NeedsCouchbox);
        Assert.Equal("0.6.66", app.Package.TestedWith);
        Assert.Equal("0.2.0", app.Package.Version);
        Assert.Equal(3, app.Package.Compat);
        Assert.StartsWith("https://github.com/007darkmatter5/Couchbox/releases/download/voxelvale-0.2.0/", app.Package.Url);
        Assert.InRange(app.Package.Size, 10_000_000, 64L * 1024 * 1024);
        Assert.NotNull(app.Tile);
        // Never offered when "Include beta apps" is off.
        Assert.DoesNotContain(catalog.WithBeta(false).Apps, a => a.Id == "voxelvale");
        Assert.Contains(catalog.WithBeta(true).Apps, a => a.Id == "voxelvale");
    }

    // ---- how it starts ----

    [Fact]
    public void Prepare_copies_the_program_makes_it_executable_and_starts_it_full_screen()
    {
        var command = new VoxelValeEngine(_apps, _piece).Prepare(Request())!;
        Assert.Equal(Path.Combine(VoxelValeEngine.RunDir(_apps), "VoxelVale.x86_64"), command.File);
        Assert.Equal(["--fullscreen"], command.Args);
        Assert.Equal(_program, File.ReadAllBytes(command.File));
        Assert.True(File.GetUnixFileMode(command.File).HasFlag(UnixFileMode.UserExecute | UnixFileMode.OtherExecute));
        // The piece's own file stays as it was (no execute bit is needed there).
        Assert.DoesNotContain(".part", string.Concat(Directory.GetFiles(VoxelValeEngine.RunDir(_apps))));
        Assert.Contains("voxelvale is starting", string.Join('\n', _log));
    }

    [Fact]
    public void Prepare_runs_on_cages_wayland_socket_with_saves_in_a_data_folder_that_goes_with_the_app_on_remove()
    {
        var env = new VoxelValeEngine(_apps, _piece).Prepare(Request())!.Environment;
        var root = Path.Combine(VoxelValeEngine.AppDir(_apps), "data");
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
        var env = new VoxelValeEngine(_apps, _piece).Prepare(Request(software: true))!.Environment;
        Assert.Equal("1", env["LIBGL_ALWAYS_SOFTWARE"]);
    }

    [Fact]
    public void A_second_start_copies_nothing_and_a_new_piece_copies_again()
    {
        var engine = new VoxelValeEngine(_apps, _piece);
        var target = engine.Prepare(Request())!.File;
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(target, stamp);
        Assert.Equal(target, engine.Prepare(Request())!.File);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(target));

        var newer = Elf(machine: 62, size: 8192);
        File.WriteAllBytes(Path.Combine(_piece, VoxelValeEngine.BinaryName), newer);
        WriteManifest(newer);
        Assert.Equal(target, engine.Prepare(Request())!.File);
        Assert.Equal(newer, File.ReadAllBytes(target));
    }

    [Fact]
    public void A_copy_that_lost_its_execute_bit_gets_it_back()
    {
        var engine = new VoxelValeEngine(_apps, _piece);
        var target = engine.Prepare(Request())!.File;
        File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        engine.Prepare(Request());
        Assert.True(File.GetUnixFileMode(target).HasFlag(UnixFileMode.UserExecute));
    }

    [Fact]
    public void A_program_that_does_not_match_its_listed_checksum_is_never_started_and_leaves_no_copy()
    {
        WriteManifest(_program, sha: new string('0', 64));
        Assert.Null(new VoxelValeEngine(_apps, _piece).Prepare(Request()));
        Assert.False(File.Exists(Path.Combine(VoxelValeEngine.RunDir(_apps), VoxelValeEngine.BinaryName)));
        Assert.Contains("could not be made ready", string.Join('\n', _log));
    }

    [Fact]
    public void A_missing_program_a_missing_piece_or_a_program_for_another_machine_is_a_clean_no()
    {
        Assert.Null(new VoxelValeEngine(_apps, null).Prepare(Request()));
        File.Delete(Path.Combine(_piece, VoxelValeEngine.BinaryName));
        Assert.Null(new VoxelValeEngine(_apps, _piece).Prepare(Request()));
        File.WriteAllBytes(Path.Combine(_piece, VoxelValeEngine.BinaryName), Elf(machine: 183));
        Assert.Contains("not a 64-bit program", VoxelValeEngine.Problem(Path.Combine(_piece, VoxelValeEngine.BinaryName)));
        Assert.Null(new VoxelValeEngine(_apps, _piece).Prepare(Request()));
        File.WriteAllBytes(Path.Combine(_piece, VoxelValeEngine.BinaryName), Elf(machine: 62, bits: 1));
        Assert.NotNull(VoxelValeEngine.Problem(Path.Combine(_piece, VoxelValeEngine.BinaryName)));
        File.WriteAllText(Path.Combine(_piece, VoxelValeEngine.BinaryName), "#!/bin/sh\n" + new string('x', 100));
        Assert.Equal("not a Linux program", VoxelValeEngine.Problem(Path.Combine(_piece, VoxelValeEngine.BinaryName)));
        Assert.Equal("the program is missing", VoxelValeEngine.Problem(Path.Combine(_piece, "nope")));
    }

    [Fact]
    public void The_engine_handles_only_voxelvale_and_is_not_a_games_page_system()
    {
        var engine = new VoxelValeEngine(_apps, _piece);
        Assert.True(engine.Handles(VoxelValeEngine.Entry(_apps)));
        Assert.False(engine.Handles(new GameEntry("X", "nes", "NES", "core", "/x.nes")));
        Assert.False(engine.SupportsLoadingCard);
        Assert.Equal("voxelvale", engine.Id);
        Assert.False(engine.IsInstalled(new GameSystem("voxelvale", "VoxelVale", [], "core")));
        Assert.Equal(VoxelValeEngine.AppDir(_apps), VoxelValeEngine.Entry(_apps).Folder);
    }

    // ---- the screen ----

    private GamePlayer Player(FakeGameRunner runner, FakeInput input, GameClock time) =>
        new(runner, input, _games, _apps, time, _log.Add, TimeSpan.FromHours(1), fileExists: _ => true,
            sound: new Couchbox.Launcher.Diagnostics.SoundPaths { SoundDir = Path.Combine(_tmp.FullName, "sound") },
            engines: () => [new VoxelValeEngine(_apps, _piece)]);

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done(), "timed out");
    }

    [Fact]
    public async Task Opening_the_tile_starts_voxelvale_then_shows_Playing_and_goes_Home_when_it_quits_with_exit_0()
    {
        var runner = new FakeGameRunner();
        using var player = Player(runner, new FakeInput(), new GameClock());
        using var page = new VoxelValePageModel(player, _apps);
        var left = 0;
        page.LeaveRequested += () => left++;
        var start = page.StartAsync();
        Assert.Equal(VoxelValeState.Opening, page.State);
        Assert.Equal(VoxelValePageModel.OpeningText, page.CardText);
        await start;
        Assert.Equal(VoxelValeState.Playing, page.State);
        Assert.Equal(VoxelValePageModel.PlayingText, page.CardText);
        var started = Assert.Single(runner.Started);
        Assert.EndsWith("/run/VoxelVale.x86_64", started.File);
        Assert.Equal(["--fullscreen"], started.Args);
        Assert.Equal(0, left);

        runner.Last!.Exit(0); // Quit in the pause panel: get_tree().quit()
        await Until(() => left == 1);
        Assert.Equal(VoxelValeState.Done, page.State);
        Assert.False(player.IsPlaying);
        Assert.False(player.DidNotStart);
        Assert.Contains("the game ended, exit=0", string.Join('\n', _log));
    }

    [Fact]
    public async Task Opening_twice_starts_one_game()
    {
        var runner = new FakeGameRunner();
        using var player = Player(runner, new FakeInput(), new GameClock());
        using var page = new VoxelValePageModel(player, _apps);
        await page.StartAsync();
        await page.StartAsync();
        Assert.Single(runner.Started);
    }

    [Fact]
    public async Task When_it_cannot_start_the_screen_says_so_and_Back_to_Home_works_never_a_blank_screen()
    {
        File.Delete(Path.Combine(_piece, VoxelValeEngine.BinaryName));
        var runner = new FakeGameRunner();
        using var player = Player(runner, new FakeInput(), new GameClock());
        using var page = new VoxelValePageModel(player, _apps);
        var left = 0;
        page.LeaveRequested += () => left++;
        await page.StartAsync();
        Assert.Equal(VoxelValeState.Failed, page.State);
        Assert.True(page.ShowBack);
        Assert.Equal(VoxelValePageModel.DidNotStartText, page.Problem);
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
        using var page = new VoxelValePageModel(player, _apps);
        await page.StartAsync();
        Assert.Equal(VoxelValeState.Failed, page.State);
        Assert.Equal(VoxelValePageModel.DidNotStartText, page.Problem);
    }

    [Fact]
    public async Task A_start_that_dies_at_once_with_an_error_shows_the_failure_line_instead_of_a_hang()
    {
        var runner = new FakeGameRunner();
        var time = new GameClock();
        using var player = Player(runner, new FakeInput(), time);
        using var page = new VoxelValePageModel(player, _apps);
        var left = 0;
        page.LeaveRequested += () => left++;
        await page.StartAsync();
        runner.Last!.Exit(1);
        await Until(() => page.State == VoxelValeState.Failed);
        Assert.Equal(VoxelValePageModel.DidNotStartText, page.Problem);
        Assert.Equal(0, left);
        Assert.False(player.DidNotStart); // the screen took it, so Home does not repeat it
    }

    [Fact]
    public async Task While_another_game_runs_it_says_so_and_does_not_start_a_second()
    {
        var runner = new FakeGameRunner();
        using var player = Player(runner, new FakeInput(), new GameClock());
        using var first = new VoxelValePageModel(player, _apps);
        await first.StartAsync();
        using var second = new VoxelValePageModel(player, _apps);
        await second.StartAsync();
        Assert.Equal(VoxelValeState.Failed, second.State);
        Assert.Equal(VoxelValePageModel.BusyText, second.Problem);
        Assert.Single(runner.Started);
    }

    [Fact]
    public async Task Leaving_the_page_while_it_is_still_starting_does_not_leave_the_game_up_behind_Couchbox()
    {
        var runner = new FakeGameRunner();
        using var player = Player(runner, new FakeInput(), new GameClock());
        var page = new VoxelValePageModel(player, _apps);
        var start = page.StartAsync();
        page.Dispose();
        await start;
        Assert.Empty(runner.Started);
        Assert.False(player.IsPlaying);
    }

    [Fact]
    public void The_failure_line_is_plain_and_the_button_says_Back_to_Home()
    {
        Assert.Equal("Back to Home", VoxelValePageModel.BackButtonLabel);
        Assert.DoesNotContain("Retro Games", VoxelValePageModel.PlayingText + VoxelValePageModel.ClosingText + VoxelValePageModel.OpeningText);
        Assert.True(VoxelValePageModel.DidNotStartText.Length < 160);
    }
}
