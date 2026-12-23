using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Network;
using Xunit;

namespace Couchbox.Tests;

/// <summary>A catalog with real hashes of tiny pretend files, the same shape as the one in the image.</summary>
public static class TestCatalog
{
    public static readonly byte[] Archive = Encoding.UTF8.GetBytes("pretend this is a 7z archive");
    public static readonly byte[] Nes = Encoding.UTF8.GetBytes("nes core");
    public static readonly byte[] Snes = Encoding.UTF8.GetBytes("snes core");
    public static readonly string Commit = new('a', 64);
    public const string AppId = "org.libretro.RetroArch";

    public static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static string Json(string kind = "flatpak", string extra = "", string archs = "\"x86_64\"") => $$"""
    {
      "version": 1,
      "futureThing": { "ignored": true },
      "apps": [
        {
          "id": "games", "name": "Games", "short": "Play your NES and SNES games", "kind": "{{kind}}",
          "architectures": [{{archs}}], "size": "3 GB", "download": "1 GB", "needBytes": 3000000000,
          "note": "It will use your Games folder (Settings, Network folders).",
          "somethingNew": [1, 2, 3],
          {{extra}}
          "flatpak": { "ref": "app/org.libretro.RetroArch/x86_64/stable", "appId": "org.libretro.RetroArch",
                       "remote": "flathub", "commit": "{{Commit}}", "version": "1.22.2", "more": 1 },
          "cores": { "url": "https://example.invalid/RetroArch_cores.7z", "size": {{Archive.Length}}, "sha256": "{{Sha(Archive)}}",
                     "prefix": "A/B/C/D/E/",
                     "files": [ { "name": "fceumm_libretro.so", "sha256": "{{Sha(Nes)}}" },
                                { "name": "snes9x_libretro.so", "sha256": "{{Sha(Snes)}}" } ] },
          "systems": [ { "id": "nes", "name": "NES", "extensions": [".nes"], "core": "fceumm_libretro.so" },
                       { "id": "snes", "name": "SNES", "extensions": [".sfc", ".smc"], "core": "snes9x_libretro.so" } ]
        }
      ]
    }
    """;

    public static Catalog Build() => Catalog.Parse(Json());

    /// <summary>The install record's cores for a box that has every core of <see cref="Build"/>'s list.</summary>
    public static List<InstalledCore> InstalledCores() =>
        Build().Find("games")!.Cores!.Files!.Select(f => new InstalledCore(f.Name!, f.Sha256!)).ToList();

    public static readonly byte[] Mame = Encoding.UTF8.GetBytes("mame core");

    /// <summary>The same list with the arcade core among the files and an arcade object (or <paramref name="arcade"/>) beside "systems".</summary>
    public static string ArcadeJson(string? arcade = null) =>
        Json(extra: (arcade ?? "\"arcade\": { \"id\": \"arcade\", \"name\": \"Arcade\", \"core\": \"mame2010_libretro.so\" },"))
            .Replace("\"files\": [ { \"name\": \"fceumm_libretro.so\"", $"\"files\": [ {{ \"name\": \"mame2010_libretro.so\", \"sha256\": \"{Sha(Mame)}\" }}, {{ \"name\": \"fceumm_libretro.so\"");

    public static Catalog BuildWithArcade(string? arcade = null) => Catalog.Parse(ArcadeJson(arcade));
}

/// <summary>Stands in for flatpak, bsdtar, the network and the disk.</summary>
public sealed class FakeAppsSystem : IAppsSystem
{
    private readonly List<string> _calls = [];

    public string Arch { get; set; } = "x86_64";

    public long Free { get; set; } = 100L * 1024 * 1024 * 1024;

    public long Total { get; set; } = 200L * 1024 * 1024 * 1024;

    public bool Online { get; set; } = true;

    public List<List<(string Host, int Port)>> OnlineChecks { get; } = [];

    public byte[] Download { get; set; } = TestCatalog.Archive;

    public bool FlatpakInstalled { get; set; }

    public bool InstallFails { get; set; }

    public bool DeltaInstallFails { get; set; }

    public bool TarFails { get; set; }

    /// <summary>Giving the saves folder to the player fails (the last step before installed.json is written).</summary>
    public bool ChownFails { get; set; }

    public string ActiveCommit { get; set; } = TestCatalog.Commit;

    /// <summary>Flatpak runtime refs ("runtime/...", an app's extensions) that are installed, with the commit each is at.</summary>
    public Dictionary<string, string> Runtimes { get; } = [];

    /// <summary>Runtime refs whose install always fails.</summary>
    public HashSet<string> RuntimeInstallFails { get; } = [];

    /// <summary>Runtime refs whose install fails unless --no-static-deltas is given.</summary>
    public HashSet<string> RuntimeDeltaFails { get; } = [];

    /// <summary>Runtime refs whose update --commit does not land (the commit stays as it was).</summary>
    public HashSet<string> RuntimePinIgnored { get; } = [];

    public byte[] NesBytes { get; set; } = TestCatalog.Nes;

    public int Touches;

    private int _launcherPid = 1000;

    /// <summary>The launcher never gets a new process id (it did not come back).</summary>
    public bool LauncherPidStuck { get; set; }

    /// <summary>Different bytes per URL (system apps).</summary>
    public Func<string, byte[]>? DownloadFor { get; set; }

    public bool DownloadFails { get; set; }

    /// <summary>What "systemctl is-active" says: exit 0 when true.</summary>
    public bool UnitActive { get; set; } = true;

    /// <summary>systemctl verbs (start, restart, stop, daemon-reload) that exit 1.</summary>
    public HashSet<string> SystemctlFails { get; } = [];

    public IReadOnlyList<string> SystemctlCalls => Calls.Where(c => c.Contains("systemctl")).Select(c => c[(c.IndexOf("systemctl", StringComparison.Ordinal) + 10)..]).ToList();

    /// <summary>Run before each command, to look at the disk at that moment.</summary>
    public Action<string>? OnRun { get; set; }

    public string StagingToWatch { get; set; } = string.Empty;

    public bool StagingExistedAtInstall { get; private set; }

    public void ClearCalls()
    {
        lock (_calls)
        {
            _calls.Clear();
        }
    }

    public IReadOnlyList<string> Calls
    {
        get
        {
            lock (_calls)
            {
                return _calls.ToList();
            }
        }
    }

    public Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var line = file + " " + string.Join(' ', args);
        lock (_calls)
        {
            _calls.Add(line);
        }

        OnRun?.Invoke(line);
        if (file.EndsWith("systemctl", StringComparison.Ordinal))
        {
            var verb = args[0];
            if (verb == "restart" && args.Any(a => a == "couchbox-launcher.service") && !SystemctlFails.Contains(verb))
            {
                Interlocked.Increment(ref _launcherPid);
            }

            if (verb == "show")
            {
                // The launcher's main process id: a new number after every restart of it.
                return Task.FromResult(new CommandResult(0, LauncherPidStuck ? "4242\n" : Volatile.Read(ref _launcherPid) + "\n", ""));
            }

            var fails = verb == "is-active" ? !UnitActive : SystemctlFails.Contains(verb);
            return Task.FromResult(new CommandResult(fails ? 1 : 0, verb == "is-active" ? "active\n" : "", ""));
        }

        if (file.EndsWith("bsdtar", StringComparison.Ordinal))
        {
            if (TarFails)
            {
                return Task.FromResult(new CommandResult(1, "", "bad archive"));
            }

            var dir = args[args.ToList().IndexOf("-C") + 1];
            File.WriteAllBytes(Path.Combine(dir, "fceumm_libretro.so"), NesBytes);
            File.WriteAllBytes(Path.Combine(dir, "snes9x_libretro.so"), TestCatalog.Snes);
            if (args.Any(a => a.EndsWith("mame2010_libretro.so", StringComparison.Ordinal)))
            {
                File.WriteAllBytes(Path.Combine(dir, "mame2010_libretro.so"), TestCatalog.Mame);
            }

            return Task.FromResult(new CommandResult(0, "", ""));
        }

        if (ChownFails && file.EndsWith("chown", StringComparison.Ordinal))
        {
            return Task.FromResult(new CommandResult(1, "", "no"));
        }

        if (file.EndsWith("flatpak", StringComparison.Ordinal) && args.Count > 2 && args[^1].StartsWith("runtime/", StringComparison.Ordinal))
        {
            var reference = args[^1];
            var there = Runtimes.TryGetValue(reference, out var at);
            switch (args[1])
            {
                case "info":
                    return Task.FromResult(args.Contains("--show-commit")
                        ? new CommandResult(there ? 0 : 1, (at ?? string.Empty) + "\n", "")
                        : new CommandResult(there ? 0 : 1, "", ""));
                case "install":
                    if (RuntimeInstallFails.Contains(reference) || (RuntimeDeltaFails.Contains(reference) && !args.Contains("--no-static-deltas")))
                    {
                        return Task.FromResult(new CommandResult(1, "", "error: pull failed"));
                    }

                    Runtimes[reference] = "installed-at-flathub-head";
                    return Task.FromResult(new CommandResult(0, "", ""));
                case "update":
                    var pin = args.FirstOrDefault(a => a.StartsWith("--commit=", StringComparison.Ordinal))?["--commit=".Length..];
                    if (there && pin is not null && !RuntimePinIgnored.Contains(reference))
                    {
                        Runtimes[reference] = pin;
                    }

                    return Task.FromResult(new CommandResult(there ? 0 : 1, "", ""));
                case "uninstall":
                    Runtimes.Remove(reference);
                    return Task.FromResult(new CommandResult(0, "", ""));
            }
        }

        if (file.EndsWith("flatpak", StringComparison.Ordinal))
        {
            switch (args[1])
            {
                case "info":
                    return Task.FromResult(args.Contains("--show-commit")
                        ? new CommandResult(FlatpakInstalled ? 0 : 1, ActiveCommit + "\n", "")
                        : new CommandResult(FlatpakInstalled ? 0 : 1, "", ""));
                case "install":
                    StagingExistedAtInstall = Directory.Exists(StagingToWatch);
                    FlatpakInstalled = true;
                    return Task.FromResult(InstallFails || (DeltaInstallFails && !args.Contains("--no-static-deltas"))
                        ? new CommandResult(1, "Server returned HTTP 503\n 50% done\r\n", "error: pull failed")
                        : new CommandResult(0, "", ""));
                case "uninstall":
                    if (!args.Contains("--unused"))
                    {
                        FlatpakInstalled = false;
                    }

                    return Task.FromResult(new CommandResult(0, "", ""));
            }
        }

        return Task.FromResult(new CommandResult(0, "", ""));
    }

    public (long Free, long Total) DiskSpace(string path) => (Free, Total);

    public Task<bool> IsOnlineAsync(IReadOnlyList<(string Host, int Port)> endpoints, CancellationToken ct)
    {
        OnlineChecks.Add(endpoints.ToList());
        return Task.FromResult(Online);
    }

    public Task DownloadAsync(string url, string destination, long expectedSize, Action<long> progress, CancellationToken ct)
    {
        if (DownloadFails)
        {
            throw new IOException("download did not finish");
        }

        var bytes = DownloadFor?.Invoke(url) ?? Download;
        File.WriteAllBytes(destination, bytes);
        progress(bytes.Length);
        return Task.CompletedTask;
    }

    public async Task<string> Sha256Async(string path, CancellationToken ct) =>
        TestCatalog.Sha(await File.ReadAllBytesAsync(path, ct));

    public void TouchLastInput() => Interlocked.Increment(ref Touches);
}

public abstract class AppsTestBase : IDisposable
{
    protected readonly DirectoryInfo Tmp = Directory.CreateTempSubdirectory("couchbox-apps-");
    protected readonly FakeAppsSystem System = new();
    protected readonly List<string> Log = [];

    protected AppsTestBase()
    {
        Paths = new AppsPaths
        {
            BuiltinCatalogFile = Path.Combine(Tmp.FullName, "catalog.json"),
            KeysDir = Path.Combine(Tmp.FullName, "keys"),
            StoreDir = Path.Combine(Tmp.FullName, "store"),
            UnitDir = Path.Combine(Tmp.FullName, "units"),
            RepoFile = "/usr/lib/couchbox/store/flathub.flatpakrepo",
            DataDir = Tmp.FullName,
            AppsDir = Path.Combine(Tmp.FullName, "apps"),
            RunDir = Path.Combine(Tmp.FullName, "run"),
            UpdateLockFile = Path.Combine(Tmp.FullName, "update", "lock"),
            UpdateRequestFile = Path.Combine(Tmp.FullName, "update", "update-request"),
            SystemRunRoot = Path.Combine(Tmp.FullName, "runroot"),
            TunDevice = Path.Combine(Tmp.FullName, "tun"),
            TailnetFirewallScript = "/test/couchbox-tailnet-firewall",
        };
        System.StagingToWatch = Paths.StagingDir;
        Directory.CreateDirectory(Paths.AppsDir);
    }

    protected AppsPaths Paths { get; }

    protected AppsCore NewCore(Catalog? catalog = null) =>
        new(
            System,
            Paths,
            catalog ?? TestCatalog.Build(),
            new AppsTimings
            {
                ProgressEvery = TimeSpan.FromMilliseconds(30),
                KeepAliveEvery = TimeSpan.FromMilliseconds(30),
                SystemStartWindow = TimeSpan.FromMilliseconds(400),
                SystemSettle = TimeSpan.FromMilliseconds(30),
                SystemPoll = TimeSpan.FromMilliseconds(10),
                RestartAnswerFirst = TimeSpan.FromMilliseconds(20),
                LauncherBackWindow = TimeSpan.FromMilliseconds(400),
                LauncherBackPoll = TimeSpan.FromMilliseconds(10),
            },
            line =>
            {
                lock (Log)
                {
                    Log.Add(line);
                }
            });

    public void Dispose()
    {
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

public class CatalogTests
{
    [Fact]
    public void The_source_catalog_parses_and_offers_games_plex_and_tailscale()
    {
        var path = Path.Combine(CollectorHarness.RepoRoot(), "store/catalog.json");
        var catalog = Catalog.Load(path);
        Assert.Equal(["games", "plex", "steam", "recomps", "tailscale", "weather", "home", "media"], catalog.Apps.Select(a => a.Id).ToArray());
        var games = catalog.Apps[0];
        Assert.Equal("games", games.Id);
        Assert.Equal("Retro Games", games.Name);
        Assert.Equal("Play your NES, SNES, Nintendo 64 and arcade games", games.Short);
        Assert.Equal(["x86_64"], games.Architectures);
        Assert.Equal("app/org.libretro.RetroArch/x86_64/stable", games.Flatpak!.Ref);
        Assert.Equal("flathub", games.Flatpak.Remote);
        Assert.Equal("bb2d820347e177f8354caa39b1273c3c44c0f63f82c4e115c770bb44e85d26b2", games.Flatpak.Commit);
        Assert.Equal("https://buildbot.libretro.com/stable/1.22.2/linux/x86_64/RetroArch_cores.7z", games.Cores!.Url);
        Assert.Equal(274237400, games.Cores.Size);
        Assert.Equal("4b7ed8dc97d4bf035fce182c64b5658c7662e2e9e5d42129538afbd4b6096307", games.Cores.Sha256);
        Assert.Equal(
            [("fceumm_libretro.so", "e7a17d1a5dacaeb7e02067f73aafab168f6a249a5dc0059ff16a5df44784d65c"), ("snes9x_libretro.so", "f7eb400380a18e94b996acfae5a22fa4261c8ff90fa24c213336548925036442"), ("mame2010_libretro.so", "36f248ec49b8c58559bb7a5cf11cfcb89320b0f08c657cf9f733a0636727269f"), ("parallel_n64_libretro.so", "26f61c0ed65e23302b6f53d21a638e9952ea1f4cb31b8d55f61b2b15593f5335"), ("mupen64plus_next_libretro.so", "9d4a083bb6bed904e4d8732be628181064bae7aac20299327e416a0298d627b9")],
            games.Cores.Files!.Select(f => (f.Name!, f.Sha256!)).ToArray());
        Assert.Equal(["nes", "snes", "n64"], games.GameSystems.Select(s => s.Id));
        Assert.Equal([".sfc", ".smc"], games.GameSystems[1].Extensions);
    }

    [Fact]
    public void Unknown_fields_are_ignored_at_every_level()
    {
        var catalog = Catalog.Parse(TestCatalog.Json());
        Assert.Equal("games", Assert.Single(catalog.Apps).Id);
    }

    [Fact]
    public void An_entry_of_a_kind_this_version_does_not_know_is_hidden()
    {
        Assert.Empty(Catalog.Parse(TestCatalog.Json(kind: "appimage")).Apps);
        Assert.Empty(Catalog.Parse(TestCatalog.Json(kind: "")).Apps);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"version\": 2, \"apps\": []}")]
    [InlineData("[]")]
    public void A_catalog_that_is_damaged_or_from_the_future_shows_nothing(string json)
    {
        Assert.Empty(Catalog.Parse(json).Apps);
    }

    [Fact]
    public void An_entry_with_a_bad_hash_or_a_plain_http_download_is_hidden()
    {
        var good = TestCatalog.Json();
        Assert.Empty(Catalog.Parse(good.Replace(TestCatalog.Sha(TestCatalog.Archive), "zz")).Apps);
        Assert.Empty(Catalog.Parse(good.Replace("https://example.invalid", "http://example.invalid")).Apps);
        Assert.Empty(Catalog.Parse(good.Replace(TestCatalog.Commit, "abc")).Apps);
    }

    [Fact]
    public void The_architecture_check_is_by_name()
    {
        var games = TestCatalog.Build().Find("games")!;
        Assert.True(games.SupportsArch("x86_64"));
        Assert.False(games.SupportsArch("aarch64"));
        Assert.Contains(Catalog.CurrentArch(), new[] { "x86_64", "aarch64", "arm", "x86" });
    }

    [Fact]
    public void Find_only_finds_what_is_in_the_catalog()
    {
        var catalog = TestCatalog.Build();
        Assert.NotNull(catalog.Find("games"));
        Assert.Null(catalog.Find("plex"));
        Assert.Null(catalog.Find(null));
    }
}

public class AppsSpaceTests
{
    private const long GiB = 1024L * 1024 * 1024;

    [Fact]
    public void The_reserve_is_two_gib_or_a_tenth_of_the_partition_whichever_is_more()
    {
        Assert.Equal(2 * GiB, AppsSpace.Reserve(10 * GiB));
        Assert.Equal(2 * GiB, AppsSpace.Reserve(20 * GiB));
        Assert.Equal(50 * GiB, AppsSpace.Reserve(500 * GiB));
    }

    [Fact]
    public void An_install_must_leave_the_reserve_free()
    {
        const long need = 3_000_000_000;
        // 100 GiB partition: reserve is 10 GiB.
        Assert.True(AppsSpace.EnoughRoom(14 * GiB, 100 * GiB, need));
        Assert.False(AppsSpace.EnoughRoom(12 * GiB, 100 * GiB, need));
        // Small partition: the 2 GiB floor.
        Assert.True(AppsSpace.EnoughRoom(6 * GiB, 16 * GiB, need));
        Assert.False(AppsSpace.EnoughRoom(4 * GiB, 16 * GiB, need));
    }
}

public class InstalledFileTests : AppsTestBase
{
    private static InstalledApp Games(string commit = "c1") =>
        new("games", "1.22.2", "flatpak", "app/org.libretro.RetroArch/x86_64/stable", commit, [new InstalledCore("fceumm_libretro.so", "ab")], DateTimeOffset.UtcNow);

    [Fact]
    public void It_is_written_whole_with_no_temp_file_left_and_read_back()
    {
        InstalledStore.Write(Paths, [Games()]);
        var apps = InstalledStore.Read(Paths);
        var app = Assert.Single(apps);
        Assert.Equal("games", app.Id);
        Assert.Equal("c1", app.Commit);
        Assert.Equal("fceumm_libretro.so", Assert.Single(app.Cores).File);
        Assert.False(File.Exists(Paths.InstalledFile + ".tmp"));
        Assert.True(InstalledStore.IsInstalled(Paths, "games"));
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
            File.GetUnixFileMode(Paths.InstalledFile));
    }

    [Fact]
    public void A_second_write_replaces_the_first_in_one_step()
    {
        InstalledStore.Write(Paths, [Games("old")]);
        InstalledStore.Write(Paths, [Games("new")]);
        Assert.Equal("new", Assert.Single(InstalledStore.Read(Paths)).Commit);
        InstalledStore.Write(Paths, []);
        Assert.Empty(InstalledStore.Read(Paths));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ half a file")]
    [InlineData("{\"version\":1}")]
    public void A_missing_empty_or_damaged_file_means_nothing_is_installed(string text)
    {
        Assert.Empty(InstalledStore.Read(Paths));
        File.WriteAllText(Paths.InstalledFile, text);
        Assert.Empty(InstalledStore.Read(Paths));
    }

    [Fact]
    public void Unknown_fields_are_ignored()
    {
        File.WriteAllText(
            Paths.InstalledFile,
            "{\"version\":1,\"x\":1,\"apps\":[{\"id\":\"games\",\"version\":\"1\",\"kind\":\"flatpak\",\"ref\":\"r\",\"commit\":\"c\",\"cores\":[],\"installedAt\":\"2026-01-01T00:00:00Z\",\"extra\":true}]}");
        Assert.True(InstalledStore.IsInstalled(Paths, "games"));
    }
}

public class AppsRequestTests : AppsTestBase
{
    private AppsCore? _core;

    private async Task<AppsResult> Send(string line)
    {
        _core ??= NewCore();
        var dispatcher = new AppsDispatcher(_core, _ => { });
        var reply = await dispatcher.HandleAsync(line, CancellationToken.None);
        return JsonSerializer.Deserialize<AppsResult>(reply, AppsJson.Options)!;
    }

    private Task Settle() => _core?.Work ?? Task.CompletedTask;

    [Fact]
    public async Task Status_answers_and_shows_no_job_at_first()
    {
        var result = await Send("{\"op\":\"status\"}");
        Assert.True(result.Ok);
        Assert.Equal(AppsJobStates.Idle, result.Status!.State);
    }

    [Fact]
    public async Task Install_and_remove_accept_the_id_games_and_nothing_else()
    {
        Assert.True((await Send("{\"op\":\"install\",\"id\":\"games\",\"unknown\":42}")).Ok);
        await Settle();
        foreach (var bad in new[]
        {
            "\"id\":\"../../etc\"", "\"id\":\"https://example.com/x\"", "\"id\":\"Games\"", "\"id\":\"games \"",
            "\"id\":\"plex\"", "\"id\":\"\"", "\"id\":null", "\"id\":\"/usr/bin/id\"", "\"x\":1",
        })
        {
            foreach (var op in new[] { "install", "remove" })
            {
                var result = await Send("{\"op\":\"" + op + "\"," + bad + "}");
                Assert.False(result.Ok);
                Assert.Equal(AppsCodes.Invalid, result.Code);
            }
        }
    }

    [Theory]
    [InlineData("{\"op\":\"cancel\"}")]
    [InlineData("{\"op\":\"run\",\"id\":\"games\"}")]
    [InlineData("{\"op\":\"install \",\"id\":\"games\"}")]
    [InlineData("{\"op\":\"\"}")]
    [InlineData("{}")]
    [InlineData("nonsense")]
    [InlineData("[1,2]")]
    [InlineData("{\"op\":\"install\",\"url\":\"https://evil.example/x.7z\",\"path\":\"/etc/passwd\"}")]
    public async Task Anything_else_is_refused(string line)
    {
        var result = await Send(line);
        Assert.False(result.Ok);
        Assert.Equal(AppsCodes.Invalid, result.Code);
    }

    [Fact]
    public async Task A_client_can_not_send_a_path_or_a_url_into_a_command()
    {
        await Send("{\"op\":\"install\",\"id\":\"games\",\"url\":\"https://evil.example/x.7z\",\"ref\":\"app/evil/x86_64/stable\",\"path\":\"/etc\"}");
        await Settle();
        Assert.DoesNotContain(System.Calls, c => c.Contains("evil") || c.Contains("/etc/passwd"));
    }
}

public class AppsInstallTests : AppsTestBase
{
    private async Task<AppsJobStatus> RunInstall(AppsCore core)
    {
        var started = await core.StartInstallAsync("games");
        Assert.True(started.Ok, started.Message);
        await core.Work;
        return core.Status;
    }

    [Fact]
    public async Task A_good_install_runs_the_steps_in_order_and_writes_installed_json_last()
    {
        string? atInstall = null;
        string? atUpdate = null;
        System.OnRun = line =>
        {
            if (line.Contains(" install "))
            {
                atInstall = File.Exists(Paths.InstalledFile) ? "present" : "absent";
            }

            if (line.Contains(" update "))
            {
                atUpdate = File.Exists(Paths.InstalledFile) ? "present" : "absent";
            }
        };
        var core = NewCore();
        var status = await RunInstall(core);

        Assert.Equal(AppsJobStates.Done, status.State);
        Assert.Equal(100, status.Percent);
        Assert.Equal("absent", atInstall);
        Assert.Equal("absent", atUpdate);

        var calls = System.Calls.Select(c => c.Replace(Paths.StagingDir, "<staging>")).ToList();
        Assert.Contains(calls, c => c.StartsWith("/usr/bin/bsdtar -xf <staging>/cores.7z -C <staging>/cores --strip-components 5 A/B/C/D/E/fceumm_libretro.so A/B/C/D/E/snes9x_libretro.so", StringComparison.Ordinal));
        var flatpak = calls.Where(c => c.StartsWith("/usr/bin/flatpak", StringComparison.Ordinal)).ToList();
        Assert.Equal(
            [
                "/usr/bin/flatpak --installation=couchbox info org.libretro.RetroArch",
                "/usr/bin/flatpak --installation=couchbox remote-add --if-not-exists flathub /usr/lib/couchbox/store/flathub.flatpakrepo",
                "/usr/bin/flatpak --installation=couchbox install -y --noninteractive flathub app/org.libretro.RetroArch/x86_64/stable",
                "/usr/bin/flatpak --installation=couchbox update -y --noninteractive --commit=" + TestCatalog.Commit + " org.libretro.RetroArch",
                "/usr/bin/flatpak --installation=couchbox info --show-commit org.libretro.RetroArch",
            ],
            flatpak);
        // Never a general update.
        Assert.DoesNotContain(flatpak, c => c.EndsWith(" update -y --noninteractive", StringComparison.Ordinal));

        var app = Assert.Single(InstalledStore.Read(Paths));
        Assert.Equal(TestCatalog.Commit, app.Commit);
        Assert.Equal("1.22.2", app.Version);
        Assert.Equal(2, app.Cores.Count);
        Assert.Equal(TestCatalog.Sha(TestCatalog.Nes), app.Cores.Single(c => c.File == "fceumm_libretro.so").Sha256);
        Assert.True(System.StagingExistedAtInstall);
        Assert.False(Directory.Exists(Paths.StagingDir));
    }

    [Fact]
    public async Task The_cores_and_the_saves_folder_end_up_where_the_launcher_looks()
    {
        await RunInstall(NewCore());
        Assert.Equal(TestCatalog.Nes, File.ReadAllBytes(Path.Combine(Paths.CoresDir, "fceumm_libretro.so")));
        Assert.Equal(TestCatalog.Snes, File.ReadAllBytes(Path.Combine(Paths.CoresDir, "snes9x_libretro.so")));
        var dirMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        Assert.Equal(dirMode, File.GetUnixFileMode(Paths.CoresDir));
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
            File.GetUnixFileMode(Path.Combine(Paths.CoresDir, "fceumm_libretro.so")));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Paths.SavesDir));
        Assert.Contains(System.Calls, c => c == "/usr/bin/chown couch:couch " + Paths.SavesDir);
    }

    [Fact]
    public async Task Progress_goes_through_the_four_words_and_never_backwards()
    {
        var core = NewCore();
        var seen = new List<(string? Phase, int Percent)>();
        System.OnRun = _ => seen.Add((core.Status.Phase, core.Status.Percent));
        await RunInstall(core);
        var phases = seen.Select(s => s.Phase).Where(p => p is not null).Distinct().ToList();
        Assert.Equal([AppsPhases.Checking, AppsPhases.Installing, AppsPhases.SettingUp], phases);
        Assert.Equal(seen.Select(s => s.Percent).OrderBy(p => p), seen.Select(s => s.Percent));
        Assert.All(seen, s => Assert.InRange(s.Percent, 0, 99));
    }

    [Fact]
    public async Task While_a_job_runs_the_box_is_marked_in_use_so_the_overnight_update_waits()
    {
        System.OnRun = line =>
        {
            if (line.Contains(" install "))
            {
                // Hold the install open until the keep-alive has fired repeatedly
                // (generous timeout so a slow CI box can't make this flaky).
                SpinWait.SpinUntil(() => System.Touches >= 2, TimeSpan.FromSeconds(30));
            }
        };
        await RunInstall(NewCore());
        Assert.True(System.Touches >= 2, "touched " + System.Touches);
    }

    [Fact]
    public async Task A_cores_file_that_does_not_match_fails_before_flatpak_is_touched()
    {
        System.Download = Encoding.UTF8.GetBytes("pretend this is a 7z archivX");
        var status = await RunInstall(NewCore());
        AssertNothingChanged(status);
        Assert.DoesNotContain(System.Calls, c => c.Contains("flatpak"));
    }

    [Fact]
    public async Task A_core_whose_hash_does_not_match_after_unpacking_fails()
    {
        System.NesBytes = Encoding.UTF8.GetBytes("tampered");
        var status = await RunInstall(NewCore());
        AssertNothingChanged(status);
        Assert.DoesNotContain(System.Calls, c => c.Contains("install -y"));
    }

    [Fact]
    public async Task An_unpack_error_fails()
    {
        System.TarFails = true;
        AssertNothingChanged(await RunInstall(NewCore()));
    }

    [Fact]
    public async Task A_flatpak_failure_removes_the_half_installed_app_and_changes_nothing()
    {
        System.InstallFails = true;
        var status = await RunInstall(NewCore());
        AssertNothingChanged(status);
        Assert.Contains(System.Calls, c => c == "/usr/bin/flatpak --installation=couchbox uninstall -y --noninteractive org.libretro.RetroArch");
        Assert.Contains(System.Calls, c => c == "/usr/bin/flatpak --installation=couchbox uninstall -y --noninteractive --unused");
        Assert.False(System.FlatpakInstalled);
    }

    [Fact]
    public async Task A_failed_delta_install_is_retried_once_without_static_deltas()
    {
        System.DeltaInstallFails = true;
        var status = await RunInstall(NewCore());
        Assert.Equal(AppsJobStates.Done, status.State);
        var installs = System.Calls.Where(c => c.Contains(" install -y")).ToList();
        Assert.Equal(2, installs.Count);
        Assert.DoesNotContain("--no-static-deltas", installs[0]);
        Assert.Contains("--no-static-deltas", installs[1]);
        lock (Log)
        {
            Assert.Contains(Log, l => l.Contains("step install exit=1"));
            Assert.Contains(Log, l => l.Contains("step install output: Server returned HTTP 503"));
            Assert.DoesNotContain(Log, l => l.Contains('%') && l.Contains("output:"));
        }
    }

    [Fact]
    public async Task When_the_retry_fails_too_the_job_fails_and_is_undone()
    {
        System.InstallFails = true;
        AssertNothingChanged(await RunInstall(NewCore()));
        Assert.Equal(2, System.Calls.Count(c => c.Contains(" install -y")));
    }

    [Fact]
    public async Task Progress_is_logged_when_the_phase_changes()
    {
        await RunInstall(NewCore());
        lock (Log)
        {
            Assert.Contains(Log, l => l.StartsWith("couchbox-apps: progress Installing ", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Failure_output_is_cut_to_five_short_lines_without_progress()
    {
        var text = string.Join('\n', Enumerable.Range(1, 9).Select(i => "line" + i)) + "\n 10% done\n" + new string('x', 500);
        var lines = AppsCore.LastLines(text);
        Assert.Equal(5, lines.Count);
        Assert.Equal(200, lines[^1].Length);
        Assert.DoesNotContain(lines, l => l.Contains('%'));
    }

    [Fact]
    public async Task The_page_poll_survives_an_exception_and_keeps_going()
    {
        var calls = 0;
        var logged = new List<string>();
        using var stop = new CancellationTokenSource();
        await PagePoll.RunAsync(
            _ =>
            {
                if (++calls == 4)
                {
                    stop.Cancel();
                }

                throw new InvalidOperationException("x");
            },
            TimeSpan.FromMilliseconds(5),
            stop.Token,
            logged.Add);
        Assert.Equal(4, calls);
        Assert.Single(logged);
    }

    [Fact]
    public async Task A_version_that_is_not_the_tested_one_fails_and_is_undone()
    {
        System.ActiveCommit = new string('b', 64);
        var status = await RunInstall(NewCore());
        AssertNothingChanged(status);
        Assert.False(System.FlatpakInstalled);
        Assert.False(Directory.Exists(Paths.CoresDir));
    }

    [Fact]
    public async Task An_app_that_was_already_there_is_kept_when_a_later_step_fails()
    {
        System.FlatpakInstalled = true;
        System.ActiveCommit = new string('b', 64);
        AssertNothingChanged(await RunInstall(NewCore()));
        Assert.True(System.FlatpakInstalled);
        Assert.DoesNotContain(System.Calls, c => c.Contains("install -y"));
        Assert.DoesNotContain(System.Calls, c => c.Contains("uninstall"));
    }

    [Fact]
    public async Task A_failure_leaves_an_existing_installed_json_untouched()
    {
        InstalledStore.Write(Paths, [new InstalledApp("games", "1.0", "flatpak", "r", "old", [], DateTimeOffset.UtcNow)]);
        var before = File.ReadAllText(Paths.InstalledFile);
        System.TarFails = true;
        await RunInstall(NewCore());
        Assert.Equal(before, File.ReadAllText(Paths.InstalledFile));
    }

    private void AssertNothingChanged(AppsJobStatus status)
    {
        Assert.Equal(AppsJobStates.Failed, status.State);
        Assert.Equal(AppsSentences.CouldNotInstall, status.Message);
        Assert.Equal("Couldn't finish installing Retro Games. Nothing on your box changed. Try again.", status.Message);
        Assert.False(Directory.Exists(Paths.StagingDir));
        Assert.False(Directory.Exists(Paths.CoresDir));
        Assert.Empty(InstalledStore.Read(Paths).Where(a => a.Commit == TestCatalog.Commit));
    }

    [Fact]
    public async Task Offline_refuses_with_its_sentence_and_changes_nothing()
    {
        System.Online = false;
        var result = await NewCore().StartInstallAsync("games");
        Assert.False(result.Ok);
        Assert.Equal(AppsCodes.Offline, result.Code);
        Assert.Equal("Can't install right now. This needs a network connection.", result.Message);
        Assert.Empty(System.Calls);
        Assert.False(Directory.Exists(Paths.StagingDir));
    }

    [Fact]
    public async Task The_games_online_check_still_tries_the_cores_host_then_flathub_on_443()
    {
        var core = NewCore();
        await core.StartInstallAsync("games");
        await core.Work;
        var check = Assert.Single(System.OnlineChecks);
        Assert.Equal(2, check.Count);
        Assert.Equal(443, check[0].Port);
        Assert.Equal(("dl.flathub.org", 443), check[1]);
    }

    [Fact]
    public async Task A_full_disk_refuses_with_its_sentence()
    {
        System.Free = 5L * 1024 * 1024 * 1024;
        var result = await NewCore().StartInstallAsync("games");
        Assert.False(result.Ok);
        Assert.Equal(AppsCodes.Space, result.Code);
        Assert.Equal("Not enough room. Retro Games needs about 3 GB free.", result.Message);
        Assert.Empty(System.Calls);
    }

    [Fact]
    public async Task Another_kind_of_cpu_is_refused()
    {
        System.Arch = "aarch64";
        var result = await NewCore().StartInstallAsync("games");
        Assert.False(result.Ok);
        Assert.Equal(AppsCodes.Arch, result.Code);
        Assert.Equal("Retro Games works on PCs for now.", result.Message);
    }

    [Fact]
    public async Task Only_one_job_runs_at_a_time()
    {
        var gate = new ManualResetEventSlim();
        System.OnRun = line =>
        {
            if (line.Contains(" install "))
            {
                gate.Wait(TimeSpan.FromSeconds(10));
            }
        };
        var core = NewCore();
        Assert.True((await core.StartInstallAsync("games")).Ok);
        var second = await core.StartInstallAsync("games");
        Assert.Equal(AppsCodes.Busy, second.Code);
        Assert.Equal(AppsCodes.Busy, core.StartRemove("games").Code);
        gate.Set();
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        // And the next one can start.
        Assert.True(core.StartRemove("games").Ok);
        await core.Work;
    }

    [Fact]
    public async Task Staging_is_swept_when_the_helper_starts()
    {
        Directory.CreateDirectory(Path.Combine(Paths.StagingDir, "cores"));
        File.WriteAllText(Path.Combine(Paths.StagingDir, "cores.7z"), "half");
        NewCore().SweepStaging();
        Assert.False(Directory.Exists(Paths.StagingDir));
    }

    [Fact]
    public async Task The_log_has_step_names_and_exit_codes_only()
    {
        await RunInstall(NewCore());
        lock (Log)
        {
            Assert.NotEmpty(Log);
            Assert.All(Log, line =>
            {
                Assert.StartsWith("couchbox-apps: ", line);
                Assert.DoesNotContain(Tmp.FullName, line);
                Assert.DoesNotContain("https://", line);
            });
        }
    }
}

public class AppsRemoveTests : AppsTestBase
{
    private async Task Install()
    {
        var core = NewCore();
        Assert.True((await core.StartInstallAsync("games")).Ok);
        await core.Work;
        Assert.True(InstalledStore.IsInstalled(Paths, "games"));
    }

    [Fact]
    public async Task Remove_drops_the_entry_first_then_uninstalls_then_deletes_the_cores_and_keeps_the_saves()
    {
        await Install();
        File.WriteAllText(Path.Combine(Paths.SavesDir, "zelda.srm"), "save");
        Directory.CreateDirectory(Paths.ConfigDir);
        File.WriteAllText(Path.Combine(Paths.ConfigDir, "roms.json"), "{}");
        var entryAtUninstall = new List<bool>();
        System.OnRun = line =>
        {
            if (line.Contains("uninstall"))
            {
                entryAtUninstall.Add(InstalledStore.IsInstalled(Paths, "games"));
            }
        };

        var core = NewCore();
        Assert.True(core.StartRemove("games").Ok);
        await core.Work;

        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Equal([false, false], entryAtUninstall);
        Assert.False(InstalledStore.IsInstalled(Paths, "games"));
        Assert.False(System.FlatpakInstalled);
        Assert.False(Directory.Exists(Paths.CoresDir));
        // The Games settings go with the app (the folder stays: the launcher user couldn't make it again); saves stay.
        Assert.False(File.Exists(Path.Combine(Paths.ConfigDir, "roms.json")));
        Assert.Equal("save", File.ReadAllText(Path.Combine(Paths.SavesDir, "zelda.srm")));
        Assert.Contains(System.Calls, c => c.EndsWith("uninstall -y --noninteractive --unused", StringComparison.Ordinal));
        // Nothing here ever goes near a network folder.
        Assert.DoesNotContain(System.Calls, c => c.Contains("shares") || c.Contains("umount"));
    }

    [Fact]
    public async Task A_failed_uninstall_says_so_and_the_tile_stays_gone()
    {
        await Install();
        System.OnRun = line =>
        {
            if (line.Contains("uninstall -y --noninteractive org"))
            {
                throw new IOException("disk went away");
            }
        };
        var core = NewCore();
        core.StartRemove("games");
        await core.Work;
        Assert.Equal(AppsJobStates.Failed, core.Status.State);
        Assert.Equal(AppsSentences.CouldNotRemove, core.Status.Message);
        Assert.False(InstalledStore.IsInstalled(Paths, "games"));
    }

    [Fact]
    public async Task Remove_refuses_anything_but_games()
    {
        Assert.Equal(AppsCodes.Invalid, NewCore().StartRemove("plex").Code);
        Assert.Equal(AppsCodes.Invalid, NewCore().StartRemove("../games").Code);
    }
}
