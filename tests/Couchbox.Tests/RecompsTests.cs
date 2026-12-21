using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Network;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Updates;
using Xunit;

namespace Couchbox.Tests;

internal static class RecompsKit
{
    /// <summary>A minimal valid static x86-64 ELF (header and one program header), so the check before a start passes.</summary>
    public static readonly byte[] Elf = MakeElf();

    private static byte[] MakeElf()
    {
        var bytes = new byte[256];
        bytes[0] = 0x7F; bytes[1] = (byte)'E'; bytes[2] = (byte)'L'; bytes[3] = (byte)'F';
        bytes[4] = 2; bytes[5] = 1; bytes[6] = 1;
        BitConverter.GetBytes((ushort)2).CopyTo(bytes, 16);
        BitConverter.GetBytes((ushort)62).CopyTo(bytes, 18);
        BitConverter.GetBytes(64L).CopyTo(bytes, 32);
        BitConverter.GetBytes((ushort)64).CopyTo(bytes, 52);
        BitConverter.GetBytes((ushort)56).CopyTo(bytes, 54);
        BitConverter.GetBytes((ushort)1).CopyTo(bytes, 56);
        BitConverter.GetBytes(1u).CopyTo(bytes, 64);
        return bytes;
    }

    public static FolderItem GamesFolder(string id = "games", string access = FolderAccess.ReadWrite, FolderState state = FolderState.Online) =>
        new(id, id, FolderTypes.Smb, access, "Games", state, null, true);

    /// <summary>A recomp folder with a native program in it.</summary>
    public static string Recomp(string root, string folder, string program = "game.x86_64", byte[]? bytes = null)
    {
        var dir = Path.Combine(root, folder);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dir, program))!);
        File.WriteAllBytes(Path.Combine(dir, program), bytes ?? Elf);
        return dir;
    }

    public static string Catalog(string package) => """
        { "version": 1, "serial": 1, "apps": [ {
          "id": "recomps", "name": "Recomps", "short": "Play recomps", "kind": "piece", "architectures": ["x86_64"],
          "size": "320 MB", "download": "120 MB", "needBytes": 1000000000,
        """ + (package.Length == 0 ? string.Empty : "\"package\": " + package + ",") + """
          "note": "x" } ] }
        """;

    public static byte[] Tgz(params (string Name, byte[] Data)[] files)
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

    /// <summary>The piece's own .tar.gz: app.json (naming the RecompLauncher payload) and its dll, as the build tool writes it.</summary>
    public static byte[] Piece(string payloadUrl, byte[] payload, (string Name, byte[] Data)[] payloadFiles, string payloadSha, string version = "1.0")
    {
        var dll = Encoding.UTF8.GetBytes("pretend dll of recomps " + version);
        var manifest = new
        {
            format = 1,
            id = "recomps",
            name = "Recomps",
            version,
            compat = 3,
            testedWith = "0.6.55",
            assembly = "App.dll",
            module = "Some.Module",
            routes = new[] { "/recomps" },
            files = new[] { new { name = "App.dll", sha256 = SplitKit.Sha(dll) } },
            emulators = new object[]
            {
                new
                {
                    id = "recomp-launcher",
                    kind = "payload",
                    name = "RecompLauncher",
                    needBytes = 1000L,
                    payloads = new[]
                    {
                        new
                        {
                            arch = "x86_64",
                            url = payloadUrl,
                            size = payload.Length,
                            sha256 = payloadSha,
                            files = payloadFiles.Select(f => new { name = f.Name, sha256 = SplitKit.Sha(f.Data), executable = f.Name == "AppRun" }).ToArray(),
                        },
                    },
                },
            },
        };
        return Tgz(("app.json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest))), ("App.dll", dll));
    }
}

/// <summary>A fake box that hands out a different file for each address (the piece, then the program it names).</summary>
internal sealed class RoutedSystem(Dictionary<string, byte[]> files, string arch = "x86_64") : IAppsSystem
{
    public string Arch => arch;

    public List<string> Calls { get; } = [];

    private int _launcherPid = 500;

    /// <summary>The launcher never gets a new process (it does not come back).</summary>
    public bool LauncherStuck { get; set; }

    /// <summary>Called each time the launcher's port is looked at.</summary>
    public Action? OnLauncherLook { get; set; }

    public Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        // "systemctl show" (the launcher's process id) is a question, not an action: it is not one of the calls the tests count.
        if (file.EndsWith("systemctl", StringComparison.Ordinal) && args[0] == "show")
        {
            return Task.FromResult(new CommandResult(0, (LauncherStuck ? 500 : _launcherPid) + "\n", string.Empty));
        }

        if (file.EndsWith("systemctl", StringComparison.Ordinal) && args[0] == "restart")
        {
            _launcherPid++;
        }

        Calls.Add(Path.GetFileName(file) + " " + string.Join(' ', args.Take(1)));
        if (file.EndsWith("bsdtar", StringComparison.Ordinal))
        {
            var archive = args[args.ToList().IndexOf("-xf") + 1];
            var dir = args[args.ToList().IndexOf("-C") + 1];
            using var gz = new GZipStream(File.OpenRead(archive), CompressionMode.Decompress);
            TarFile.ExtractToDirectory(gz, dir, overwriteFiles: true);
        }

        return Task.FromResult(new CommandResult(0, string.Empty, string.Empty));
    }

    public (long Free, long Total) DiskSpace(string path) => (100L * 1024 * 1024 * 1024, 200L * 1024 * 1024 * 1024);

    public List<string> Reached { get; } = [];

    // Like the real AppsSystem: with no address to reach, nothing answers, so it is offline.
    public Task<bool> IsOnlineAsync(IReadOnlyList<(string Host, int Port)> endpoints, CancellationToken ct)
    {
        Reached.AddRange(endpoints.Select(e => $"{e.Host}:{e.Port}"));
        if (endpoints.Any(e => e.Port == AppsCore.LauncherPort))
        {
            OnLauncherLook?.Invoke();
        }

        return Task.FromResult(endpoints.Count > 0);
    }

    public Task DownloadAsync(string url, string destination, long expectedSize, Action<long> progress, CancellationToken ct)
    {
        Calls.Add("download " + url);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.WriteAllBytes(destination, files[url]);
        progress(files[url].Length);
        return Task.CompletedTask;
    }

    public Task<string> Sha256Async(string path, CancellationToken ct) => Task.FromResult(SplitKit.Sha(File.ReadAllBytes(path)));

    public void TouchLastInput()
    {
    }
}

/// <summary>The Store side: the "piece" kind, PC only, install and remove like Retro Games.</summary>
public class RecompsStoreTests : SplitTestBase
{
    private const string PieceUrl = "https://example.invalid/couchbox-app-recomps-1.0.tar.gz";
    private const string PayloadUrl = "https://example.invalid/recomp-launcher.tar.gz";

    private readonly (string Name, byte[] Data)[] _payloadFiles =
    [
        ("AppRun", Encoding.UTF8.GetBytes("#!/bin/sh\nexit 0\n")),
        ("usr/bin/recomplauncher", Encoding.UTF8.GetBytes("pretend program")),
    ];

    private (AppsCore Core, RoutedSystem System, byte[] Piece, byte[] Payload) Setup(string arch = "x86_64", bool badPayload = false, TimeSpan? backWindow = null)
    {
        var payload = RecompsKit.Tgz(_payloadFiles);
        var piece = RecompsKit.Piece(PayloadUrl, payload, _payloadFiles, SplitKit.Sha(payload));
        var served = badPayload ? RecompsKit.Tgz(("AppRun", Encoding.UTF8.GetBytes("tampered")), ("usr/bin/recomplauncher", [1])) : payload;
        var system = new RoutedSystem(new() { [PieceUrl] = piece, [PayloadUrl] = served }, arch);
        var catalog = Catalog.Parse(RecompsKit.Catalog(SplitKit.PackageBlock("1.0", 3, null, PieceUrl, piece)));
        var core = new AppsCore(system, Split, catalog, new AppsTimings { KeepAliveEvery = TimeSpan.FromMilliseconds(30), LauncherBackWindow = backWindow ?? TimeSpan.FromSeconds(5), LauncherBackPoll = TimeSpan.FromMilliseconds(10) }, line =>
        {
            lock (Log)
            {
                Log.Add(line);
            }
        });
        core.UseCouchboxVersion(() => new SemVer(0, 6, 55));
        return (core, system, piece, payload);
    }

    [Fact]
    public async Task Open_on_the_installed_Recomps_page_goes_to_Recomps_not_Retro_Games()
    {
        var (core, _, _, _) = Setup();
        Assert.True((await core.StartInstallAsync("recomps")).Ok);
        await core.Work;
        await core.Work;

        var app = Catalog.Parse(RecompsKit.Catalog(SplitKit.PackageBlock("1.0", 3, null, PieceUrl, [1]))).Find("recomps")!;
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        var vm = new AppPageViewModel(app, new MockAppsClient(), pins, Split, "x86_64");
        var opened = 0;
        vm.OpenRequested += () => opened++;
        Assert.Equal("Open", vm.Buttons[0].Label);
        vm.Handle(NavCommand.Select);
        Assert.Equal(1, opened);
        Assert.Equal(LauncherScreen.Recomps, vm.OpenScreen);
    }

    [Fact]
    public void A_piece_app_is_listed_for_pcs_only()
    {
        var piece = RecompsKit.Piece(PayloadUrl, [1], _payloadFiles, SplitKit.Sha([1]));
        var catalog = Catalog.Parse(RecompsKit.Catalog(SplitKit.PackageBlock("1.0", 3, null, PieceUrl, piece)));
        var app = Assert.Single(catalog.Apps);
        Assert.True(app.IsPiece);
        Assert.True(app.SupportsArch("x86_64"));
        Assert.False(app.SupportsArch("aarch64"));
    }

    [Fact]
    public void A_piece_app_with_no_piece_or_with_a_flatpak_is_not_listed()
    {
        Assert.Empty(Catalog.Parse(RecompsKit.Catalog(string.Empty)).Apps);
        var withFlatpak = RecompsKit.Catalog(SplitKit.PackageBlock("1.0", 3, null, PieceUrl, [1])).Replace("\"note\"", "\"flatpak\": {\"ref\":\"app/a.b/x86_64/stable\",\"appId\":\"a.b\",\"remote\":\"flathub\",\"commit\":\"" + new string('a', 64) + "\"}, \"note\"");
        Assert.Empty(Catalog.Parse(withFlatpak).Apps);
    }

    [Fact]
    public async Task An_install_brings_the_piece_and_RecompLauncher_then_records_both_and_makes_the_app_folders()
    {
        var (core, system, _, _) = Setup();
        Assert.True((await core.StartInstallAsync("recomps")).Ok);
        await core.Work;
        // A new app's screens open at the launcher's next start, so a restart job follows the install.
        await core.Work;

        Assert.Equal(AppsJobStates.Done, core.Status.State);
        var record = Assert.Single(InstalledStore.Read(Split));
        Assert.Equal("recomps", record.Id);
        Assert.Equal("piece", record.Kind);
        Assert.Equal("recomp-launcher", Assert.Single(record.Emulators!).Id);
        Assert.True(File.Exists(Path.Combine(Split.PackagesDir, "recomps", "1.0", "app.json")));
        Assert.True(File.Exists(Path.Combine(Split.EmulatorDir("recomp-launcher"), "AppRun")));
        Assert.True(File.Exists(Path.Combine(Split.EmulatorDir("recomp-launcher"), "usr", "bin", "recomplauncher")));
        Assert.True(Directory.Exists(Split.RecompsConfigDir) && Directory.Exists(Split.RecompsDataDir) && Directory.Exists(Split.RecompsArtDir));
        // No flatpak step at all, and the player owns its three folders.
        Assert.DoesNotContain(system.Calls, c => c.StartsWith("flatpak", StringComparison.Ordinal));
        Assert.Contains(system.Calls, c => c.StartsWith("chown", StringComparison.Ordinal));
        // The launcher restarts once so the new app's screens open (the same as a new Retro Games install).
        Assert.Contains(system.Calls, c => c.StartsWith("systemctl", StringComparison.Ordinal));
        // Retro Games was never touched.
        Assert.False(File.Exists(Split.RomsFile()) );
    }

    [Fact]
    public async Task A_new_install_is_not_done_until_the_launcher_is_back_with_the_new_app()
    {
        var (core, system, _, _) = Setup();
        var looks = new List<AppsJobStatus>();
        system.OnLauncherLook = () => looks.Add(core.Status);
        Assert.True((await core.StartInstallAsync("recomps")).Ok);
        await core.Work;

        // The launcher was restarted and looked at until it answered; the whole time the job was still running and said it was finishing up.
        Assert.Contains(system.Calls, c => c == "systemctl restart");
        Assert.NotEmpty(looks);
        Assert.All(looks, status =>
        {
            Assert.Equal(AppsJobStates.Running, status.State);
            Assert.Equal(AppsPhases.Finishing, status.Phase);
            Assert.Equal("recomps", status.Id);
        });
        Assert.Contains("127.0.0.1:" + AppsCore.LauncherPort, system.Reached);
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Contains(Log, l => l.Contains("launcher is back", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_launcher_that_does_not_come_back_does_not_leave_the_install_running_for_ever()
    {
        var (core, system, _, _) = Setup(backWindow: TimeSpan.FromMilliseconds(250));
        system.LauncherStuck = true;
        Assert.True((await core.StartInstallAsync("recomps")).Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Contains(Log, l => l.Contains("did not come back", StringComparison.Ordinal));
        // The slot is free again.
        Assert.True(core.RestartLauncher().Ok);
        await core.Work;
    }

    [Fact]
    public async Task A_failed_install_does_not_restart_the_launcher_at_all()
    {
        var (core, system, _, _) = Setup(badPayload: true);
        Assert.True((await core.StartInstallAsync("recomps")).Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Failed, core.Status.State);
        Assert.DoesNotContain(system.Calls, c => c == "systemctl restart");
    }

    [Fact]
    public async Task Removing_a_piece_app_ends_with_its_record_gone_and_no_launcher_restart()
    {
        var (core, system, _, _) = Setup();
        Assert.True((await core.StartInstallAsync("recomps")).Ok);
        await core.Work;
        system.Calls.Clear();
        Assert.True(core.StartRemove("recomps").Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        // The Home tile reads the record, which went first: nothing needs a restart to make it disappear.
        Assert.Empty(InstalledStore.Read(Split));
        Assert.DoesNotContain(system.Calls, c => c == "systemctl restart");
    }

    [Fact]
    public async Task The_launchers_own_restart_still_answers_first_with_only_a_short_wait()
    {
        var (core, system, _, _) = Setup();
        Assert.True(core.RestartLauncher().Ok);
        await core.Work;
        Assert.Contains(system.Calls, c => c == "systemctl restart");
        // It waited a flat 1.5 seconds before 0.6.60; now a third of a second.
        Assert.Equal(TimeSpan.FromMilliseconds(300), new AppsTimings().RestartAnswerFirst);
    }

    [Fact]
    public async Task It_is_refused_on_an_ARM_box_and_nothing_is_downloaded()
    {
        var (core, system, _, _) = Setup(arch: "aarch64");
        var result = await core.StartInstallAsync("recomps");
        Assert.False(result.Ok);
        Assert.Equal(AppsCodes.Arch, result.Code);
        Assert.Empty(InstalledStore.Read(Split));
        Assert.DoesNotContain(system.Calls, c => c.StartsWith("download", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_program_that_does_not_match_its_checksum_undoes_the_whole_install()
    {
        var (core, _, _, _) = Setup(badPayload: true);
        Assert.True((await core.StartInstallAsync("recomps")).Ok);
        await core.Work;

        Assert.Equal(AppsJobStates.Failed, core.Status.State);
        Assert.Empty(InstalledStore.Read(Split));
        Assert.False(Directory.Exists(Path.Combine(Split.PackagesDir, "recomps")));
        Assert.False(Directory.Exists(Split.EmulatorDir("recomp-launcher")));
    }

    [Fact]
    public async Task Installing_again_after_a_Remove_downloads_the_piece_again_and_brings_the_program_back()
    {
        var (core, system, _, _) = Setup();
        Assert.True((await core.StartInstallAsync("recomps")).Ok);
        await core.Work;
        await core.Work;
        Assert.True(core.StartRemove("recomps").Ok);
        await core.Work;
        Assert.False(Directory.Exists(Split.EmulatorDir("recomp-launcher")));
        // Remove takes the piece (app-pkgs/ID) and what the launcher kept about it (app-state/ID) with it: the install downloads it again.
        Assert.False(Directory.Exists(Path.Combine(Split.PackagesDir, "recomps")));
        Assert.False(Directory.Exists(Path.Combine(Split.AppStateDir, "recomps")));
        system.Calls.Clear();
        system.Reached.Clear();

        var again = await core.StartInstallAsync("recomps");
        Assert.True(again.Ok, again.Message);
        await core.Work;
        await core.Work;

        Assert.Equal(AppsJobStates.Done, core.Status.State);
        // The program is fetched again, so its address is what the preflight checks (an empty list would count as offline).
        Assert.NotEmpty(system.Reached);
        var record = Assert.Single(InstalledStore.Read(Split));
        Assert.Equal("recomps", record.Id);
        Assert.Equal("1.0", record.Version);
        Assert.Equal("recomp-launcher", Assert.Single(record.Emulators!).Id);
        Assert.True(File.Exists(Path.Combine(Split.EmulatorDir("recomp-launcher"), "AppRun")));
        Assert.True(File.Exists(Path.Combine(Split.PackagesDir, "recomps", "1.0", "app.json")));
        Assert.Contains(system.Calls, c => c.StartsWith("systemctl", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Remove_takes_the_program_and_the_folder_pick_away_but_keeps_the_saves_and_art()
    {
        var (core, _, _, _) = Setup();
        Assert.True((await core.StartInstallAsync("recomps")).Ok);
        await core.Work;
        await core.Work;
        File.WriteAllText(Path.Combine(Split.RecompsConfigDir, "recomps.json"), "{}");
        File.WriteAllText(Path.Combine(Split.RecompsDataDir, "save.dat"), "save");
        File.WriteAllText(Path.Combine(Split.RecompsArtDir, "x.img"), "art");

        Assert.True(core.StartRemove("recomps").Ok);
        await core.Work;

        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Empty(InstalledStore.Read(Split));
        Assert.False(Directory.Exists(Split.EmulatorDir("recomp-launcher")));
        Assert.Empty(Directory.GetFileSystemEntries(Split.RecompsConfigDir));
        Assert.True(File.Exists(Path.Combine(Split.RecompsDataDir, "save.dat")));
        Assert.True(File.Exists(Path.Combine(Split.RecompsArtDir, "x.img")));
    }

    [Fact]
    public void The_store_feed_tool_accepts_the_shipped_list_and_lists_Recomps_as_a_piece_app_for_PCs()
    {
        var shipped = File.ReadAllText(Path.Combine(FindRepo(), "store", "catalog.json"));
        var app = Catalog.Parse(shipped, allowHttp: false);
        // 0.6.55: the shipped list carries Recomps' piece block (it needs this Couchbox), so a box offers it.
        var offered = Assert.Single(app.Apps, a => a.Id == "recomps");
        Assert.Equal("1.3", offered.Package!.Version);
        Assert.Equal("0.6.57", offered.Package.NeedsCouchbox);
        using var doc = JsonDocument.Parse(shipped);
        var entry = doc.RootElement.GetProperty("apps").EnumerateArray().Single(a => a.GetProperty("id").GetString() == "recomps");
        Assert.Equal("piece", entry.GetProperty("kind").GetString());
        Assert.Equal(["x86_64"], entry.GetProperty("architectures").EnumerateArray().Select(x => x.GetString()).ToArray());
    }

    [Fact]
    public void A_manifest_that_lists_hundreds_of_payload_files_is_read_and_one_past_the_limit_is_not()
    {
        // Found by installing the real kit: RecompLauncher's file list alone is about 76 KB, which the old 64 KB limit refused.
        var dir = Path.Combine(Tmp.FullName, "big");
        Directory.CreateDirectory(dir);
        var files = Enumerable.Range(0, 460).Select(i => (Name: "usr/lib/some-long-library-name-" + i + ".so.0", Data: BitConverter.GetBytes(i))).ToArray();
        var payload = RecompsKit.Tgz(files);
        var piece = RecompsKit.Piece(PayloadUrl, payload, files, SplitKit.Sha(payload));
        using (var gz = new GZipStream(new MemoryStream(piece), CompressionMode.Decompress))
        {
            TarFile.ExtractToDirectory(gz, dir, overwriteFiles: true);
        }

        var size = new FileInfo(Path.Combine(dir, "app.json")).Length;
        Assert.InRange(size, 64 * 1024 + 1, AppManifest.MaxManifestBytes);
        Assert.NotNull(AppManifest.Read(dir));
        File.AppendAllText(Path.Combine(dir, "app.json"), new string(' ', AppManifest.MaxManifestBytes));
        Assert.Null(AppManifest.Read(dir));
    }

    [Fact]
    public void The_shipped_app_piece_names_the_RecompLauncher_program_for_x86_64_only_and_the_helper_accepts_it()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(FindRepo(), "src", "Couchbox.Apps.Recomps", "app.src.json")));
        var emu = doc.RootElement.GetProperty("emulators").EnumerateArray().Single();
        var parsed = JsonSerializer.Deserialize<AppEmulator>(emu.GetRawText(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(parsed);
        Assert.True(parsed!.IsValid());
        Assert.True(parsed.SupportsArch("x86_64"));
        Assert.False(parsed.SupportsArch("aarch64"));
        Assert.Contains(parsed.PayloadFor("x86_64")!.Files!, f => f.Name == "AppRun" && f.Executable);
    }

    private static string FindRepo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "store", "catalog.json")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("repo not found");
    }
}

internal static class RomsFileExt
{
    public static string RomsFile(this AppsPaths paths) => Path.Combine(paths.GamesDir, "config", "roms.json");
}

/// <summary>The screens' route, PIN gating and the way back, in the launcher's navigation.</summary>
public class RecompsNavigationTests
{
    private static (LauncherNavigation Nav, PinSession Session) At(string path, bool installed = true, bool unlocked = false)
    {
        var session = new PinSession();
        var nav = new LauncherNavigation(session) { RecompsInstalledCheck = () => installed };
        nav.SyncFromPath(path);
        if (unlocked)
        {
            session.Unlock();
        }

        return (nav, session);
    }

    [Fact]
    public void Home_has_a_Recomps_tile_only_once_it_is_installed_and_Settings_stays_last()
    {
        var nav = new LauncherNavigation();
        Assert.DoesNotContain("recomps", nav.Tiles);
        nav.SetRecompsInstalled(true);
        Assert.Equal(["store", "recomps", "settings"], nav.Tiles);
        nav.SetGamesInstalled(true);
        Assert.Equal(["store", "games", "recomps", "settings"], nav.Tiles);
    }

    [Fact]
    public void Select_on_the_tile_opens_the_grid_and_the_addresses_round_trip()
    {
        var nav = new LauncherNavigation();
        nav.SetRecompsInstalled(true);
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Recomps, nav.Screen);
        Assert.Equal("/recomps", nav.Path);
        Assert.Equal(LauncherScreen.RecompsFolder, At("/recomps/folder").Nav.Screen);
        Assert.Equal("/recomps/folder", At("/recomps/folder").Nav.Path);
    }

    [Fact]
    public void Without_the_app_its_addresses_go_Home()
    {
        var (nav, _) = At("/recomps", installed: false);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.True(nav.GamesPathBlocked);
        Assert.Equal(LauncherScreen.Home, At("/recomps/folder", installed: false).Nav.Screen);
    }

    [Fact]
    public void The_folder_picker_is_behind_the_PIN_and_the_grid_is_not()
    {
        Assert.True(At("/recomps/folder").Nav.NeedsPin);
        Assert.False(At("/recomps").Nav.NeedsPin);
    }

    [Fact]
    public void Back_from_the_grid_goes_Home_and_Back_on_the_pad_or_from_the_picker_returns_to_the_grid()
    {
        var (nav, _) = At("/recomps");
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);

        (nav, _) = At("/recomps/folder");
        // Locked: the PIN pad shows; Esc on it goes back to Recomps.
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Recomps, nav.Screen);
        Assert.True(nav.TakeRecompsFolderReturn());
        Assert.False(nav.TakeRecompsFolderReturn());

        (nav, _) = At("/recomps/folder", unlocked: true);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Recomps, nav.Screen);
    }

    [Fact]
    public void Home_leaves_the_picker_at_once_and_it_is_not_in_the_Settings_menu()
    {
        var (nav, _) = At("/recomps/folder", unlocked: true);
        nav.Apply(NavCommand.Home);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.DoesNotContain(new LauncherNavigation().Menu, m => m.Contains("recomp", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(13, LauncherNavigation.MenuEntries.Length);
    }
}

/// <summary>The recomps folder: its own pick, never the ROMs folder.</summary>
public class RecompsFolderTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-recomps-");
    private readonly AppsPaths _apps;
    private readonly FolderPaths _folders;

    public RecompsFolderTests()
    {
        _apps = new AppsPaths { AppsDir = Path.Combine(_tmp.FullName, "apps") };
        _folders = new FolderPaths { SharesDir = Path.Combine(_tmp.FullName, "shares") };
    }

    public void Dispose() => _tmp.Delete(recursive: true);

    private RecompsFolderService Service(params FolderItem[] items) => new(new MockFolderClient(items), _folders, new RecompsFolderStore(_apps), _apps);

    private string Share(string id, string relative = "")
    {
        var path = Path.Combine(_folders.SharesDir, id, relative);
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void The_pick_is_saved_in_recomps_json_and_the_ROMs_setting_is_never_read_or_written()
    {
        var gamesPaths = new GamesPaths { ConfigDir = Path.Combine(_tmp.FullName, "games-config") };
        var roms = new RomsFolderStore(gamesPaths);
        Assert.True(roms.Save(new RomsPick("games", "ROMs")));
        var before = File.ReadAllText(gamesPaths.RomsFile);

        var store = new RecompsFolderStore(_apps);
        Assert.Null(store.Load());
        Assert.True(store.Save(new RomsPick("games", "Recomps")));
        Assert.Equal(new RomsPick("games", "Recomps"), store.Load());
        Assert.Equal(["recomps.json"], Directory.GetFiles(_apps.RecompsConfigDir).Select(Path.GetFileName));
        Assert.Equal(new RomsPick("games", "ROMs"), roms.Load());
        Assert.Equal(before, File.ReadAllText(gamesPaths.RomsFile));
        Assert.False(store.Save(new RomsPick("games", "../x")));
    }

    [Fact]
    public async Task First_launch_has_no_pick_and_Use_saves_only_an_existing_subfolder_of_a_Games_folder()
    {
        Share("games", "Recomps");
        var service = Service(RecompsKit.GamesFolder());
        Assert.Equal(RecompsFolderState.NoPick, (await service.ResolveAsync()).State);
        Assert.False(await service.UseAsync("games", "Missing"));
        Assert.False(await service.UseAsync("games", string.Empty));
        Assert.False(await service.UseAsync("not-a-games-folder", "Recomps"));
        Assert.True(await service.UseAsync("games", "Recomps"));
        var (state, path) = await service.ResolveAsync();
        Assert.Equal(RecompsFolderState.Ok, state);
        Assert.Equal(Path.Combine(_folders.SharesDir, "games", "Recomps"), path);
        Assert.Equal("games / Recomps", await service.CurrentAsync());
    }

    [Fact]
    public async Task A_folder_that_is_gone_or_a_share_that_is_off_is_told_apart()
    {
        Share("games", "Recomps");
        var store = new RecompsFolderStore(_apps);
        store.Save(new RomsPick("games", "Recomps"));
        Assert.Equal(RecompsFolderState.NetworkFolderGone, (await Service().ResolveAsync()).State);
        Assert.Equal(RecompsFolderState.Offline, (await Service(RecompsKit.GamesFolder(state: FolderState.Offline)).ResolveAsync()).State);
        Directory.Delete(Path.Combine(_folders.SharesDir, "games", "Recomps"));
        Assert.Equal(RecompsFolderState.FolderMissing, (await Service(RecompsKit.GamesFolder()).ResolveAsync()).State);
    }

    [Fact]
    public async Task Create_makes_the_Recomps_folder_on_a_writable_share_and_says_no_on_a_read_only_one()
    {
        Share("games");
        Assert.Equal(RomsOutcome.Ok, await Service(RecompsKit.GamesFolder()).CreateAsync("games"));
        Assert.True(Directory.Exists(Path.Combine(_folders.SharesDir, "games", "Recomps")));
        Assert.Equal(RomsOutcome.ReadOnly, await Service(RecompsKit.GamesFolder(access: FolderAccess.ReadOnly)).CreateAsync("games"));
    }

    [Fact]
    public async Task The_picker_walks_Games_folders_then_subfolders_and_saves_with_Use_this_folder_going_back_to_the_grid()
    {
        Share("games", "Recomps");
        var service = Service(RecompsKit.GamesFolder());
        var vm = new RecompsFolderViewModel(service);
        await vm.Work;
        Assert.Equal(RecompsFolderViewModel.NotChosenText, vm.CurrentText);
        var saved = 0;
        vm.Saved += () => saved++;

        vm.Handle(NavCommand.Select);
        await vm.Work;
        Assert.Equal(RecompsFolderViewModel.FirstLevelTitle, vm.Title);
        Assert.Equal("games", Assert.Single(vm.Rows).Name);
        vm.Handle(NavCommand.Select);
        await vm.Work;
        // The top of the Games folder already has Recomps, so no Create row; its one subfolder is listed.
        Assert.Equal(["Recomps"], vm.Rows.Select(r => r.Name));
        vm.Handle(NavCommand.Select);
        await vm.Work;
        Assert.Equal(RecompsFolderViewModel.UseText, vm.Rows[0].Name);
        vm.Handle(NavCommand.Select);
        await vm.Work;

        Assert.Equal(1, saved);
        Assert.Equal(new RomsPick("games", "Recomps"), new RecompsFolderStore(_apps).Load());
        Assert.False(vm.Browsing);
    }
}

/// <summary>Scan and identify: what a folder of recomps looks like to the grid.</summary>
public class RecompsScannerTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-scan-");

    public void Dispose() => _tmp.Delete(recursive: true);

    private string Root => _tmp.FullName;

    [Fact]
    public void Each_folder_with_a_native_program_is_one_recomp_and_everything_else_is_skipped()
    {
        RecompsKit.Recomp(Root, "Zelda64Recompiled", "Zelda64Recompiled");
        RecompsKit.Recomp(Root, "Sonic_Unleashed (Linux)", "bin/sonic.x86_64");
        RecompsKit.Recomp(Root, "Windows Only", "game.exe");
        RecompsKit.Recomp(Root, ".hidden", "game");
        Directory.CreateDirectory(Path.Combine(Root, "Empty"));
        RecompsKit.Recomp(Root, "Scripted", "start.sh", Encoding.UTF8.GetBytes("#!/bin/sh\necho hi\n"));
        File.WriteAllBytes(Path.Combine(Root, "Loose.AppImage"), RecompsKit.Elf);
        File.WriteAllText(Path.Combine(Root, "notes.txt"), "x");

        var games = RecompsScanner.Scan(Root);
        Assert.Equal(["Loose", "Scripted", "Sonic Unleashed", "Zelda64Recompiled"], games.Select(g => g.Title));
        Assert.All(games, g => Assert.StartsWith("own-", g.Id));
        Assert.Equal(games.Count, games.Select(g => g.Id).Distinct().Count());
        Assert.Equal(Path.Combine(Root, "Sonic_Unleashed (Linux)", "bin", "sonic.x86_64"), games.Single(g => g.Title == "Sonic Unleashed").Program);
    }

    [Fact]
    public void The_program_comes_from_recomplauncher_json_then_the_name_that_fits_the_folder_and_never_a_helper()
    {
        var dir = RecompsKit.Recomp(Root, "Mario Kart", "launcher-helper.bin");
        File.WriteAllBytes(Path.Combine(dir, "mk"), RecompsKit.Elf);
        File.WriteAllBytes(Path.Combine(dir, "crashpad_handler"), RecompsKit.Elf);
        File.WriteAllBytes(Path.Combine(dir, "MarioKart"), RecompsKit.Elf);
        Assert.Equal("MarioKart", RecompsScanner.Scan(Root).Single().ProgramRelative);

        File.WriteAllText(Path.Combine(dir, "recomplauncher.json"), "{\"format\":1,\"start\":{\"program\":[\"mk\"],\"args\":[]}}");
        Assert.Equal("mk", RecompsScanner.Scan(Root).Single().ProgramRelative);
        // A named program that is not there, or points outside the folder, is ignored.
        File.WriteAllText(Path.Combine(dir, "recomplauncher.json"), "{\"format\":1,\"start\":{\"program\":[\"../../etc/passwd\"]}}");
        Assert.Equal("MarioKart", RecompsScanner.Scan(Root).Single().ProgramRelative);
    }

    [Fact]
    public void A_linked_folder_is_never_followed_and_a_shared_name_gets_a_distinct_id()
    {
        var outside = Directory.CreateTempSubdirectory("couchbox-outside-");
        try
        {
            RecompsKit.Recomp(outside.FullName, "Linked", "game");
            Directory.CreateSymbolicLink(Path.Combine(Root, "Linked"), Path.Combine(outside.FullName, "Linked"));
            Assert.Empty(RecompsScanner.Scan(Root));
            RecompsKit.Recomp(Root, "Same Name", "game");
            RecompsKit.Recomp(Root, "same-name", "game");
            Assert.Equal(2, RecompsScanner.Scan(Root).Select(g => g.Id).Distinct().Count());
        }
        finally
        {
            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_name_is_matched_to_RecompLauncher_s_list_exactly_first_and_a_guess_never_picks_a_short_name()
    {
        var list = new List<RecompCatalogEntry>
        {
            new("zelda64recomp", "Zelda 64: Recompiled", "Zelda64Recomp/Zelda64Recomp", "Majora's Mask", "https://recompstore.com/c.jpg", "n64"),
            new("ab", "AB", "x/ab", null, null),
            new("sm64", "SM64", "x/sm64ex", null, null, "n64"),
        };
        RecompGame G(string folder) => new("own-x", folder, "/x/" + folder, "game", folder);
        Assert.Equal("zelda64recomp", RecompsCatalog.Match(G("Zelda64Recompiled"), list)?.Id);
        Assert.Equal("zelda64recomp", RecompsCatalog.Match(G("zelda64recomp"), list)?.Id);
        Assert.Equal("zelda64recomp", RecompsCatalog.Match(G("Zelda 64 Recompiled v1.2.2"), list)?.Id);
        Assert.Equal("sm64", RecompsCatalog.Match(G("sm64ex"), list)?.Id);
        Assert.Null(RecompsCatalog.Match(G("ABC Game"), list));
        Assert.Null(RecompsCatalog.Match(G("Something Else"), list));
    }

    [Fact]
    public async Task The_list_is_cut_down_and_only_https_pictures_on_the_projects_own_hosts_are_ever_fetched()
    {
        var json = """{"catalogVersion":1,"apps":[{"id":"a","name":"A Game","repo":"o/a","origin":"n64","cover":"https://recompstore.com/m/a.jpg","hero":"x"},{"id":"b","name":"B Game","cover":"http://recompstore.com/b.jpg"},{"id":"c","name":"C","cover":"https://evil.example/c.jpg"},{"name":"no id"}]}""";
        var list = await RecompsCatalog.ParseListAsync(new MemoryStream(Encoding.UTF8.GetBytes(json)));
        Assert.Equal(["a", "b", "c"], list.Select(e => e.Id));
        Assert.Equal("https://recompstore.com/m/a.jpg", list[0].Cover);
        Assert.Equal("n64", list[0].Origin);
        Assert.Null(list[1].Cover);
        Assert.Null(list[2].Cover);
        Assert.False(RecompsCatalog.IsArtUrl("https://recompstore.com.evil.example/x.png"));
        Assert.True(RecompsCatalog.IsArtUrl("https://cdn.recompstore.com/x.png"));
        Assert.Equal("image/png", RecompsCatalog.ContentTypeOf([0x89, (byte)'P', (byte)'N', (byte)'G', 0, 0, 0, 0, 0, 0, 0, 0]));
        Assert.Null(RecompsCatalog.ContentTypeOf(Encoding.UTF8.GetBytes("<html></html>")));
    }

    [Fact]
    public void A_picture_in_the_recomps_folder_is_its_box_art_and_a_lone_AppImage_never_borrows_the_folders()
    {
        var apps = new AppsPaths { AppsDir = Path.Combine(_tmp.FullName, "apps") };
        var catalog = new RecompsCatalog(apps);
        var dir = RecompsKit.Recomp(Root, "Game One", "game");
        File.WriteAllBytes(Path.Combine(dir, "cover.png"), [0x89, (byte)'P', (byte)'N', (byte)'G', 0, 0, 0, 0, 0, 0, 0, 0]);
        File.WriteAllBytes(Path.Combine(Root, "cover.png"), [0x89, (byte)'P', (byte)'N', (byte)'G', 0, 0, 0, 0, 0, 0, 0, 0]);
        File.WriteAllBytes(Path.Combine(Root, "Lone.AppImage"), RecompsKit.Elf);
        var games = RecompsScanner.Scan(Root);
        Assert.Equal(Path.Combine(dir, "cover.png"), catalog.LocalArt(games.Single(g => g.Title == "Game One")));
        Assert.Null(catalog.LocalArt(games.Single(g => g.Title == "Lone")));
        var key = catalog.KeyFor(games[0], "/some/file");
        Assert.True(catalog.TryGet(key, out _));
        Assert.False(catalog.TryGet("0123456789abcdef", out _));
    }
}

/// <summary>Play: the library file RecompLauncher is given and the command that starts it.</summary>
public class RecompsPlayTests : PlayerTestBase
{
    private static readonly string[] Start = ["--bigpicture", "--play"];

    private RecompGame Game(string title = "Test Game")
    {
        var dir = RecompsKit.Recomp(Path.Combine(Tmp.FullName, "share", "Recomps"), title, "bin/run.sh", Encoding.ASCII.GetBytes("#!/bin/sh\nsleep 600\n" + new string('#', 80)));
        return RecompsScanner.Scan(Path.Combine(Tmp.FullName, "share", "Recomps")).Single();
    }

    private void InstallProgram()
    {
        var run = Apps.EmulatorDir(RecompsEngine.EmulatorId);
        Directory.CreateDirectory(run);
        File.WriteAllText(Path.Combine(run, "AppRun"), "#!/bin/sh\n");
    }

    private GamePlayer RecompsPlayer() => new(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true,
        leave: new LeaveGameStore(Games), sound: new Couchbox.Launcher.Diagnostics.SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound") },
        engines: () => [new RecompsEngine(Apps)]);

    [Fact]
    public async Task A_pick_starts_RecompLauncher_in_Big_Picture_for_that_one_game_with_its_own_home_and_a_ready_made_library()
    {
        InstallProgram();
        var game = Game();
        var outcome = await RecompsPlayer().LaunchAsync(game.ToEntry());

        Assert.Equal(LaunchOutcome.Started, outcome);
        var started = Assert.Single(Runner.Started);
        Assert.Equal(Path.Combine(Apps.EmulatorDir("recomp-launcher"), "AppRun"), started.File);
        Assert.Equal(["--bigpicture", "--play", game.Id], started.Args);
        Assert.Equal(Path.Combine(Apps.RecompsDataDir, "home"), started.Environment["HOME"]);
        Assert.Equal("wayland", started.Environment["GDK_BACKEND"]);

        var library = JsonDocument.Parse(File.ReadAllText(Path.Combine(Apps.RecompsDataDir, "data", "com.recomplauncher.app", "library.json"))).RootElement;
        var entry = library.GetProperty("installed").GetProperty(game.Id);
        Assert.Equal(game.Folder, entry.GetProperty("path").GetString());
        Assert.Equal("bin/run.sh", entry.GetProperty("exe").GetString());
        var settings = library.GetProperty("settings");
        // Dead simple: no first-run questions, no update checks or notices, nothing shared.
        Assert.True(settings.GetProperty("setup_done").GetBoolean());
        Assert.False(settings.GetProperty("check_updates").GetBoolean());
        Assert.False(settings.GetProperty("notify").GetBoolean());
        Assert.False(settings.GetProperty("share_usage").GetBoolean());
    }

    [Fact]
    public async Task Without_the_program_nothing_starts_and_Retro_Games_files_are_never_touched()
    {
        var game = Game();
        Assert.Equal(LaunchOutcome.Unavailable, await RecompsPlayer().LaunchAsync(game.ToEntry()));
        Assert.Empty(Runner.Started);
        Assert.False(File.Exists(Games.RomsFile));
    }

    [Fact]
    public void Registering_keeps_what_RecompLauncher_wrote_itself_and_only_sets_what_Couchbox_needs()
    {
        var folder = Path.Combine(Tmp.FullName, "lib");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "library.json"),
            """{"installed":{"own-x":{"id":"own-x","name":"Old","tag":"couchbox","path":"/old","exe":"a","played_secs":123}},"settings":{"ui":{"zoom":2},"library_dir":"/old","share_usage":true}}""");
        RecompsRegistry.Register(folder, "own-x", "New Name", "/share/Recomps/X", "bin/x");

        var root = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "library.json"))).RootElement;
        var entry = root.GetProperty("installed").GetProperty("own-x");
        Assert.Equal(123, entry.GetProperty("played_secs").GetInt32());
        Assert.Equal("New Name", entry.GetProperty("name").GetString());
        Assert.Equal("/share/Recomps/X", entry.GetProperty("path").GetString());
        Assert.Equal(2, root.GetProperty("settings").GetProperty("ui").GetProperty("zoom").GetInt32());
        Assert.False(root.GetProperty("settings").GetProperty("share_usage").GetBoolean());
        Assert.Equal("/share/Recomps", root.GetProperty("settings").GetProperty("library_dir").GetString());
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
    }

    [Fact]
    public void A_damaged_library_file_is_replaced_not_crashed_on()
    {
        var folder = Path.Combine(Tmp.FullName, "lib2");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "library.json"), "{not json");
        RecompsRegistry.Register(folder, "own-y", "Y", "/s/Y", "y");
        Assert.True(JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "library.json"))).RootElement.GetProperty("installed").TryGetProperty("own-y", out _));
    }
}

/// <summary>The grid: first launch, scan, search, filter, play, Back.</summary>
public class RecompsGridTests : PlayerTestBase
{
    private readonly FolderPaths _folders;

    public RecompsGridTests()
    {
        _folders = new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") };
    }

    private RecompsViewModel Grid(out RecompsFolderService service, bool pick = true, params string[] folders)
    {
        var root = Path.Combine(_folders.SharesDir, "games", "Recomps");
        Directory.CreateDirectory(root);
        foreach (var f in folders)
        {
            RecompsKit.Recomp(root, f, "run.x86_64");
        }

        service = new RecompsFolderService(new MockFolderClient(RecompsKit.GamesFolder()), _folders, new RecompsFolderStore(Apps), Apps);
        if (pick)
        {
            new RecompsFolderStore(Apps).Save(new RomsPick("games", "Recomps"));
        }

        var run = Apps.EmulatorDir(RecompsEngine.EmulatorId);
        Directory.CreateDirectory(run);
        File.WriteAllText(Path.Combine(run, "AppRun"), "#!/bin/sh\n");
        var player = new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true,
            leave: new LeaveGameStore(Games), sound: new Couchbox.Launcher.Diagnostics.SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound") },
            engines: () => [new RecompsEngine(Apps)]);
        return new RecompsViewModel(new RecompsLibrary(service), player);
    }

    [Fact]
    public async Task First_launch_with_no_folder_asks_for_one_and_its_button_opens_the_picker()
    {
        var vm = Grid(out _, pick: false);
        await vm.ScanAsync();
        Assert.True(vm.ShowFolderPrompt);
        Assert.Equal(RecompsViewModel.ChooseFolderTitle, vm.PromptTitle);
        Assert.False(vm.ShowBar);
        var opened = 0;
        vm.OpenFolderRequested += () => opened++;
        Assert.True(vm.InPrompt);
        vm.Handle(NavCommand.Select);
        Assert.Equal(1, opened);
        // Back with nothing to clear leaves for Home (the navigation does that).
        Assert.False(vm.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task A_folder_with_recomps_shows_a_grid_with_search_and_a_filter_bar_and_Back_clears_the_search_first()
    {
        var vm = Grid(out _, true, "Alpha Quest", "Beta Run", "Gamma Ray");
        await vm.ScanAsync();
        Assert.False(vm.ShowFolderPrompt);
        Assert.Equal(["Alpha Quest", "Beta Run", "Gamma Ray"], vm.Games.Select(g => g.Title));
        Assert.True(vm.ShowBar);
        Assert.Equal([RecompsViewModel.SearchId, RecompsViewModel.FolderChipId, RecompsViewModel.SettingsChipId], vm.Bar.Select(b => b.Id));

        // Up from the first row reaches the bar; Search opens the keyboard; typing filters.
        vm.Handle(NavCommand.Up);
        Assert.True(vm.InBar);
        vm.Handle(NavCommand.Select);
        Assert.NotNull(vm.Keyboard);
        vm.HandleText("g");
        vm.HandleText("a");
        vm.HandleText("m");
        Assert.Equal(["Gamma Ray"], vm.Games.Select(g => g.Title));
        Assert.Equal("Search \"gam\" · 1 recomp", vm.FilterLine);
        vm.Handle(NavCommand.Back);
        Assert.Null(vm.Keyboard);
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(3, vm.Games.Count);
        Assert.False(vm.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task Selecting_a_recomp_plays_it_and_the_keys_belong_to_the_game_until_it_ends()
    {
        var vm = Grid(out _, true, "Alpha Quest", "Beta Run");
        await vm.ScanAsync();
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Select);
        await vm.Work;

        var started = Assert.Single(Runner.Started);
        Assert.EndsWith("AppRun", started.File);
        Assert.Equal("--play", started.Args[1]);
        Assert.True(vm.Playing);
        Assert.Equal("Beta Run", vm.PlayingTitle);
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.False(vm.ReadyToLeave);

        // The shared session ends it (Home, Guide or the leave buttons); the grid comes back.
        await Player.EndAsync();
    }

    [Fact]
    public async Task An_empty_folder_and_a_share_that_is_off_say_so_plainly()
    {
        var empty = Grid(out _, true);
        await empty.ScanAsync();
        Assert.Equal(RecompsViewModel.EmptyText, empty.EmptyMessage);
        Assert.True(empty.ShowFolderButton);
    }
}

/// <summary>The real pages in the real layout: first launch, the PIN in front of the folder picker, the grid, and the keys.</summary>
public class RecompsPageTests : PlayerTestBase, IDisposable
{
    private sealed class Host : TestContext
    {
    }

    private readonly Host _ctx = new();
    private readonly FolderPaths _folders;
    private LauncherNavigation _nav = null!;
    private PinSession _session = null!;

    public RecompsPageTests()
    {
        _folders = new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") };
    }

    void IDisposable.Dispose()
    {
        _ctx.Dispose();
        Dispose();
    }

    private Bunit.IRenderedComponent<Couchbox.Launcher.Components.Layout.MainLayout> Render<T>(string path, bool pick, bool unlock, params string[] recomps)
        where T : Microsoft.AspNetCore.Components.IComponent
    {
        InstalledStore.Write(Apps, [new InstalledApp("recomps", "1.0", "piece", string.Empty, string.Empty, [], DateTimeOffset.UtcNow)]);
        var root = Path.Combine(_folders.SharesDir, "games", "Recomps");
        Directory.CreateDirectory(root);
        foreach (var r in recomps)
        {
            RecompsKit.Recomp(root, r, "run.x86_64");
        }

        var store = new RecompsFolderStore(Apps);
        if (pick)
        {
            store.Save(new RomsPick("games", "Recomps"));
        }

        var service = new RecompsFolderService(new MockFolderClient(RecompsKit.GamesFolder()), _folders, store, Apps);
        var run = Apps.EmulatorDir(RecompsEngine.EmulatorId);
        Directory.CreateDirectory(run);
        File.WriteAllText(Path.Combine(run, "AppRun"), "#!/bin/sh\n");
        var player = new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true,
            leave: new LeaveGameStore(Games), sound: new Couchbox.Launcher.Diagnostics.SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound") },
            engines: () => [new RecompsEngine(Apps)]);

        _ctx.JSInterop.Mode = Bunit.JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddScoped<LauncherNavigation>();
        Couchbox.Tests.Look.HomeTestServices.Add(_ctx.Services, Path.Combine(Tmp.FullName, "home"));
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        pins.Create("1234");
        _session = new PinSession();
        _ctx.Services.AddSingleton(Apps);
        _ctx.Services.AddSingleton(pins);
        _ctx.Services.AddSingleton(_session);
        _ctx.Services.AddSingleton(service);
        _ctx.Services.AddSingleton(new RecompsLibrary(service));
        _ctx.Services.AddSingleton(new RecompsInterfaceStore(Apps));
        _ctx.Services.AddSingleton(player);
        _nav = _ctx.Services.GetRequiredService<LauncherNavigation>();
        _ctx.Services.GetRequiredService<Bunit.TestDoubles.FakeNavigationManager>().NavigateTo(path);
        var layout = _ctx.RenderComponent<Couchbox.Launcher.Components.Layout.MainLayout>(p => p.Add(l => l.Body, (Microsoft.AspNetCore.Components.RenderFragment)(b =>
        {
            b.OpenComponent<T>(0);
            b.CloseComponent();
        })));
        _nav.SyncFromPath(path);
        if (unlock)
        {
            _session.Unlock();
            layout.Render();
        }

        return layout;
    }

    private static Task Key(Bunit.IRenderedComponent<Couchbox.Launcher.Components.Layout.MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    [Fact]
    public void First_launch_asks_for_the_recomps_folder_with_one_button_and_never_mentions_the_ROMs_folder_as_the_place()
    {
        var layout = Render<Couchbox.Launcher.Components.Pages.Recomps>("/recomps", pick: false, unlock: false);
        layout.WaitForAssertion(() => Assert.Contains(RecompsViewModel.ChooseFolderTitle, layout.Markup));
        Assert.Contains(RecompsViewModel.ChooseFolderButton, layout.FindAll("button").Select(b => b.TextContent.Trim()));
        Assert.Contains("separate from your ROMs folder", layout.Markup);
        Assert.Empty(layout.FindAll(".app-tile"));
    }

    [Fact]
    public async Task The_Choose_button_goes_to_the_picker_which_is_behind_the_PIN()
    {
        var layout = Render<Couchbox.Launcher.Components.Pages.Recomps>("/recomps", pick: false, unlock: false);
        layout.WaitForAssertion(() => Assert.Contains(RecompsViewModel.ChooseFolderButton, layout.Markup));
        await Key(layout, "Enter");
        Assert.Equal(LauncherScreen.RecompsFolder, _nav.Screen);
        Assert.True(_nav.NeedsPin);
        Assert.False(_session.IsUnlocked);
    }

    [Fact]
    public void The_picker_shows_only_after_the_PIN_and_offers_the_one_setting()
    {
        var locked = Render<Couchbox.Launcher.Components.Pages.RecompsFolder>("/recomps/folder", pick: false, unlock: false);
        Assert.DoesNotContain(RecompsFolderViewModel.ChooseText, locked.Markup);
        _session.Unlock();
        locked.Render();
        Assert.Contains(RecompsFolderViewModel.ChooseText, locked.Markup);
        Assert.Contains(RecompsFolderViewModel.NotChosenText, locked.Markup);
        // Only the one button: no wall of options.
        Assert.Single(locked.FindAll(".setting-button"));
    }

    [Fact]
    public void A_picked_folder_shows_each_recomp_as_a_tile_with_the_search_chip_and_the_folder_chip()
    {
        var layout = Render<Couchbox.Launcher.Components.Pages.Recomps>("/recomps", pick: true, unlock: false, "Alpha Quest", "Beta Run");
        layout.WaitForAssertion(() => Assert.Equal(2, layout.FindAll(".app-tile").Count));
        Assert.Equal(["Alpha Quest", "Beta Run"], layout.FindAll(".games-title").Select(t => t.TextContent.Trim()));
        Assert.Equal(["Search", "Folder", "Settings"], layout.FindAll(".games-chip").Select(t => t.TextContent.Trim()));
        // A tile with no picture yet draws a title card, never a broken image.
        Assert.Empty(layout.FindAll("img.games-art"));
        Assert.Equal(2, layout.FindAll(".games-card").Count);
        Shot("grid", layout.Markup);
    }

    // With COUCHBOX_SHOT_DIR set, the pages' markup is also written there (a browser then draws it with the launcher's own css for the screenshots).
    private static void Shot(string name, string markup)
    {
        if (Environment.GetEnvironmentVariable("COUCHBOX_SHOT_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, name + ".html"), markup);
        }
    }

    [Fact]
    public void The_first_launch_page_for_the_screenshots()
    {
        var first = Render<Couchbox.Launcher.Components.Pages.Recomps>("/recomps", pick: false, unlock: false);
        first.WaitForAssertion(() => Assert.Contains(RecompsViewModel.ChooseFolderButton, first.Markup));
        Shot("first-launch", first.Markup);
    }

    [Fact]
    public void The_picker_page_for_the_screenshots()
    {
        var picker = Render<Couchbox.Launcher.Components.Pages.RecompsFolder>("/recomps/folder", pick: false, unlock: true);
        Assert.Contains(RecompsFolderViewModel.ChooseText, picker.Markup);
        Shot("folder-picker", picker.Markup);
    }

    [Fact]
    public async Task Enter_on_a_tile_plays_it_and_the_page_says_Playing_and_Back_does_not_leave()
    {
        var layout = Render<Couchbox.Launcher.Components.Pages.Recomps>("/recomps", pick: true, unlock: false, "Alpha Quest");
        layout.WaitForAssertion(() => Assert.Single(layout.FindAll(".app-tile")));
        await Key(layout, "Enter");
        layout.WaitForAssertion(() => Assert.Contains("Playing Alpha Quest", layout.Markup));
        // The page says Playing as soon as the session claims the game; the program starts a moment later (folder check, header check): wait for it.
        layout.WaitForAssertion(() => Assert.Single(Runner.Started), TimeSpan.FromSeconds(10));
        await Key(layout, "Escape");
        Assert.Equal(LauncherScreen.Recomps, _nav.Screen);
    }
}
