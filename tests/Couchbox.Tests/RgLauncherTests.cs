using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Hardware;
using Couchbox.Launcher.Network;
using Couchbox.Launcher.Updates;
using Xunit;

namespace Couchbox.Tests;

/// <summary>A pack the way a later Retro Games update adds a system: its own file type, its own runner and one controller picture. Found by <c>GameSystemPacks.Discover</c>.</summary>
public sealed class FakeSystemPack : IGameSystemPack
{
    public const string RunnerFile = "/opt/test-emulator/run";

    public string Id => "faketest";

    public IReadOnlyList<GameSystem> Systems { get; } = [new("fake", "Test System", [".tst"], string.Empty, Engine: "faketest")];

    public IReadOnlyList<SystemPad> Pads { get; } =
    [
        new("fake", "Test System", "0 0 100 100", "img/pads/fake.svg", string.Empty,
            [new SystemButton("go", "Go", 0, "bottom", 50, 50, false, string.Empty, string.Empty, null)]),
    ];

    public string NeedsJson => "{\"systems\":{\"fake\":{\"needsVulkan\":false,\"works\":{\"minScore\":100},\"cautioned\":{\"minScore\":50}}}}";

    public IGameEngine CreateEngine(PackContext context) => new FakeEngine(context.Apps);
}

public sealed class FakeEngine(AppsPaths apps) : IGameEngine
{
    public string Id => "faketest";

    public bool SupportsLoadingCard => false;

    public bool Handles(GameEntry game) => game.Engine == Id;

    public bool IsInstalled(GameSystem system) => system.Engine == Id && Directory.Exists(apps.EmulatorDir("fake-emulator"));

    public GameCommand? Prepare(GameLaunchRequest request)
    {
        // The configuration is written before the program starts.
        Directory.CreateDirectory(request.Games.RunDir);
        File.WriteAllText(Path.Combine(request.Games.RunDir, "fake.cfg"), "fullscreen=1\n");
        return new GameCommand(Path.Combine(apps.EmulatorDir("fake-emulator"), "run"), ["--fullscreen", request.Game.Path], request.Environment);
    }
}

internal sealed class EmptyServices : IServiceProvider
{
    public object? GetService(Type serviceType) => null;
}

public class GameEngineSeamTests : PlayerTestBase
{
    private GamePlayer Both(out RetroArchEngine retro, Func<IReadOnlyList<IGameEngine>>? engines = null)
    {
        retro = new RetroArchEngine(Apps);
        var list = engines ?? (() => [new RetroArchEngine(Apps), new FakeEngine(Apps)]);
        return new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true, leave: new LeaveGameStore(Games), engines: list);
    }

    private GameEntry Fake()
    {
        var file = Path.Combine(Tmp.FullName, "roms", "Demo.tst");
        File.WriteAllText(file, "rom");
        return new GameEntry("Demo", "fake", "Test System", string.Empty, file, Engine: "faketest");
    }

    [Fact]
    public async Task A_system_with_its_own_engine_starts_through_that_engine_and_not_through_RetroArch()
    {
        Directory.CreateDirectory(Apps.EmulatorDir("fake-emulator"));
        using var player = Both(out _);
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Fake()));
        var (file, args, _) = Assert.Single(Runner.Started);
        Assert.Equal(Path.Combine(Apps.EmulatorDir("fake-emulator"), "run"), file);
        Assert.Equal(["--fullscreen", Fake().Path], args);
        Assert.DoesNotContain(Runner.Started, s => s.Args.Contains("org.libretro.RetroArch"));
        // Its configuration was written before it started, and no RetroArch settings were.
        Assert.Equal("fullscreen=1\n", File.ReadAllText(Path.Combine(Games.RunDir, "fake.cfg")));
        Assert.False(File.Exists(Games.ConfigFile));
        // The shared session still watches the leave-game combination and Guide/Home for it.
        Assert.True(Input.Watching);
        Assert.True(player.IgnoreInput);
    }

    [Fact]
    public async Task Leaving_ends_the_engines_program_and_returns_to_the_launcher()
    {
        Directory.CreateDirectory(Apps.EmulatorDir("fake-emulator"));
        using var player = Both(out _);
        await player.LaunchAsync(Fake());
        Input.Press();
        await Until(() => !player.IsPlaying);
        Assert.True(Runner.Last!.Terminated);
        Assert.False(Input.Watching);
    }

    [Fact]
    public async Task A_game_of_a_system_nobody_has_an_engine_for_does_not_start()
    {
        using var player = Both(out _, () => [new RetroArchEngine(Apps)]);
        var entry = Fake() with { Engine = "gone" };
        Assert.Equal(LaunchOutcome.Unavailable, await player.LaunchAsync(entry));
        Assert.False(player.IsPlaying);
        Assert.Empty(Runner.Started);
    }

    [Fact]
    public async Task An_engine_that_cannot_write_its_settings_stops_the_start_and_frees_the_session()
    {
        Directory.CreateDirectory(Apps.EmulatorDir("fake-emulator"));
        // The run folder is a file: the engine throws IOException, the game does not start and nothing stays claimed.
        Directory.CreateDirectory(Path.GetDirectoryName(Games.RunDir)!);
        File.WriteAllText(Games.RunDir, "in the way");
        using var player = Both(out _);
        Assert.Equal(LaunchOutcome.Unavailable, await player.LaunchAsync(Fake()));
        Assert.False(player.IsPlaying);
        File.Delete(Games.RunDir);
    }

    [Fact]
    public async Task RetroArch_games_still_start_exactly_as_before_through_the_RetroArch_engine()
    {
        using var player = Both(out _);
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        var (file, args, _) = Assert.Single(Runner.Started);
        var (expectedFile, expectedArgs) = GameLaunch.Command(GamePlayer.FlatpakBinary, RetroArchLaunch.FlatpakArgs(Games, Apps, Rom, softwareGraphics: false), setprivPresent: true);
        Assert.Equal(expectedFile, file);
        Assert.Equal(expectedArgs, args);
        Assert.True(File.Exists(Games.ConfigFile));
    }

    [Fact]
    public async Task The_runner_that_stops_a_program_names_the_flatpak_to_kill_only_for_flatpak_engines()
    {
        // RetroArch's command asks for flatpak kill of RetroArch; a program of another engine asks for none.
        var retro = new RetroArchEngine(Apps);
        var request = new GameLaunchRequest(Rom, Games, Apps, null, false, false, false, null, new Dictionary<string, string>(), true, _ => { });
        Assert.Equal(GameApps.RetroArch, retro.Prepare(request)!.KillFlatpakApp);
        Directory.CreateDirectory(Apps.EmulatorDir("fake-emulator"));
        var fakeRequest = request with { Game = Fake() };
        Assert.Null(new FakeEngine(Apps).Prepare(fakeRequest)!.KillFlatpakApp);
    }
}

public class GameSystemPackTests : PlayerTestBase
{
    [Fact]
    public void The_built_in_pack_has_the_same_systems_extensions_and_cores_as_the_shipped_list()
    {
        var pack = new RetroArchPack();
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "store/catalog.json")));
        var games = doc.RootElement.GetProperty("apps").EnumerateArray().First(a => a.GetProperty("id").GetString() == "games");
        var shipped = games.GetProperty("systems").EnumerateArray().Select(s => (
            s.GetProperty("id").GetString()!, s.GetProperty("name").GetString()!,
            string.Join(",", s.GetProperty("extensions").EnumerateArray().Select(e => e.GetString())), s.GetProperty("core").GetString()!,
            s.TryGetProperty("fallbackCore", out var f) ? f.GetString() : null)).ToList();
        Assert.Equal(shipped, pack.Systems.Select(s => (s.Id, s.Name, string.Join(",", s.Extensions), s.Core, s.FallbackCore)).ToList());
        var arcade = games.GetProperty("arcade");
        Assert.Equal((arcade.GetProperty("id").GetString(), arcade.GetProperty("name").GetString(), arcade.GetProperty("core").GetString()), (pack.Arcade!.Id, pack.Arcade.Name, pack.Arcade.Core));
        // Every core a system names is one the install fetches.
        var cores = games.GetProperty("cores").GetProperty("files").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToHashSet();
        Assert.All(pack.Systems.Append(pack.Arcade), s => Assert.Contains(s.Core, cores));
        Assert.All(pack.Systems.Where(s => s.FallbackCore is not null), s => Assert.Contains(s.FallbackCore, cores));
    }

    [Fact]
    public void The_systems_in_the_piece_are_NES_SNES_Nintendo_64_Arcade_and_GameCube_and_no_other_pack_adds_more()
    {
        Assert.Equal(["retroarch", "dolphin"], GameSystemPacks.Discover(typeof(RetroGamesApp).Assembly).Select(p => p.Id));
        var all = new RetroGamesSystems(GameSystemPacks.Discover(typeof(RetroGamesApp).Assembly));
        Assert.Equal(["nes", "snes", "n64", "gc"], all.Systems.Select(s => s.Id));
        Assert.Equal("arcade", all.Arcade!.Id);
        // NES, SNES, Nintendo 64 and Arcade have no engine of their own (RetroArch); GameCube is played by Dolphin.
        Assert.All(all.Systems.Where(s => s.Id != "gc").Append(all.Arcade), s => Assert.Null(s.Engine));
        Assert.Equal("dolphin", all.Systems.Single(s => s.Id == "gc").Engine);
    }

    [Fact]
    public void A_pack_class_added_to_the_piece_is_picked_up_with_its_systems_engine_pad_and_rows_and_nothing_else_lists_it()
    {
        var packs = GameSystemPacks.Discover(typeof(GameSystemPackTests).Assembly);
        Assert.Equal(["retroarch", "faketest"], packs.Select(p => p.Id));
        var systems = new RetroGamesSystems(packs);
        Assert.Equal(["nes", "snes", "n64", "fake"], systems.Systems.Select(s => s.Id));
        // (GameCube is in the piece's own assembly, not in this test assembly's packs.)
        // Its hardware row is merged with the built-in ones by id.
        var merged = RetroGamesNeeds.Merge(packs.Select(p => p.NeedsJson))!;
        using var doc = JsonDocument.Parse(merged);
        Assert.Equal(new[] { "nes", "snes", "arcade", "n64", "fake" }.Order(), doc.RootElement.GetProperty("systems").EnumerateObject().Select(p => p.Name).Order());
        var needs = SystemNeeds.Load(HwFx.NeedsPath, [merged])!;
        Assert.Contains("fake", needs.Systems.Keys);
        Assert.Contains("nes", needs.Systems.Keys);
    }

    [Fact]
    public async Task The_library_lists_a_new_system_and_its_games_only_once_its_emulator_is_installed()
    {
        File.WriteAllText(Path.Combine(Apps.CoresDir, "parallel_n64_libretro.so"), "core");
        var packs = GameSystemPacks.Discover(typeof(GameSystemPackTests).Assembly);
        var systems = new RetroGamesSystems(packs);
        var engines = packs.Select(p => p.CreateEngine(new PackContext(new EmptyServices(), Games, Apps, new ControllerMapStore(Games)))).ToList();
        File.WriteAllText(Path.Combine(Tmp.FullName, "roms", "Demo.tst"), "x");
        Directory.CreateDirectory(Games.LocalGamesDir);
        File.WriteAllText(Path.Combine(Games.LocalGamesDir, "Demo.tst"), "x");
        File.WriteAllText(Path.Combine(Games.LocalGamesDir, "Mario.nes"), "x");
        GameLibrary Library() => new(new Couchbox.Launcher.Folders.MockFolderClient(), new Couchbox.Launcher.Folders.FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "none") }, Games,
            () => systems.Systems, log: _ => { }, arcade: () => systems.Arcade, apps: Apps, runnable: s => engines.Any(e => e.IsInstalled(s)));
        var before = Library();
        Assert.Equal(["nes", "snes", "n64"], before.Systems.Select(s => s.Id));
        Assert.DoesNotContain(before.ChipSystems, s => s.Id == "fake");
        var without = await before.ScanAsync();
        Assert.DoesNotContain(without.Games, g => g.SystemId == "fake");
        Directory.CreateDirectory(Apps.EmulatorDir("fake-emulator"));
        var after = Library();
        Assert.Contains(after.ChipSystems, s => s.Id == "fake");
        var found = await after.ScanAsync();
        var demo = Assert.Single(found.Games, g => g.SystemId == "fake");
        Assert.Equal("faketest", demo.Engine);
        Assert.Contains(found.Games, g => g.SystemId == "nes" && g.Engine is null);
    }

    [Fact]
    public void A_pack_gives_its_controller_picture_to_the_map_without_replacing_the_built_in_ones()
    {
        // Pure: the real registry is process-wide and other tests read it, so only the merge rule is tried here.
        var builtIn = ControllerPads.All;
        var once = ControllerPads.WithExtra(builtIn, [], new FakeSystemPack().Pads);
        var twice = ControllerPads.WithExtra(builtIn, once, new FakeSystemPack().Pads);
        Assert.Equal(["fake"], twice.Select(p => p.SystemId));
        Assert.Equal("Test System", twice[0].Name);
        // A pack can not replace a built-in picture.
        var evil = new SystemPad("nes", "Not NES", "0 0 1 1", string.Empty, string.Empty, []);
        Assert.Empty(ControllerPads.WithExtra(builtIn, once, [evil]).Where(p => p.SystemId == "nes"));
        Assert.Equal("NES", ControllerPads.For("nes")!.Name);
        Assert.DoesNotContain(ControllerPads.All, p => p.SystemId == "fake");
    }

    [Fact]
    public void The_hardware_rows_of_the_image_file_and_the_piece_make_the_same_tags_the_image_file_alone_made_before()
    {
        // 0.6.58: the image file keeps the rules, the shared reasons and the rows "What this box can run" needs on a lean install (identical copies of the Retro Games rows plus estimates); the piece's rows win by id.
        var needs = HwFx.Needs();
        Assert.All(new[] { "arcade", "gc", "n64", "nes", "snes" }, id => Assert.Contains(id, needs.Systems.Keys));
        Assert.Equal(2200, needs.Systems["n64"].Works!.MinScore);
        Assert.Equal(400, needs.Systems["nes"].Works!.MinScore);
        Assert.Equal(700, needs.Systems["snes"].Works!.MinScore);
        Assert.Equal(1500, needs.Systems["arcade"].Works!.MinScore);
        // Without the piece (Retro Games removed) the image file still rates them the same way.
        var alone = SystemNeeds.Load(HwFx.NeedsPath)!;
        Assert.Equal(400, alone.Systems["nes"].Works!.MinScore);
        Assert.Equal(2200, alone.Systems["n64"].Works!.MinScore);
    }

    [Fact]
    public void A_broken_row_set_from_a_piece_is_skipped_and_never_breaks_the_image_data()
    {
        var needs = SystemNeeds.Load(HwFx.NeedsPath, ["{not json", null, "", "{\"systems\":{\"ok\":{\"works\":{\"minScore\":1},\"cautioned\":{\"minScore\":0}}}}"])!;
        Assert.Contains("ok", needs.Systems.Keys);
        Assert.Contains("nes", needs.Systems.Keys);
        Assert.NotEmpty(needs.Graphics);
    }
}

public class RetroGamesPieceMoveTests
{
    [Fact]
    public void The_game_runner_library_scan_art_and_controller_code_is_in_the_Retro_Games_piece_and_not_in_Couchbox()
    {
        var piece = typeof(RetroGamesApp).Assembly;
        var couchbox = typeof(AppHost).Assembly;
        foreach (var name in new[]
        {
            "GameLibrary", "GameScanner", "GameArchives", "ArcadeScan", "ArcadeLaunch", "ArcadeLists", "ArtNameLists", "GameArtResolver", "GameArtEndpoint",
            "ControllerPads", "ControllerAutoconfig", "ControllerMapStore", "N64Layouts", "N64Launch", "N64PlanSource", "RetroArchConfig", "RetroArchLaunch", "RetroArchEngine",
            "GameSoundTest", "GamesViewStore", "TidyWalker", "ArcadeSet",
        })
        {
            Assert.True(piece.GetType("Couchbox.Launcher.Apps." + name) is not null, name + " is in the piece");
            Assert.True(couchbox.GetType("Couchbox.Launcher.Apps." + name) is null, name + " is not in Couchbox");
        }

        // What every app shares stays in Couchbox, offered through the shared app API.
        foreach (var name in new[] { "GamePlayer", "FlatpakGameRunner", "IGameEngine", "GameCommand", "GameLaunchRequest", "GameEnvironment", "TidyGate", "RunGate", "LeaveGameStore", "GamesPaths", "GameEntry", "IAppEndpoints", "IGameSystemSource", "ISystemNeedsSource" })
        {
            Assert.True(couchbox.GetType("Couchbox.Launcher.Apps." + name) is not null, name + " is in Couchbox");
            Assert.True(piece.GetType("Couchbox.Launcher.Apps." + name) is null, name + " is not in the piece");
        }

        Assert.Contains("ArtNames.nes.txt.gz", piece.GetManifestResourceNames());
        Assert.DoesNotContain("ArtNames.nes.txt.gz", couchbox.GetManifestResourceNames());
        Assert.Contains("systems-needs.json", piece.GetManifestResourceNames());
    }

    [Fact]
    public void The_data_file_names_and_places_did_not_change_so_a_box_keeps_its_data_across_the_update()
    {
        var games = new GamesPaths();
        Assert.Equal("/var/lib/couchbox/apps/games/config/roms.json", games.RomsFile);
        Assert.Equal("/var/lib/couchbox/apps/games/config/tidy.json", games.TidyFile);
        Assert.Equal("/var/lib/couchbox/apps/games/tidy/identified.json", games.IdentifiedFile);
        Assert.Equal("/var/lib/couchbox/apps/games/config/controller-map.json", games.ControllerMapFile);
        Assert.Equal("/var/lib/couchbox/apps/games/config/systems.json", games.SystemsFile);
        Assert.Equal("/var/lib/couchbox/apps/games/config/leave-game.json", games.LeaveFile);
        Assert.Equal("/var/lib/couchbox/apps/games/config/games-view.json", games.ViewFile);
        Assert.Equal("/var/lib/couchbox/apps/games/art", games.ArtDir);
        Assert.Equal("/run/couchbox/games/retroarch.cfg", games.ConfigFile);
        var apps = new AppsPaths();
        Assert.Equal("/var/lib/couchbox/apps/games/cores", apps.CoresDir);
        Assert.Equal("/var/lib/couchbox/apps/games/saves", apps.SavesDir);
    }

    [Fact]
    public void The_piece_loads_into_the_launcher_and_registers_the_runner_the_systems_the_library_and_the_hardware_rows()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        new RetroGamesApp().ConfigureServices(services);
        var types = services.Select(d => d.ServiceType).ToHashSet();
        Assert.Contains(typeof(IGameEngine), types);
        Assert.Contains(typeof(IGameSystemSource), types);
        Assert.Contains(typeof(ISystemNeedsSource), types);
        Assert.Contains(typeof(IAppEndpoints), types);
        Assert.Contains(typeof(IGameLoadingArt), types);
        Assert.Contains(typeof(GameLibrary), types);
        Assert.Contains(typeof(ControllerMapStore), types);
    }

    [Fact]
    public void The_release_is_0_6_50_with_retro_games_1_2_on_api_3_and_short_plain_notes()
    {
        Assert.Contains("ImageVersion=0.6.64", File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.conf")));
        var lines = File.ReadAllLines(Path.Combine(CollectorHarness.RepoRoot(), "whats-new/0.6.50.md")).Where(l => l.Trim().Length > 0).ToList();
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => { Assert.StartsWith("- ", l); Assert.True(l.Length < 200); });
        Assert.Contains("1.2", lines[1]);
        var readme = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "README.md"));
        Assert.Contains("## Game systems come with Retro Games (0.6.50)", readme);
        Assert.Equal(3, AppApi.Current);
    }
}

public class RgCompatibilityTests : SplitTestBase
{
    [Fact]
    public void Couchbox_0_6_49_runs_only_1_and_2_so_it_never_loads_Retro_Games_1_2_and_keeps_its_built_in_copy()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.1", compat: 2);
        SplitKit.Installed(Split, "games", "Retro Games", "1.2", compat: 3);
        var chosen = new List<string>();
        var older = AppHost.Select(Split, State, [1, 2], c => chosen.Add(c.Manifest.Version), _ => { });
        Assert.Equal("1.1", older.Single().Version);
        Assert.Equal(["1.1"], chosen);
        // The same disk on 0.6.50 uses the newer installed 1.2.
        chosen.Clear();
        var current = AppHost.Select(Split, State, AppApi.Supported, c => chosen.Add(c.Manifest.Version), _ => { });
        Assert.Equal("1.2", current.Single().Version);
    }

    [Fact]
    public void An_older_couchbox_is_told_a_Retro_Games_1_2_piece_needs_a_Couchbox_update_first_and_the_current_one_installs_it()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.1", compat: 2);
        var catalog = Catalog.Parse(SplitKit.CatalogJson(SplitKit.PackageBlock("1.2", 3, "0.6.50", "https://example.invalid/p.tar.gz", [1, 2, 3])));
        var app = catalog.Find("games")!;
        var older = AppPackages.Evaluate(app, Split, [1, 2], new SemVer(0, 6, 49));
        Assert.Equal(PackageStatus.NeedsCouchbox, older!.Status);
        var current = AppPackages.Evaluate(app, Split, AppApi.Supported, new SemVer(0, 6, 50));
        Assert.Equal(PackageStatus.Update, current!.Status);
    }

    [Fact]
    public void A_piece_that_will_not_start_is_set_aside_and_the_built_in_copy_keeps_the_games_working()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.2", compat: 3);
        SplitKit.Installed(Split, "games", "Retro Games", "1.3", compat: 3);
        var tried = new List<string>();
        var selected = AppHost.Select(Split, State, AppApi.Supported, c =>
        {
            tried.Add(c.Manifest.Version);
            if (c.Manifest.Version == "1.3")
            {
                throw new TypeLoadException("a pack the base does not have");
            }
        }, _ => { });
        Assert.Equal(["1.3", "1.2"], tried);
        Assert.Equal("1.2", selected.Single().Version);
        Assert.Contains("1.3", State.SetAside("games"));
        // The next start does not try it again.
        tried.Clear();
        AppHost.Select(Split, State, AppApi.Supported, c => tried.Add(c.Manifest.Version), _ => { });
        Assert.Equal(["1.2"], tried);
    }
}

/// <summary>Stands in for flatpak, bsdtar, the network and the disk, with a memory of which flatpak apps are installed and at what commit.</summary>
internal sealed class EmuSystem : IAppsSystem
{
    private int _launcherPid = 700;

    public string Arch { get; set; } = "x86_64";

    public Dictionary<string, byte[]> Files { get; } = [];

    public Dictionary<string, string> Flatpaks { get; } = [];

    public List<string> Calls { get; } = [];

    public HashSet<string> FailInstall { get; } = [];

    public List<string> Downloads { get; } = [];

    public long Free { get; set; } = 100L * 1024 * 1024 * 1024;

    public Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        // "systemctl show" (the launcher's process id) is a question, not an action: a new number after every restart of the launcher.
        if (file.EndsWith("systemctl", StringComparison.Ordinal) && args.Count > 0 && args[0] is "show" or "restart")
        {
            if (args[0] == "restart")
            {
                _launcherPid++;
            }
            else
            {
                return Task.FromResult(new CommandResult(0, _launcherPid + "\n", string.Empty));
            }
        }

        Calls.Add(Path.GetFileName(file) + " " + string.Join(' ', args.Where(a => !a.StartsWith("--installation", StringComparison.Ordinal))));
        if (file.EndsWith("bsdtar", StringComparison.Ordinal))
        {
            var archive = args[args.ToList().IndexOf("-xf") + 1];
            var dir = args[args.ToList().IndexOf("-C") + 1];
            if (File.ReadAllBytes(archive).AsSpan().SequenceEqual(TestCatalog.Archive))
            {
                // The test catalog's cores archive: unpacks to its two cores.
                File.WriteAllBytes(Path.Combine(dir, "fceumm_libretro.so"), TestCatalog.Nes);
                File.WriteAllBytes(Path.Combine(dir, "snes9x_libretro.so"), TestCatalog.Snes);
                return Ok();
            }

            using var gz = new GZipStream(File.OpenRead(archive), CompressionMode.Decompress);
            TarFile.ExtractToDirectory(gz, dir, overwriteFiles: true);
            return Task.FromResult(new CommandResult(0, string.Empty, string.Empty));
        }

        if (file.EndsWith("flatpak", StringComparison.Ordinal))
        {
            var verb = args[1];
            var target = args[^1];
            switch (verb)
            {
                case "remote-add":
                    return Ok();
                case "info":
                    return args.Contains("--show-commit")
                        ? Task.FromResult(new CommandResult(Flatpaks.ContainsKey(target) ? 0 : 1, Flatpaks.GetValueOrDefault(target, string.Empty) + "\n", string.Empty))
                        : Task.FromResult(new CommandResult(Flatpaks.ContainsKey(target) ? 0 : 1, string.Empty, string.Empty));
                case "install":
                    if (FailInstall.Contains(target.Split('/')[1]))
                    {
                        return Task.FromResult(new CommandResult(1, string.Empty, "no"));
                    }

                    Flatpaks[target.Split('/')[1]] = "initial";
                    return Ok();
                case "update":
                    Flatpaks[target] = args.First(a => a.StartsWith("--commit=", StringComparison.Ordinal))["--commit=".Length..];
                    return Ok();
                case "uninstall":
                    Flatpaks.Remove(target);
                    return Ok();
            }
        }

        return Ok();
    }

    private static Task<CommandResult> Ok() => Task.FromResult(new CommandResult(0, string.Empty, string.Empty));

    public (long Free, long Total) DiskSpace(string path) => (Free, 200L * 1024 * 1024 * 1024);

    public Task<bool> IsOnlineAsync(IReadOnlyList<(string Host, int Port)> endpoints, CancellationToken ct) => Task.FromResult(true);

    public Task DownloadAsync(string url, string destination, long expectedSize, Action<long> progress, CancellationToken ct)
    {
        Downloads.Add(url);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.WriteAllBytes(destination, Files[url]);
        progress(Files[url].Length);
        return Task.CompletedTask;
    }

    public Task<string> Sha256Async(string path, CancellationToken ct) => Task.FromResult(SplitKit.Sha(File.ReadAllBytes(path)));

    public void TouchLastInput()
    {
    }
}

public class EmulatorInstallTests : SplitTestBase
{
    private const string PieceUrl = "https://example.invalid/piece.tar.gz";
    private const string EmuUrl = "https://example.invalid/emu.tar.gz";
    private static readonly byte[] Script = Encoding.UTF8.GetBytes("#!/bin/sh\necho test emulator\n");
    private static readonly string FlatpakCommit = new('b', 64);

    private static byte[] Tgz(params (string Name, byte[] Data)[] files)
    {
        using var raw = new MemoryStream();
        using (var gz = new GZipStream(raw, CompressionLevel.SmallestSize, leaveOpen: true))
        using (var tar = new TarWriter(gz, leaveOpen: true))
        {
            foreach (var (name, data) in files)
            {
                tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(data) });
            }
        }

        return raw.ToArray();
    }

    private static byte[] EmuArchive() => Tgz(("emu/run", Script));

    private static object PayloadEmulator(string id = "fake-emulator", byte[]? archive = null, string url = EmuUrl, string? sha = null, string file = "run") => new
    {
        id,
        kind = "payload",
        name = "Test emulator",
        needBytes = 1000,
        payloads = new[]
        {
            new
            {
                arch = "x86_64",
                url,
                size = (archive ?? EmuArchive()).Length,
                sha256 = sha ?? SplitKit.Sha(archive ?? EmuArchive()),
                prefix = "emu/",
                files = new[] { new { name = file, sha256 = SplitKit.Sha(Script), executable = true } },
            },
        },
    };

    private static object FlatpakEmulator(string remote = "flathub") => new
    {
        id = "dolphin-like",
        kind = "flatpak",
        name = "Test flatpak emulator",
        @ref = "app/org.example.Emu/x86_64/stable",
        appId = "org.example.Emu",
        remote,
        commit = FlatpakCommit,
        needBytes = 1000,
    };

    private static byte[] Piece(string version, params object[] emulators)
    {
        var dll = SplitKit.DllBytes("games", version);
        var manifest = new Dictionary<string, object>
        {
            ["format"] = 1, ["id"] = "games", ["name"] = "Retro Games", ["version"] = version, ["compat"] = 3, ["testedWith"] = "0.6.50",
            ["assembly"] = "App.dll", ["module"] = "Some.Module", ["routes"] = new[] { "/games" },
            ["files"] = new[] { new { name = "App.dll", sha256 = SplitKit.Sha(dll) } },
        };
        if (emulators.Length > 0)
        {
            manifest["emulators"] = emulators;
        }

        return Tgz(("app.json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest))), ("App.dll", dll));
    }

    private (AppsCore Core, EmuSystem System) Setup(byte[] piece, params (string Url, byte[] Data)[] extra)
    {
        var system = new EmuSystem();
        system.Files[PieceUrl] = piece;
        system.Files["https://example.invalid/RetroArch_cores.7z"] = TestCatalog.Archive;
        foreach (var (url, data) in extra)
        {
            system.Files[url] = data;
        }

        InstalledStore.Write(Split, [new InstalledApp("games", "1", "flatpak", "r", "c", TestCatalog.InstalledCores(), DateTimeOffset.UtcNow)]);
        SplitKit.Builtin(Split, "games", "Retro Games", "1.2", compat: 3);
        var catalog = Catalog.Parse(SplitKit.CatalogJson(SplitKit.PackageBlock("1.3", 3, null, PieceUrl, piece)));
        var core = new AppsCore(system, Split, catalog, new AppsTimings { KeepAliveEvery = TimeSpan.FromMilliseconds(30) }, line => { lock (Log) { Log.Add(line); } });
        core.UseCouchboxVersion(() => new SemVer(0, 6, 50));
        return (core, system);
    }

    private static async Task Run(AppsCore core)
    {
        Assert.True((await core.StartInstallAsync("games")).Ok);
        await core.Work;
    }

    [Fact]
    public async Task A_piece_with_a_payload_emulator_installs_it_with_the_piece_and_records_it()
    {
        var (core, _) = Setup(Piece("1.3", PayloadEmulator()), (EmuUrl, EmuArchive()));
        await Run(core);
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        var run = Path.Combine(Split.EmulatorDir("fake-emulator"), "run");
        Assert.Equal(Script, File.ReadAllBytes(run));
        Assert.True(File.GetUnixFileMode(run).HasFlag(UnixFileMode.UserExecute));
        Assert.True(File.Exists(Path.Combine(Split.PackagesDir, "games", "1.3", "app.json")));
        var record = InstalledStore.Read(Split).Single(a => a.Id == "games");
        Assert.Equal("fake-emulator", Assert.Single(record.Emulators!).Id);
        Assert.Equal(TestCatalog.InstalledCores().Count, record.Cores.Count);
    }

    [Fact]
    public async Task A_piece_with_a_flatpak_emulator_installs_it_pinned_to_its_commit()
    {
        var (core, system) = Setup(Piece("1.3", FlatpakEmulator()));
        await Run(core);
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Equal(FlatpakCommit, system.Flatpaks["org.example.Emu"]);
        Assert.Contains(system.Calls, c => c.StartsWith("flatpak install", StringComparison.Ordinal) && c.EndsWith("app/org.example.Emu/x86_64/stable", StringComparison.Ordinal));
        Assert.Equal("dolphin-like", Assert.Single(InstalledStore.Read(Split).Single(a => a.Id == "games").Emulators!).Id);
    }

    [Fact]
    public async Task An_emulator_that_cannot_be_installed_fails_the_update_and_leaves_the_box_as_it_was()
    {
        var (core, system) = Setup(Piece("1.3", PayloadEmulator(), FlatpakEmulator()), (EmuUrl, EmuArchive()));
        system.FailInstall.Add("org.example.Emu");
        await Run(core);
        Assert.Equal(AppsJobStates.Failed, core.Status.State);
        Assert.Equal("Retro Games update didn't work. Kept the old version.", core.Status.Message);
        // The piece is not installed, the payload that did install is gone again, nothing is recorded.
        Assert.False(Directory.Exists(Path.Combine(Split.PackagesDir, "games", "1.3")));
        Assert.False(Directory.Exists(Split.EmulatorDir("fake-emulator")));
        Assert.Empty(system.Flatpaks);
        Assert.Null(InstalledStore.Read(Split).Single(a => a.Id == "games").Emulators);
    }

    [Fact]
    public async Task An_emulator_download_that_does_not_match_its_checksum_is_never_installed()
    {
        var wrong = Tgz(("emu/run", Encoding.UTF8.GetBytes("different")));
        var (core, _) = Setup(Piece("1.3", PayloadEmulator(archive: EmuArchive())), (EmuUrl, wrong));
        await Run(core);
        Assert.Equal(AppsJobStates.Failed, core.Status.State);
        Assert.False(Directory.Exists(Split.EmulatorDir("fake-emulator")));
        Assert.False(Directory.Exists(Path.Combine(Split.PackagesDir, "games", "1.3")));
    }

    [Fact]
    public async Task An_emulator_from_a_remote_other_than_flathub_or_with_a_path_that_climbs_out_is_refused()
    {
        var (core, system) = Setup(Piece("1.3", FlatpakEmulator(remote: "evil")));
        await Run(core);
        Assert.Equal(AppsJobStates.Failed, core.Status.State);
        Assert.Empty(system.Flatpaks);
        var (core2, _) = Setup(Piece("1.4", PayloadEmulator(file: "../run")), (EmuUrl, EmuArchive()));
        await Run(core2);
        Assert.Equal(AppsJobStates.Failed, core2.Status.State);
        Assert.False(Directory.Exists(Split.EmulatorDir("fake-emulator")));
    }

    [Fact]
    public async Task Updating_again_with_the_same_emulator_file_does_not_download_it_again()
    {
        var (core, system) = Setup(Piece("1.3", PayloadEmulator()), (EmuUrl, EmuArchive()));
        await Run(core);
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        var downloads = 0;
        // A newer piece naming the same emulator file: its files are already there.
        var next = Piece("1.4", PayloadEmulator());
        system.Files[PieceUrl] = next;
        system.Files.Remove(EmuUrl);
        var catalog = Catalog.Parse(SplitKit.CatalogJson(SplitKit.PackageBlock("1.4", 3, null, PieceUrl, next)));
        var again = new AppsCore(system, Split, catalog, new AppsTimings { KeepAliveEvery = TimeSpan.FromMilliseconds(30) }, _ => downloads++);
        again.UseCouchboxVersion(() => new SemVer(0, 6, 50));
        await Run(again);
        Assert.Equal(AppsJobStates.Done, again.Status.State);
        Assert.True(Directory.Exists(Split.EmulatorDir("fake-emulator")));
    }

    [Fact]
    public async Task A_piece_without_emulators_changes_nothing_about_them_and_removing_the_app_takes_its_emulators_away()
    {
        var (core, system) = Setup(Piece("1.3", PayloadEmulator(), FlatpakEmulator()), (EmuUrl, EmuArchive()));
        await Run(core);
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Equal(2, InstalledStore.Read(Split).Single().Emulators!.Count);
        Assert.True(core.StartRemove("games").Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.False(Directory.Exists(Split.EmulatorDir("fake-emulator")));
        Assert.DoesNotContain("org.example.Emu", system.Flatpaks.Keys);
        Assert.Empty(InstalledStore.Read(Split));
    }

    // Install the 1.3 piece with its emulators, then remove the app from the Store: the piece folder stays, the emulators and RetroArch go.
    private async Task<(AppsCore Core, EmuSystem System)> InstalledThenRemoved(byte[] piece, params (string Url, byte[] Data)[] extra)
    {
        var (core, system) = Setup(piece, extra);
        await Run(core);
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.True(core.StartRemove("games").Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Empty(InstalledStore.Read(Split));
        Assert.True(Directory.Exists(Path.Combine(Split.PackagesDir, "games", "1.3")));
        Assert.DoesNotContain("org.example.Emu", system.Flatpaks.Keys);
        Assert.False(Directory.Exists(Split.EmulatorDir("fake-emulator")));
        return (core, system);
    }

    [Fact]
    public async Task Reinstalling_the_app_after_removing_it_brings_back_every_emulator_the_installed_piece_lists()
    {
        var (core, system) = await InstalledThenRemoved(Piece("1.3", PayloadEmulator(), FlatpakEmulator()), (EmuUrl, EmuArchive()));
        await Run(core);
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Equal(FlatpakCommit, system.Flatpaks["org.example.Emu"]);
        Assert.Equal(Script, File.ReadAllBytes(Path.Combine(Split.EmulatorDir("fake-emulator"), "run")));
        var record = InstalledStore.Read(Split).Single(a => a.Id == "games");
        Assert.Equal(["dolphin-like", "fake-emulator"], record.Emulators!.Select(e => e.Id).Order().ToArray());
        Assert.Equal(TestCatalog.InstalledCores().Count, record.Cores.Count);
        // The piece itself was not fetched again (it is the one already on the box).
        Assert.Equal(1, system.Downloads.Count(u => u == PieceUrl));
        // And removing it again takes them away again.
        Assert.True(core.StartRemove("games").Ok);
        await core.Work;
        Assert.DoesNotContain("org.example.Emu", system.Flatpaks.Keys);
        Assert.False(Directory.Exists(Split.EmulatorDir("fake-emulator")));
    }

    [Fact]
    public async Task Reinstalling_leaves_an_emulator_that_is_already_there_alone_and_fetches_only_the_missing_one()
    {
        var (core, system) = await InstalledThenRemoved(Piece("1.3", PayloadEmulator(), FlatpakEmulator()), (EmuUrl, EmuArchive()));
        // The flatpak emulator is on the box already (someone put it back); the payload is gone.
        system.Flatpaks["org.example.Emu"] = FlatpakCommit;
        var installsBefore = system.Calls.Count(c => c.StartsWith("flatpak install", StringComparison.Ordinal) && c.EndsWith("app/org.example.Emu/x86_64/stable", StringComparison.Ordinal));
        await Run(core);
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Equal(installsBefore, system.Calls.Count(c => c.StartsWith("flatpak install", StringComparison.Ordinal) && c.EndsWith("app/org.example.Emu/x86_64/stable", StringComparison.Ordinal)));
        Assert.True(Directory.Exists(Split.EmulatorDir("fake-emulator")));
        // Now everything is there: a second install (an update of the app) downloads no emulator again and keeps the record.
        system.Downloads.Clear();
        system.Files.Remove(EmuUrl);
        await Run(core);
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.DoesNotContain(EmuUrl, system.Downloads);
        Assert.Equal(2, InstalledStore.Read(Split).Single(a => a.Id == "games").Emulators!.Count);
    }

    [Fact]
    public async Task A_failed_emulator_install_on_reinstall_undoes_what_it_added_and_says_so()
    {
        var (core, system) = await InstalledThenRemoved(Piece("1.3", PayloadEmulator(), FlatpakEmulator()), (EmuUrl, EmuArchive()));
        system.FailInstall.Add("org.example.Emu");
        await Run(core);
        Assert.Equal(AppsJobStates.Failed, core.Status.State);
        Assert.False(string.IsNullOrWhiteSpace(core.Status.Message));
        Assert.False(Directory.Exists(Split.EmulatorDir("fake-emulator")));
        Assert.Empty(system.Flatpaks);
        Assert.Empty(InstalledStore.Read(Split));
        // Trying again once the network is back works.
        system.FailInstall.Clear();
        await Run(core);
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Equal(FlatpakCommit, system.Flatpaks["org.example.Emu"]);
    }

    [Fact]
    public async Task Reinstalling_with_a_damaged_piece_on_the_box_falls_back_and_does_not_use_its_emulator_list()
    {
        var (core, system) = await InstalledThenRemoved(Piece("1.3", FlatpakEmulator()));
        File.WriteAllBytes(Path.Combine(Split.PackagesDir, "games", "1.3", "App.dll"), [1, 2, 3]);
        await Run(core);
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        // The image's own piece (1.2, no emulators) is what is left to use: RetroArch comes back, the damaged piece's emulator does not.
        Assert.DoesNotContain("org.example.Emu", system.Flatpaks.Keys);
        Assert.Contains("org.libretro.RetroArch", system.Flatpaks.Keys);
        Assert.Null(InstalledStore.Read(Split).Single(a => a.Id == "games").Emulators);
    }

    [Fact]
    public void The_manifest_checks_what_an_emulator_block_may_say()
    {
        var ok = new AppEmulator("a", "payload", Payloads: [new SystemPayload("x86_64", "https://x.invalid/e.tar.gz", 10, new string('a', 64), "p/", [new SystemFile("run", new string('b', 64), true)])]);
        Assert.True(ok.IsValid());
        Assert.False((ok with { Payloads = [ok.Payloads![0] with { Url = "http://x.invalid/e.tar.gz" }] }).IsValid());
        Assert.True((ok with { Payloads = [ok.Payloads![0] with { Url = "http://x.invalid/e.tar.gz" }] }).IsValid(allowHttp: true));
        Assert.False((ok with { Payloads = [ok.Payloads![0] with { Url = "https://x.invalid/e.zip" }] }).IsValid());
        Assert.False((ok with { Id = "Bad Id" }).IsValid());
        Assert.False((ok with { NeedBytes = AppEmulator.MaxNeedBytes + 1 }).IsValid());
        Assert.False((ok with { Payloads = [ok.Payloads![0] with { Files = [new SystemFile("a/../../b", new string('b', 64), false)] }] }).IsValid());
        var flatpak = new AppEmulator("d", "flatpak", Ref: "app/org.example.Emu/x86_64/stable", AppId: "org.example.Emu", Remote: "flathub", Commit: new string('c', 64));
        Assert.True(flatpak.IsValid());
        Assert.False((flatpak with { Remote = "other" }).IsValid());
        Assert.False((flatpak with { AppId = "org.other.Emu" }).IsValid());
        Assert.False((flatpak with { Commit = "main" }).IsValid());
        Assert.True(flatpak.SupportsArch("x86_64"));
        Assert.False(flatpak.SupportsArch("aarch64"));
    }

    [Fact]
    public void An_app_json_with_emulators_reads_and_a_manifest_without_them_still_does_too()
    {
        var dll = SplitKit.DllBytes("games", "1.3");
        var dir = Path.Combine(Tmp.FullName, "m");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "app.json"), Encoding.UTF8.GetString(Piece("1.3", PayloadEmulator()).Length > 0 ? JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["format"] = 1, ["id"] = "games", ["name"] = "Retro Games", ["version"] = "1.3", ["compat"] = 3, ["assembly"] = "App.dll", ["module"] = "Some.Module", ["routes"] = new[] { "/games" },
            ["files"] = new[] { new { name = "App.dll", sha256 = SplitKit.Sha(dll) } }, ["emulators"] = new[] { PayloadEmulator() },
        }) : []));
        var read = AppManifest.Read(dir)!;
        Assert.Equal("fake-emulator", Assert.Single(read.EmulatorList).Id);
        SplitKit.Write(dir, "games", "Retro Games", "1.3", 3);
        Assert.Empty(AppManifest.Read(dir)!.EmulatorList);
    }
}
