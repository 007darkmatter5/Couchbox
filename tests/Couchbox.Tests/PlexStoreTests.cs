using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Updates;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The Plex entry of the list as the tests use it: games (from <see cref="TestCatalog"/>) and Plex, like the shipped list.</summary>
internal static class PlexKit
{
    public static readonly string Commit = new('b', 64);
    public static readonly string NewCommit = new('c', 64);
    public const string AppId = "tv.plex.PlexHTPC";
    public const string ExtRef = "runtime/org.freedesktop.Platform.VAAPI.Intel/x86_64/23.08";
    public static readonly string ExtCommit = new('e', 64);
    public static readonly string NewExtCommit = new('f', 64);

    public static string Entry(string? commit = null, bool extension = false, string? extCommit = null) => $$"""
        {
          "id": "plex", "name": "Plex", "short": "Watch movies and shows from your Plex server", "kind": "flatpak",
          "architectures": ["x86_64"], "size": "1.5 GB", "download": "770 MB", "needBytes": 2000000000,
          "note": "Sign in once with the code Plex shows on the TV.",
          "flatpak": { "ref": "app/tv.plex.PlexHTPC/x86_64/stable", "appId": "tv.plex.PlexHTPC", "remote": "flathub", "commit": "{{commit ?? Commit}}", "version": "1.70.1"{{(extension ? $$""", "extensions": [ { "ref": "{{ExtRef}}", "commit": "{{extCommit ?? ExtCommit}}" } ]""" : "")}} }
        }
        """;

    public static string Json(string? commit = null, bool games = true, bool extension = false, string? extCommit = null) =>
        games
            ? TestCatalog.Json().Replace("\"apps\": [", "\"apps\": [" + Entry(commit, extension, extCommit) + ",", StringComparison.Ordinal)
            : "{ \"version\": 1, \"apps\": [" + Entry(commit, extension, extCommit) + "] }";

    public static Catalog Build(string? commit = null, bool games = true, bool extension = false, string? extCommit = null) => Catalog.Parse(Json(commit, games, extension, extCommit));

    public static InstalledApp Record(string? commit = null, string? extCommit = null) =>
        new("plex", "1.70.1", "flatpak", "app/tv.plex.PlexHTPC/x86_64/stable", commit ?? Commit, [], DateTimeOffset.UtcNow,
            Extensions: extCommit is null ? null : [new InstalledExtension(ExtRef, extCommit)]);

    public static InstalledApp GamesRecord() =>
        new("games", "1.22.2", "flatpak", "app/org.libretro.RetroArch/x86_64/stable", TestCatalog.Commit, TestCatalog.InstalledCores(), DateTimeOffset.UtcNow);
}

public class PlexCatalogTests
{
    private static string Repo(string relative) => File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    [Fact]
    public void The_shipped_list_has_plex_as_a_plain_flatpak_for_pcs_only()
    {
        var plex = Catalog.Parse(Repo("store/catalog.json")).Find("plex")!;
        Assert.NotNull(plex);
        Assert.Equal(("Plex", "Watch movies and shows from your Plex server", "flatpak"), (plex.Name, plex.Short, plex.Kind));
        Assert.Equal(["x86_64"], plex.Architectures);
        Assert.True(plex.SupportsArch("x86_64"));
        Assert.False(plex.SupportsArch("aarch64"));
        Assert.Equal(("1.5 GB", "770 MB", 2000000000L), (plex.Size, plex.Download, plex.NeedBytes));
        Assert.Equal("Sign in once with the code Plex shows on the TV.", plex.Note);
        Assert.Equal("app/tv.plex.PlexHTPC/x86_64/stable", plex.Flatpak!.Ref);
        Assert.Equal("tv.plex.PlexHTPC", plex.Flatpak.AppId);
        Assert.Equal("flathub", plex.Flatpak.Remote);
        Assert.Equal("fe71a2cc809547a884e8489ebe321ae4536bfad56b1a54221a881af975b52f79", plex.Flatpak.Commit);
        Assert.Equal("1.70.1", plex.Flatpak.Version);
        Assert.Null(plex.Cores);
        Assert.Empty(plex.GameSystems);
    }

    [Fact]
    public void Both_copies_are_byte_identical_and_the_serial_is_twelve()
    {
        Assert.Equal(Repo("store/catalog.json"), Repo("image/mkosi.extra/usr/lib/couchbox/store/catalog.json"));
        Assert.Equal(12, Catalog.Parse(Repo("store/catalog.json")).Serial);
    }

    [Fact]
    public void A_flatpak_without_cores_is_valid_and_games_without_cores_is_not()
    {
        Assert.NotNull(PlexKit.Build(games: false).Find("plex"));
        Assert.Equal(["plex", "games"], PlexKit.Build().Apps.Select(a => a.Id).ToArray());
        var noCores = TestCatalog.Json().Replace("\"cores\":", "\"coresX\":", StringComparison.Ordinal);
        Assert.Empty(Catalog.Parse(noCores).Apps);
    }

    [Theory]
    [InlineData("\"commit\": \"" + "{C}" + "\"", "\"commit\": \"abc\"")]
    [InlineData("\"ref\": \"app/tv.plex.PlexHTPC/x86_64/stable\"", "\"ref\": \"app/other.App/x86_64/stable\"")]
    [InlineData("\"ref\": \"app/tv.plex.PlexHTPC/x86_64/stable\"", "\"ref\": \"runtime/x/x86_64/stable\"")]
    [InlineData("\"remote\": \"flathub\"", "\"remote\": \"\"")]
    [InlineData("\"appId\": \"tv.plex.PlexHTPC\"", "\"appId\": \"\"")]
    public void Plex_is_checked_like_the_flatpak_part_of_games(string from, string to)
    {
        var json = PlexKit.Json(games: false).Replace(from.Replace("{C}", PlexKit.Commit, StringComparison.Ordinal), to, StringComparison.Ordinal);
        Assert.NotEqual(PlexKit.Json(games: false), json);
        Assert.Empty(Catalog.Parse(json).Apps);
    }

    [Fact]
    public void A_flatpak_that_names_systems_or_arcade_still_needs_its_cores()
    {
        var withSystems = PlexKit.Json(games: false).Replace("\"note\":", "\"systems\": [{\"id\":\"x\",\"name\":\"X\",\"extensions\":[\".x\"],\"core\":\"x_libretro.so\"}], \"note\":", StringComparison.Ordinal);
        Assert.Empty(Catalog.Parse(withSystems).Apps);
        var withArcade = PlexKit.Json(games: false).Replace("\"note\":", "\"arcade\": {\"id\":\"arcade\",\"name\":\"Arcade\",\"core\":\"x_libretro.so\"}, \"note\":", StringComparison.Ordinal);
        Assert.Empty(Catalog.Parse(withArcade).Apps);
    }
}

public class PlexAppsCoreTests : AppsTestBase
{
    private async Task<AppsJobStatus> Run(AppsCore core, string id = "plex")
    {
        var started = await core.StartInstallAsync(id);
        Assert.True(started.Ok, started.Message);
        await core.Work;
        return core.Status;
    }

    private AppsCore Core(string? commit = null) => NewCore(PlexKit.Build(commit));

    public PlexAppsCoreTests()
    {
        System.ActiveCommit = PlexKit.Commit;
    }

    private string[] FlatpakCalls() => System.Calls.Where(c => c.StartsWith("/usr/bin/flatpak", StringComparison.Ordinal)).ToArray();

    [Fact]
    public async Task A_good_install_runs_the_games_steps_for_plex_with_its_own_pin_and_writes_installed_json_last()
    {
        string? atUpdate = null;
        System.OnRun = line =>
        {
            if (line.Contains(" update ", StringComparison.Ordinal))
            {
                atUpdate = File.Exists(Paths.InstalledFile) ? "present" : "absent";
            }
        };
        var status = await Run(Core());
        Assert.Equal(AppsJobStates.Done, status.State);
        Assert.Equal("absent", atUpdate);
        Assert.Equal(
            [
                "/usr/bin/flatpak --installation=couchbox info tv.plex.PlexHTPC",
                "/usr/bin/flatpak --installation=couchbox remote-add --if-not-exists flathub /usr/lib/couchbox/store/flathub.flatpakrepo",
                "/usr/bin/flatpak --installation=couchbox install -y --noninteractive flathub app/tv.plex.PlexHTPC/x86_64/stable",
                "/usr/bin/flatpak --installation=couchbox update -y --noninteractive --commit=" + PlexKit.Commit + " tv.plex.PlexHTPC",
                "/usr/bin/flatpak --installation=couchbox info --show-commit tv.plex.PlexHTPC",
            ],
            FlatpakCalls());
        // No cores, no archive, no unpacking, never the RetroArch app.
        Assert.DoesNotContain(System.Calls, c => c.Contains("bsdtar", StringComparison.Ordinal) || c.Contains("org.libretro", StringComparison.Ordinal));
        Assert.False(Directory.Exists(Paths.GamesDir));
        Assert.False(Directory.Exists(Paths.StagingDir));

        var record = Assert.Single(InstalledStore.Read(Paths));
        Assert.Equal(("plex", "1.70.1", "flatpak", "app/tv.plex.PlexHTPC/x86_64/stable", PlexKit.Commit), (record.Id, record.Version, record.Kind, record.Ref, record.Commit));
        Assert.Empty(record.Cores);
    }

    [Fact]
    public async Task The_plex_folder_and_its_home_are_made_for_the_player_with_mode_0700_before_it_is_recorded()
    {
        string? atChown = null;
        System.OnRun = line =>
        {
            if (line.Contains("chown", StringComparison.Ordinal))
            {
                atChown = File.Exists(Paths.InstalledFile) ? "present" : "absent";
            }
        };
        await Run(Core());
        Assert.Equal("absent", atChown);
        Assert.Equal(Path.Combine(Paths.AppsDir, "plex-player"), Paths.PlexDir);
        Assert.Equal(Path.Combine(Paths.AppsDir, "plex-player", "home"), Paths.PlexHomeDir);
        Assert.True(Directory.Exists(Paths.PlexHomeDir));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute, File.GetUnixFileMode(Paths.PlexDir));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Paths.PlexHomeDir));
        Assert.Equal([$"/usr/bin/chown -h couch:couch {Paths.PlexHomeDir}"], System.Calls.Where(c => c.Contains("chown", StringComparison.Ordinal)).ToArray());
        Assert.DoesNotContain(System.Calls, c => c.Contains(Paths.SavesDir, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Existing_real_folders_are_reused_and_the_plex_folder_is_taken_back_for_root()
    {
        Directory.CreateDirectory(Paths.PlexHomeDir);
        File.WriteAllText(Path.Combine(Paths.PlexHomeDir, "keep"), "x");
        var status = await Run(Core());
        Assert.Equal(AppsJobStates.Done, status.State);
        Assert.Equal("x", File.ReadAllText(Path.Combine(Paths.PlexHomeDir, "keep")));
        Assert.Equal(
            [$"/usr/bin/chown -h root:root {Paths.PlexDir}", $"/usr/bin/chown -h couch:couch {Paths.PlexHomeDir}"],
            System.Calls.Where(c => c.Contains("chown", StringComparison.Ordinal)).ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_link_or_a_file_where_a_plex_folder_belongs_fails_the_install_and_undoes_the_flatpak(bool plexDirItself)
    {
        var target = Path.Combine(Tmp.FullName, "elsewhere");
        Directory.CreateDirectory(target);
        if (plexDirItself)
        {
            Directory.CreateDirectory(Paths.AppsDir);
            Directory.CreateSymbolicLink(Paths.PlexDir, target);
        }
        else
        {
            Directory.CreateDirectory(Paths.PlexDir);
            Directory.CreateSymbolicLink(Paths.PlexHomeDir, target);
        }

        var status = await Run(Core());
        Assert.Equal(AppsJobStates.Failed, status.State);
        Assert.Equal("Couldn't finish installing Plex. Nothing on your box changed. Try again.", status.Message);
        Assert.DoesNotContain("elsewhere", status.Message, StringComparison.Ordinal);
        Assert.Empty(InstalledStore.Read(Paths));
        Assert.Contains("/usr/bin/flatpak --installation=couchbox uninstall -y --noninteractive tv.plex.PlexHTPC", FlatpakCalls());
        Assert.DoesNotContain(System.Calls, c => c.Contains("chown", StringComparison.Ordinal) && c.Contains(target, StringComparison.Ordinal));
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    [Fact]
    public async Task A_file_where_the_plex_home_belongs_fails_the_install()
    {
        Directory.CreateDirectory(Paths.PlexDir);
        File.WriteAllText(Paths.PlexHomeDir, "in the way");
        var status = await Run(Core());
        Assert.Equal(AppsJobStates.Failed, status.State);
        Assert.Contains("/usr/bin/flatpak --installation=couchbox uninstall -y --noninteractive tv.plex.PlexHTPC", FlatpakCalls());
    }

    [Fact]
    public async Task Only_flathub_is_checked_for_the_network_and_the_room_is_the_apps_own()
    {
        await Run(Core());
        Assert.Equal([("dl.flathub.org", 443)], Assert.Single(System.OnlineChecks));

        System.OnlineChecks.Clear();
        System.Free = 2_500_000_000;
        System.Total = 16L * 1024 * 1024 * 1024;
        var refused = await NewCore(PlexKit.Build()).StartInstallAsync("plex");
        Assert.False(refused.Ok);
        Assert.Equal(AppsCodes.Space, refused.Code);
        Assert.Equal("Not enough room. Plex needs about 1.5 GB free.", refused.Message);
    }

    [Fact]
    public async Task A_pi_is_refused_with_the_plain_sentence()
    {
        System.Arch = "aarch64";
        var refused = await Core().StartInstallAsync("plex");
        Assert.Equal(AppsCodes.Arch, refused.Code);
        Assert.Equal("Plex isn't available for this box.", refused.Message);
        Assert.Empty(FlatpakCalls());
    }

    [Fact]
    public async Task The_progress_bar_follows_the_apps_own_size_not_the_games_figure()
    {
        var core = Core();
        var best = 0;
        System.OnRun = line =>
        {
            if (line.Contains(" install ", StringComparison.Ordinal))
            {
                // 1.4 GB lands: all of Plex, a bit over half of what Retro Games is measured against.
                System.Free -= 1_400_000_000;
                SpinWait.SpinUntil(() => (best = Math.Max(best, core.Status.Percent)) >= 90, TimeSpan.FromSeconds(20));
            }
        };
        await Run(core);
        Assert.True(best >= 90, "percent " + best);
    }

    [Fact]
    public async Task A_failed_install_is_undone_and_nothing_is_recorded()
    {
        InstalledStore.Write(Paths, [PlexKit.GamesRecord()]);
        System.InstallFails = true;
        var status = await Run(Core());
        Assert.Equal(AppsJobStates.Failed, status.State);
        Assert.Equal("Couldn't finish installing Plex. Nothing on your box changed. Try again.", status.Message);
        Assert.Equal(["games"], InstalledStore.Read(Paths).Select(a => a.Id));
        var calls = FlatpakCalls();
        Assert.Contains("/usr/bin/flatpak --installation=couchbox uninstall -y --noninteractive tv.plex.PlexHTPC", calls);
        Assert.Contains("/usr/bin/flatpak --installation=couchbox uninstall -y --noninteractive --unused", calls);
        Assert.False(Directory.Exists(Paths.PlexDir));
    }

    [Fact]
    public async Task A_version_that_is_not_the_pinned_one_or_a_folder_that_cannot_be_given_away_is_undone()
    {
        System.ActiveCommit = PlexKit.NewCommit;
        var status = await Run(Core());
        Assert.Equal(AppsJobStates.Failed, status.State);
        Assert.Empty(InstalledStore.Read(Paths));
        Assert.Contains("/usr/bin/flatpak --installation=couchbox uninstall -y --noninteractive tv.plex.PlexHTPC", FlatpakCalls());

        System.ClearCalls();
        System.ActiveCommit = PlexKit.Commit;
        System.FlatpakInstalled = false;
        System.ChownFails = true;
        status = await Run(Core());
        Assert.Equal(AppsJobStates.Failed, status.State);
        Assert.Empty(InstalledStore.Read(Paths));
        Assert.Contains("/usr/bin/flatpak --installation=couchbox uninstall -y --noninteractive tv.plex.PlexHTPC", FlatpakCalls());
    }

    [Fact]
    public async Task When_the_static_delta_is_not_there_it_retries_the_plain_way()
    {
        System.DeltaInstallFails = true;
        var status = await Run(Core());
        Assert.Equal(AppsJobStates.Done, status.State);
        Assert.Contains("/usr/bin/flatpak --installation=couchbox install -y --noninteractive --no-static-deltas flathub app/tv.plex.PlexHTPC/x86_64/stable", FlatpakCalls());
    }

    [Fact]
    public async Task Installing_over_an_installed_plex_is_an_update_to_the_new_pin_that_keeps_the_sign_in_and_never_reinstalls()
    {
        InstalledStore.Write(Paths, [PlexKit.GamesRecord(), PlexKit.Record(PlexKit.Commit)]);
        System.FlatpakInstalled = true;
        System.ActiveCommit = PlexKit.NewCommit;
        Directory.CreateDirectory(Path.Combine(Paths.PlexHomeDir, ".var"));
        File.WriteAllText(Path.Combine(Paths.PlexHomeDir, ".var", "signin"), "keep");
        var status = await Run(NewCore(PlexKit.Build(PlexKit.NewCommit)));
        Assert.Equal(AppsJobStates.Done, status.State);
        Assert.DoesNotContain(FlatpakCalls(), c => c.Contains(" install ", StringComparison.Ordinal));
        Assert.Contains("/usr/bin/flatpak --installation=couchbox update -y --noninteractive --commit=" + PlexKit.NewCommit + " tv.plex.PlexHTPC", FlatpakCalls());
        var apps = InstalledStore.Read(Paths);
        Assert.Equal(["games", "plex"], apps.Select(a => a.Id).OrderBy(i => i, StringComparer.Ordinal).ToArray());
        Assert.Equal(PlexKit.NewCommit, apps.Single(a => a.Id == "plex").Commit);
        Assert.Equal(TestCatalog.Commit, apps.Single(a => a.Id == "games").Commit);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(Paths.PlexHomeDir, ".var", "signin")));
    }

    [Fact]
    public async Task A_failed_update_says_updating_and_leaves_the_record_and_the_flatpak_alone()
    {
        InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.Commit)]);
        System.FlatpakInstalled = true;
        System.ActiveCommit = PlexKit.Commit; // the pin never lands
        var status = await Run(NewCore(PlexKit.Build(PlexKit.NewCommit)));
        Assert.Equal(AppsJobStates.Failed, status.State);
        Assert.Equal("Plex update didn't work. Kept the old version.", status.Message);
        Assert.Equal(PlexKit.Commit, Assert.Single(InstalledStore.Read(Paths)).Commit);
        Assert.DoesNotContain(FlatpakCalls(), c => c.Contains(" uninstall ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Remove_takes_the_app_out_but_keeps_the_plex_folder_with_the_sign_in_and_never_touches_games()
    {
        InstalledStore.Write(Paths, [PlexKit.GamesRecord(), PlexKit.Record()]);
        Directory.CreateDirectory(Paths.CoresDir);
        File.WriteAllText(Path.Combine(Paths.CoresDir, "fceumm_libretro.so"), "core");
        Directory.CreateDirectory(Paths.SavesDir);
        File.WriteAllText(Path.Combine(Paths.SavesDir, "a.srm"), "save");
        Directory.CreateDirectory(Paths.ConfigDir);
        File.WriteAllText(Path.Combine(Paths.ConfigDir, "roms.json"), "{}");
        var signIn = Path.Combine(Paths.PlexHomeDir, ".var", "app", PlexKit.AppId, "data", "plex", "plex.ini");
        Directory.CreateDirectory(Path.GetDirectoryName(signIn)!);
        File.WriteAllText(signIn, "token");
        System.FlatpakInstalled = true;

        var core = Core();
        var result = core.StartRemove("plex");
        Assert.True(result.Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);

        Assert.Equal(["games"], InstalledStore.Read(Paths).Select(a => a.Id));
        Assert.Equal(
            [
                "/usr/bin/flatpak --installation=couchbox info tv.plex.PlexHTPC",
                "/usr/bin/flatpak --installation=couchbox uninstall -y --noninteractive tv.plex.PlexHTPC",
                "/usr/bin/flatpak --installation=couchbox uninstall -y --noninteractive --unused",
            ],
            FlatpakCalls());
        Assert.Equal("token", File.ReadAllText(signIn));
        Assert.True(Directory.Exists(Paths.PlexHomeDir));
        Assert.True(File.Exists(Path.Combine(Paths.CoresDir, "fceumm_libretro.so")));
        Assert.True(File.Exists(Path.Combine(Paths.SavesDir, "a.srm")));
        Assert.True(File.Exists(Path.Combine(Paths.ConfigDir, "roms.json")));
    }

    [Fact]
    public async Task A_remove_that_fails_says_so_with_the_apps_name()
    {
        InstalledStore.Write(Paths, [PlexKit.Record()]);
        System.FlatpakInstalled = true;
        var failing = new FailingUninstallSystem(System);
        var failingCore = new AppsCore(failing, Paths, PlexKit.Build(), null, _ => { });
        Assert.True(failingCore.StartRemove("plex").Ok);
        await failingCore.Work;
        Assert.Equal(AppsJobStates.Failed, failingCore.Status.State);
        Assert.Equal("Couldn't finish removing Plex. Try again.", failingCore.Status.Message);
    }

    private sealed class FailingUninstallSystem(FakeAppsSystem inner) : IAppsSystem
    {
        public string Arch => inner.Arch;

        public Task<Couchbox.Launcher.Network.CommandResult> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct) =>
            file.EndsWith("flatpak", StringComparison.Ordinal) && args.Contains("uninstall")
                ? Task.FromResult(new Couchbox.Launcher.Network.CommandResult(1, "", "error"))
                : inner.RunAsync(file, args, timeout, ct);

        public (long Free, long Total) DiskSpace(string path) => inner.DiskSpace(path);

        public Task<bool> IsOnlineAsync(IReadOnlyList<(string Host, int Port)> endpoints, CancellationToken ct) => inner.IsOnlineAsync(endpoints, ct);

        public Task DownloadAsync(string url, string destination, long expectedSize, Action<long> progress, CancellationToken ct) => inner.DownloadAsync(url, destination, expectedSize, progress, ct);

        public Task<string> Sha256Async(string path, CancellationToken ct) => inner.Sha256Async(path, ct);

        public void TouchLastInput() => inner.TouchLastInput();
    }

    [Fact]
    public async Task Games_still_installs_the_old_way_when_plex_is_in_the_same_list()
    {
        var core = NewCore(PlexKit.Build());
        System.ActiveCommit = TestCatalog.Commit;
        var started = await core.StartInstallAsync("games");
        Assert.True(started.Ok, started.Message);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Contains(System.Calls, c => c.Contains("bsdtar", StringComparison.Ordinal));
        Assert.Contains(System.Calls, c => c == "/usr/bin/chown couch:couch " + Paths.SavesDir);
        Assert.False(Directory.Exists(Paths.PlexDir));
        Assert.Equal(["games"], InstalledStore.Read(Paths).Select(a => a.Id));
        Assert.DoesNotContain(FlatpakCalls(), c => c.Contains("tv.plex", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_id_that_is_not_in_the_list_is_still_refused()
    {
        var core = Core();
        Assert.Equal(AppsCodes.Invalid, (await core.StartInstallAsync("nope")).Code);
        Assert.Equal(AppsCodes.Invalid, core.StartRemove("../plex").Code);
    }
}

public class PlexUpdatesTests : AppsTestBase
{
    private static Catalog WithGames => PlexKit.Build(PlexKit.NewCommit);

    [Fact]
    public void A_different_installed_commit_is_a_new_version_and_the_same_one_is_nothing()
    {
        var pending = AppUpdates.Pending(WithGames, [PlexKit.Record(PlexKit.Commit)], "x86_64");
        var one = Assert.Single(pending);
        Assert.Equal(("plex", "Plex", "new version", "Plex: new version"), (one.Id, one.Name, one.Reason, one.Line));
        Assert.Empty(AppUpdates.Pending(WithGames, [PlexKit.Record(PlexKit.NewCommit)], "x86_64"));
        Assert.Empty(AppUpdates.Pending(WithGames, [PlexKit.Record(PlexKit.NewCommit.ToUpperInvariant())], "x86_64"));
    }

    [Fact]
    public void Not_installed_or_on_a_pi_there_is_nothing()
    {
        Assert.Empty(AppUpdates.Pending(WithGames, [], "x86_64"));
        Assert.Empty(AppUpdates.Pending(WithGames, [PlexKit.Record(PlexKit.Commit)], "aarch64"));
    }

    [Fact]
    public void Games_keeps_its_own_reasons_and_texts_and_ignores_the_commit()
    {
        // Every core there: nothing, even though the recorded commit is not the pinned one.
        var current = new InstalledApp("games", "1", "flatpak", "r", "other-commit", TestCatalog.InstalledCores(), DateTimeOffset.UtcNow);
        Assert.Empty(AppUpdates.Pending(WithGames, [current], "x86_64"));
        // A missing core: the old reason.
        var old = current with { Cores = [new("fceumm_libretro.so", TestCatalog.Sha(TestCatalog.Nes))] };
        Assert.Equal("new emulator files", Assert.Single(AppUpdates.Pending(WithGames, [old], "x86_64")).Reason);
        // Both at once: catalog order (games first in the shipped list; here plex is first).
        var both = AppUpdates.Pending(WithGames, [old, PlexKit.Record(PlexKit.Commit)], "x86_64");
        Assert.Equal(["plex", "games"], both.Select(p => p.Id).ToArray());
    }

    [Fact]
    public void The_report_names_plex_for_the_updates_screens()
    {
        InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.Commit)]);
        var report = AppUpdates.Report(new FixedCatalogSource(WithGames), Paths, "x86_64");
        Assert.True(report.AnyInstalled);
        Assert.Equal(["Plex: new version"], report.Pending.Select(p => p.Line).ToArray());
    }

    [Fact]
    public void The_store_page_offers_update_when_the_commit_is_old()
    {
        InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.Commit)]);
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        var page = new AppPageViewModel(WithGames.Find("plex")!, new MockAppsClient(), pins, Paths, "x86_64");
        Assert.True(page.NeedsUpdate);
        Assert.Equal(["Open", "Update", "Settings", "Remove"], page.Buttons.Select(b => b.Label).ToArray());
        InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.NewCommit)]);
        Assert.False(page.NeedsUpdate);
        Assert.Equal(["Open", "Settings", "Remove"], page.Buttons.Select(b => b.Label).ToArray());
    }
}

public class PlexAutoAndUpdateNowTests : AppsTestBase
{
    private readonly FixedCatalogSource _catalog = new(PlexKit.Build(PlexKit.NewCommit));
    private readonly ScriptedApps _client;
    private readonly List<string> _lines = [];
    private bool _plex;

    public PlexAutoAndUpdateNowTests()
    {
        _client = new ScriptedApps(Paths) { OnDone = () => InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.NewCommit)]) };
        InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.Commit)]);
    }

    private AutoAppUpdater Updater() => new(
        _catalog, _client, Paths, () => false, () => false, "x86_64", null, null, _lines.Add,
        poll: TimeSpan.FromMilliseconds(1), jobLimit: TimeSpan.FromSeconds(10), plexRunning: () => _plex);

    [Fact]
    public async Task An_idle_box_updates_plex_with_the_generic_job_and_logs_the_reason()
    {
        Assert.Equal(AutoUpdateCycle.Done, await Updater().RunCycleAsync());
        Assert.Equal(["plex"], _client.Installs);
        Assert.Equal(["couchbox-apps: auto update plex started (new version)", "couchbox-apps: auto update plex done"], _lines);
        Assert.Empty(AppUpdates.Pending(_catalog.Catalog, InstalledStore.Read(Paths), "x86_64"));
    }

    [Fact]
    public async Task While_plex_runs_the_update_waits_logs_once_and_runs_when_it_is_over()
    {
        _plex = true;
        var updater = Updater();
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(AutoUpdateCycle.Deferred, await updater.RunCycleAsync());
        }

        Assert.Empty(_client.Installs);
        Assert.Equal(["couchbox-apps: auto update plex deferred (busy: plex)"], _lines);
        _plex = false;
        Assert.Equal(AutoUpdateCycle.Done, await updater.RunCycleAsync());
        Assert.Equal(["plex"], _client.Installs);
    }

    [Fact]
    public async Task A_pi_does_nothing_for_plex()
    {
        var updater = new AutoAppUpdater(_catalog, _client, Paths, () => false, () => false, "aarch64", null, null, _lines.Add, plexRunning: () => false);
        Assert.Equal(AutoUpdateCycle.Nothing, await updater.RunCycleAsync());
        Assert.Empty(_lines);
    }

    private UpdateService Service(Func<string, bool>? running = null) => new(
        AppUpdateKit.UpdatePaths(Tmp.FullName), new AppUpdateKit.Checker(null), log: _ => { }, apps: _client,
        appReport: () => AppUpdates.Report(_catalog, Paths, "x86_64"),
        appsPoll: TimeSpan.FromMilliseconds(1), appRunning: running);

    [Fact]
    public async Task Update_now_lists_plex_and_runs_the_same_generic_update()
    {
        var service = Service();
        Assert.Equal(["Plex: new version"], service.AppLines);
        await service.CheckAsync();
        Assert.Equal(["Plex: new version"], service.AppLines);
        await service.UpdateNowAsync();
        await service.Work;
        Assert.Equal(["plex"], _client.Installs);
        Assert.Empty(service.AppLines);
    }

    [Fact]
    public async Task Update_now_never_updates_plex_while_it_is_open()
    {
        var service = Service(id => id == "plex" && _plex);
        _plex = true;
        await service.UpdateNowAsync();
        await service.Work;
        Assert.Empty(_client.Installs);
        Assert.Equal(["Plex: new version"], Service().AppLines);
    }
}

public class PlexNavigationTests
{
    [Theory]
    [InlineData(false, false, new[] { "store", "settings" })]
    [InlineData(true, false, new[] { "store", "plex", "settings" })]
    [InlineData(false, true, new[] { "store", "games", "settings" })]
    [InlineData(true, true, new[] { "store", "plex", "games", "settings" })]
    public void The_tiles_are_store_plex_retro_games_settings_with_only_the_installed_ones(bool plex, bool games, string[] expected)
    {
        var nav = new LauncherNavigation();
        nav.SetPlexInstalled(plex);
        nav.SetGamesInstalled(games);
        Assert.Equal(expected, nav.Tiles);
    }

    [Fact]
    public void The_highlight_is_kept_in_range_when_a_tile_goes_away()
    {
        var nav = new LauncherNavigation();
        nav.SetPlexInstalled(true);
        nav.SetGamesInstalled(true);
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Right);
        Assert.Equal("settings", nav.FocusId);
        nav.SetPlexInstalled(false);
        nav.SetGamesInstalled(false);
        Assert.Equal("settings", nav.FocusId);
    }

    [Fact]
    public void Plex_opens_from_its_tile_and_back_goes_home_with_the_tile_highlighted()
    {
        var nav = new LauncherNavigation();
        nav.SetPlexInstalled(true);
        nav.Apply(NavCommand.Right);
        Assert.Equal("plex", nav.FocusId);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Plex, nav.Screen);
        Assert.Equal("/plex", nav.Path);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal("plex", nav.FocusId);
    }

    [Fact]
    public void When_plex_is_over_home_comes_back_on_the_plex_tile_with_an_optional_plain_line()
    {
        var nav = new LauncherNavigation();
        nav.SetPlexInstalled(true);
        nav.SetGamesInstalled(true);
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Select);
        nav.PlexClosed("Plex didn't open. Try again.");
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal("plex", nav.FocusId);
        Assert.Equal("Plex didn't open. Try again.", nav.Notice);

        // Somebody who has already gone elsewhere is not pulled back.
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        nav.PlexClosed(null);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
    }

    [Fact]
    public void Plex_settings_are_behind_the_pin_and_back_returns_to_the_store_page_with_settings_highlighted()
    {
        var pin = new PinSession();
        var nav = new LauncherNavigation(pin);
        nav.SyncFromPath("/plex/settings");
        Assert.Equal(LauncherScreen.PlexSettings, nav.Screen);
        Assert.Equal("/plex/settings", nav.Path);
        Assert.True(nav.NeedsPin);

        // Esc on the PIN pad goes back to Plex's page, not Home.
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.StoreApp, nav.Screen);
        Assert.Equal("/store/plex", nav.Path);
        Assert.True(nav.TakePlexSettingsReturn());
        Assert.False(nav.TakePlexSettingsReturn());
    }

    [Fact]
    public void Back_from_the_settings_rows_goes_to_the_store_page_and_home_goes_home()
    {
        var nav = new LauncherNavigation();
        nav.SyncFromPath("/plex/settings");
        nav.Page = new PlexSettingsPageModel(new AppsPaths(), () => false);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.StoreApp, nav.Screen);
        Assert.Equal("plex", nav.StoreAppId);
        Assert.True(nav.PlexSettingsReturns);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Store, nav.Screen);

        nav.SyncFromPath("/plex/settings");
        nav.Page = new PlexSettingsPageModel(new AppsPaths(), () => false);
        nav.Apply(NavCommand.Home);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    [Theory]
    [InlineData("/plex")]
    [InlineData("/plex/settings")]
    public void Without_plex_its_addresses_go_home_quietly(string path)
    {
        var nav = new LauncherNavigation { PlexInstalledCheck = () => false };
        nav.SyncFromPath(path);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.True(nav.GamesPathBlocked);
        var withPlex = new LauncherNavigation { PlexInstalledCheck = () => true };
        withPlex.SyncFromPath(path);
        Assert.NotEqual(LauncherScreen.Home, withPlex.Screen);
        Assert.False(withPlex.GamesPathBlocked);
    }

    [Fact]
    public void The_settings_menu_has_nothing_new()
    {
        var nav = new LauncherNavigation();
        Assert.Equal(LauncherNavigation.MenuEntries, nav.Menu);
        Assert.DoesNotContain(nav.Menu, id => id.Contains("plex", StringComparison.OrdinalIgnoreCase));
    }
}

public class PlexStorePageTests : AppsTestBase
{
    private readonly PinStore _pins;
    private readonly MockAppsClient _client = new();
    private bool _running;

    public PlexStorePageTests()
    {
        _pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        Assert.True(_pins.Create("1234"));
    }

    private AppPageViewModel Page(string arch = "x86_64") =>
        new(PlexKit.Build().Find("plex")!, _client, _pins, Paths, arch, appRunning: () => _running);

    private static void Digits(AppPageViewModel vm, string digits)
    {
        foreach (var c in digits)
        {
            Assert.True(vm.HandleText(c.ToString()));
        }
    }

    [Fact]
    public void The_details_say_what_plex_needs_and_offer_install()
    {
        var vm = Page();
        Assert.Equal("Plex", vm.Name);
        Assert.Equal("Watch movies and shows from your Plex server", vm.Short);
        Assert.Equal("Needs about 1.5 GB free.", vm.Needs);
        Assert.Equal("About 770 MB to download.", vm.Download);
        Assert.Equal("Sign in once with the code Plex shows on the TV.", vm.Note);
        Assert.Equal(["Install"], vm.Buttons.Select(b => b.Label));
        Assert.False(vm.HasSettings && !vm.Installed && vm.Buttons.Any(b => b.Id == AppPageViewModel.SettingsId));
    }

    [Fact]
    public async Task Install_asks_for_the_pin_and_then_installs_plex()
    {
        var vm = Page();
        vm.Handle(NavCommand.Select);
        Assert.Equal(AppView.Pin, vm.View);
        Assert.Equal("Enter your PIN to install Plex", vm.Pin!.Prompt);
        Digits(vm, "1234");
        await vm.Work;
        Assert.Equal(["plex"], _client.Installed);
        Assert.Equal(AppView.Progress, vm.View);
        Assert.Equal("Installing Plex", vm.Title);
    }

    [Fact]
    public void An_installed_plex_has_open_settings_and_remove_and_a_pending_update_adds_update()
    {
        InstalledStore.Write(Paths, [PlexKit.Record()]);
        Assert.Equal(["Open", "Settings", "Remove"], Page().Buttons.Select(b => b.Label));
        InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.NewCommit)]);
        Assert.Equal(["Open", "Update", "Settings", "Remove"], new AppPageViewModel(PlexKit.Build(PlexKit.Commit).Find("plex")!, _client, _pins, Paths, "x86_64").Buttons.Select(b => b.Label));
    }

    [Fact]
    public void Settings_and_open_raise_their_own_events_and_settings_can_be_highlighted()
    {
        InstalledStore.Write(Paths, [PlexKit.Record()]);
        var vm = Page();
        var opened = 0;
        var settings = 0;
        vm.OpenRequested += () => opened++;
        vm.SettingsRequested += () => settings++;
        vm.Handle(NavCommand.Select);
        Assert.Equal((1, 0), (opened, settings));
        vm.FocusButton(AppPageViewModel.SettingsId);
        Assert.Equal(AppPageViewModel.SettingsId, vm.FocusId);
        vm.Handle(NavCommand.Select);
        Assert.Equal((1, 1), (opened, settings));
        // The page stays where it is: the PIN is asked by the settings screen itself.
        Assert.Equal(AppView.Details, vm.View);
    }

    [Fact]
    public async Task Remove_confirms_says_the_sign_in_stays_asks_for_the_pin_and_removes()
    {
        InstalledStore.Write(Paths, [PlexKit.Record()]);
        var vm = Page();
        vm.Activate(AppPageViewModel.RemoveId);
        Assert.Equal(AppView.Confirm, vm.View);
        Assert.Equal("Remove Plex from this box?", vm.Title);
        Assert.Equal("Your Plex sign-in stays on this box.", vm.ConfirmText);
        Assert.Equal(AppPageViewModel.KeepId, vm.FocusId);
        vm.Activate(AppPageViewModel.ConfirmRemoveId);
        Assert.Equal("Enter your PIN to remove Plex", vm.Pin!.Prompt);
        Digits(vm, "1234");
        await vm.Work;
        Assert.Equal(["plex"], _client.Removed);
    }

    [Fact]
    public async Task Update_asks_for_the_pin_and_an_open_plex_is_never_changed()
    {
        InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.Commit)]);
        var vm = new AppPageViewModel(PlexKit.Build(PlexKit.NewCommit).Find("plex")!, _client, _pins, Paths, "x86_64", appRunning: () => _running);
        vm.Activate(AppPageViewModel.UpdateId);
        Assert.Equal("Enter your PIN to update Plex", vm.Pin!.Prompt);
        _running = true;
        Digits(vm, "1234");
        await vm.Work;
        Assert.Empty(_client.Installed);
        Assert.Equal(AppView.Failed, vm.View);
        Assert.Equal("Plex is open. Close it first, then try again.", vm.FailureText);
    }

    [Fact]
    public void On_a_pi_there_is_nothing_to_press_and_the_store_does_not_list_plex()
    {
        var vm = Page("aarch64");
        Assert.False(vm.Supported);
        Assert.Empty(vm.Buttons);
        Assert.Equal("Plex isn't available for this box.", vm.UnsupportedText);

        var store = new StoreViewModel(PlexKit.Build(), _client, Paths, "aarch64");
        Assert.Equal(["games"], store.Tiles.Select(t => t.Id));
        Assert.Equal(StoreViewModel.NotForThisBox, store.Tiles[0].State);
        var pc = new StoreViewModel(PlexKit.Build(), _client, Paths, "x86_64");
        Assert.Equal(["plex", "games"], pc.Tiles.Select(t => t.Id));
    }

    [Fact]
    public void Games_page_texts_are_unchanged()
    {
        var vm = new AppPageViewModel(TestCatalog.Build().Find("games")!, _client, _pins, Paths, "aarch64");
        Assert.Equal(AppsSentences.PcsOnly, vm.UnsupportedText);
        Assert.False(vm.HasSettings);
        InstalledStore.Write(Paths, [PlexKit.GamesRecord()]);
        Assert.Equal(["Open", "Remove"], new AppPageViewModel(TestCatalog.Build().Find("games")!, _client, _pins, Paths, "x86_64").Buttons.Select(b => b.Label));
    }
}

public class PlexSettingsPageTests : AppsTestBase
{
    private bool _running;

    private PlexSettingsPageModel Model() => new(Paths, () => _running);

    private string Tree => Path.Combine(Paths.PlexHomeDir, ".var", "app", "tv.plex.PlexHTPC");

    private void Seed()
    {
        Directory.CreateDirectory(Path.Combine(Tree, "data", "plex", "Logs"));
        File.WriteAllText(Path.Combine(Tree, "data", "plex", "plex.ini"), "token");
        File.WriteAllText(Path.Combine(Tree, "config.txt"), "x");
        var other = Path.Combine(Paths.PlexHomeDir, ".var", "app", "other.App", "data");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "keep.txt"), "keep");
        File.WriteAllText(Path.Combine(Paths.PlexDir, "note.txt"), "keep");
        File.WriteAllText(Path.Combine(Paths.PlexHomeDir, ".bashrc"), "keep");
    }

    [Fact]
    public void There_are_three_rows_and_signing_out_confirms_first_with_keep_highlighted()
    {
        var m = Model();
        Assert.Equal("Plex settings", PlexSettingsPageModel.Title);
        Assert.Equal(["Updates: Up to date", "Send sound to: Use box default", "Sign out of Plex"], m.Buttons.Select(b => b.Label));
        m.Handle(NavCommand.Down);
        Assert.Equal("sound", m.FocusId);
        m.Handle(NavCommand.Down);
        Assert.Equal("signout", m.FocusId);
        Assert.True(m.Handle(NavCommand.Select));
        Assert.True(m.Confirming);
        Assert.Equal("Sign out of Plex? Plex will ask for a code next time.", PlexSettingsPageModel.ConfirmText);
        Assert.Equal(["Keep", "Sign out of Plex"], m.Buttons.Select(b => b.Label));
        Assert.Equal("keep", m.FocusId);
        // Back and Keep return to the rows (Sign out highlighted) without deleting anything.
        Assert.True(m.Handle(NavCommand.Back));
        Assert.False(m.Confirming);
        Assert.Equal("signout", m.FocusId);
        m.Handle(NavCommand.Select);
        m.Handle(NavCommand.Select);
        Assert.False(m.Confirming);
        Assert.Null(m.Status);
        // Back from the rows is the launcher's.
        Assert.False(m.Handle(NavCommand.Back));
    }

    [Fact]
    public void Signing_out_deletes_only_plexs_saved_data_and_says_so()
    {
        Directory.CreateDirectory(Paths.PlexHomeDir);
        Seed();
        var m = Model();
        m.Handle(NavCommand.Down);
        m.Handle(NavCommand.Down);
        m.Handle(NavCommand.Select);
        m.Handle(NavCommand.Right);
        Assert.Equal("confirm", m.FocusId);
        m.Handle(NavCommand.Select);
        Assert.Equal("Signed out. Plex will ask for a code next time.", m.Status);
        Assert.False(m.Confirming);
        Assert.False(Directory.Exists(Tree));
        Assert.True(File.Exists(Path.Combine(Paths.PlexHomeDir, ".var", "app", "other.App", "data", "keep.txt")));
        Assert.True(File.Exists(Path.Combine(Paths.PlexDir, "note.txt")));
        Assert.True(File.Exists(Path.Combine(Paths.PlexHomeDir, ".bashrc")));
        Assert.True(Directory.Exists(Paths.PlexHomeDir));
    }

    [Fact]
    public void It_is_refused_while_plex_is_running_and_deletes_nothing()
    {
        Directory.CreateDirectory(Paths.PlexHomeDir);
        Seed();
        _running = true;
        var m = Model();
        m.Activate("signout");
        m.Activate("confirm");
        Assert.Equal("Plex is open. Close it first, then try again.", m.Status);
        Assert.True(File.Exists(Path.Combine(Tree, "data", "plex", "plex.ini")));
    }

    [Fact]
    public void Signing_out_with_nothing_saved_still_says_signed_out()
    {
        var m = Model();
        m.Activate("signout");
        m.Activate("confirm");
        Assert.Equal("Signed out. Plex will ask for a code next time.", m.Status);
    }

    [Fact]
    public void A_failed_delete_says_so_and_a_link_is_removed_as_a_link()
    {
        var failing = new PlexSettingsPageModel(Paths, () => false, _ => false);
        failing.Activate("signout");
        failing.Activate("confirm");
        Assert.Equal("Couldn't sign out. Try again.", failing.Status);

        // A link in place of the data folder is removed itself; what it pointed at is untouched.
        Directory.CreateDirectory(Path.Combine(Paths.PlexHomeDir, ".var", "app"));
        var target = Directory.CreateDirectory(Path.Combine(Tmp.FullName, "elsewhere"));
        File.WriteAllText(Path.Combine(target.FullName, "precious"), "x");
        Directory.CreateSymbolicLink(Tree, target.FullName);
        Assert.True(PlexFiles.DeleteSavedData(Paths));
        Assert.False(Directory.Exists(Tree));
        Assert.True(File.Exists(Path.Combine(target.FullName, "precious")));
    }
}

public class PlexUiTests : PlexTestBase
{
    private sealed class Host : TestContext
    {
    }

    private readonly Host _ctx = new();
    private readonly DirectoryInfo _home = Directory.CreateTempSubdirectory("couchbox-plexui-");

    private IRenderedComponent<MainLayout> Render<T>(string path, bool plex, bool games, string? id = null)
        where T : IComponent
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddScoped<LauncherNavigation>();
        var installed = new List<InstalledApp>();
        if (plex)
        {
            installed.Add(PlexKit.Record());
        }

        if (games)
        {
            installed.Add(PlexKit.GamesRecord());
        }

        InstalledStore.Write(Apps, installed);
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        pins.Create("1234");
        Couchbox.Tests.Look.HomeTestServices.Add(_ctx.Services, Path.Combine(_home.FullName, "home"));
        _ctx.Services.AddSingleton(Apps);
        _ctx.Services.AddSingleton(Couchbox.Launcher.Apps.Host.AppRegistry.Empty);
        _ctx.Services.AddSingleton(new Couchbox.Launcher.Apps.Host.AppState(Apps));
        _ctx.Services.AddSingleton(pins);
        _ctx.Services.AddSingleton(new PinSession());
        _ctx.Services.AddSingleton<ICatalogSource>(new FixedCatalogSource(PlexKit.Build()));
        _ctx.Services.AddSingleton<IAppsClient>(new MockAppsClient());
        _ctx.Services.AddSingleton(Player);
        var folders = new MockFolderClient();
        _ctx.Services.AddSingleton<IFolderClient>(folders);
        _ctx.Services.AddSingleton(new GamePlayer(new FakeGameRunner(), new FakeInput(), Games, Apps, Time, _ => { }, TimeSpan.FromHours(1), fileExists: _ => true));
        _ctx.Services.AddSingleton(new GameLibrary(folders, new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") }, Games, () => TestCatalog.Build().Find("games")!.GameSystems));
        _ctx.Services.GetRequiredService<FakeNavigationManager>().NavigateTo(path);
        return _ctx.RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<T>(0);
                if (id is not null)
                {
                    b.AddAttribute(1, "Id", id);
                }

                b.CloseComponent();
            })));
    }

    [Theory]
    [InlineData(false, false, new[] { "Store", "Settings" })]
    [InlineData(true, false, new[] { "Store", "Plex", "Settings" })]
    [InlineData(false, true, new[] { "Store", "Retro Games", "Settings" })]
    [InlineData(true, true, new[] { "Store", "Plex", "Retro Games", "Settings" })]
    public void Home_shows_plex_between_store_and_retro_games_when_installed(bool plex, bool games, string[] tiles)
    {
        Assert.Equal(tiles, Render<Home>("/", plex, games).FindAll(".tile").Select(t => t.TextContent.Trim()));
    }

    [Fact]
    public void The_plex_card_says_opening_plex_and_starts_plex()
    {
        var layout = Render<Plex>("/plex", true, false);
        layout.WaitForAssertion(() => Assert.Equal("Opening Plex…", layout.Find(".app-playing").TextContent.Trim()));
        layout.WaitForAssertion(() => Assert.Single(Runner.Started));
        Assert.True(Player.IsRunning);
        // The card stays while Plex is open.
        layout.WaitForAssertion(() => Assert.Equal("Opening Plex…", layout.Find(".app-playing").TextContent.Trim()));
    }

    [Fact]
    public void A_leave_key_redraws_the_card_without_the_word_Opening()
    {
        var layout = Render<Plex>("/plex", true, false);
        layout.WaitForAssertion(() => Assert.Single(Runner.Started));
        layout.WaitForAssertion(() => Assert.Equal("Opening Plex…", layout.Find(".app-playing").TextContent.Trim()));
        // Someone presses Home: Plex's own exit question is up, so its window is up. The page must be told and draw the card again.
        Input.Press();
        layout.WaitForAssertion(() => Assert.DoesNotContain("Opening", layout.Find(".app-playing").TextContent));
    }

    [Fact]
    public async Task When_plex_ends_the_card_leaves_for_home_on_the_plex_tile()
    {
        var layout = Render<Plex>("/plex", true, false);
        layout.WaitForAssertion(() => Assert.Single(Runner.Started));
        var nav = _ctx.Services.GetRequiredService<LauncherNavigation>();
        nav.SyncFromPath("/plex");
        Runner.Last!.Exit(0);
        await Until(() => !Player.IsRunning);
        layout.WaitForAssertion(() => Assert.Equal(LauncherScreen.Home, nav.Screen));
        Assert.Equal("plex", nav.FocusId);
        Assert.Null(nav.Notice);
    }

    [Fact]
    public async Task A_plex_that_did_not_open_leaves_a_plain_notice_on_home()
    {
        var layout = Render<Plex>("/plex", true, false);
        layout.WaitForAssertion(() => Assert.Single(Runner.Started));
        var nav = _ctx.Services.GetRequiredService<LauncherNavigation>();
        nav.SyncFromPath("/plex");
        Time.Advance(TimeSpan.FromSeconds(1));
        Runner.Last!.Exit(1);
        await Until(() => !Player.IsRunning);
        layout.WaitForAssertion(() => Assert.Equal("Plex didn't open. Try again.", nav.Notice));
        Assert.False(Player.DidNotOpen);
        var home = Render2Home(nav);
        Assert.Contains("Plex didn't open. Try again.", home.Markup);
    }

    private IRenderedComponent<Home> Render2Home(LauncherNavigation nav)
    {
        nav.SetPlexInstalled(true);
        return _ctx.RenderComponent<Home>();
    }

    [Fact]
    public void The_layout_ignores_keys_and_pad_while_plex_runs_and_for_a_second_after()
    {
        var layout = Render<Home>("/", true, false);
        var nav = _ctx.Services.GetRequiredService<LauncherNavigation>();
        Assert.Equal("store", nav.FocusId);
        layout.InvokeAsync(() => layout.Instance.OnKey("ArrowRight", false)).Wait();
        Assert.Equal("plex", nav.FocusId);

        Assert.Equal(PlexOutcome.Started, Player.LaunchAsync().Result);
        foreach (var press in new Func<Task>[]
        {
            () => layout.Instance.OnKey("ArrowRight", false),
            () => layout.Instance.OnKey("ArrowLeft", false),
            () => layout.Instance.OnKey("Escape", false),
            () => layout.Instance.OnPadButton(1),
            () => layout.Instance.OnPadButton(0),
            () => layout.Instance.OnPadButton(8),
            () => layout.Instance.OnPadStick(-1, 0),
            () => layout.Instance.OnText("a"),
            () => layout.Instance.OnMouseAction("left"),
        })
        {
            layout.InvokeAsync(press).Wait();
        }

        Assert.Equal("plex", nav.FocusId);
        Assert.Equal(LauncherScreen.Home, nav.Screen);

        Runner.Last!.Exit(0);
        Until(() => !Player.IsRunning).Wait();
        layout.InvokeAsync(() => layout.Instance.OnKey("ArrowLeft", false)).Wait();
        Assert.Equal("plex", nav.FocusId); // the one second after
        Time.Advance(TimeSpan.FromSeconds(2));
        layout.InvokeAsync(() => layout.Instance.OnKey("ArrowLeft", false)).Wait();
        Assert.Equal("store", nav.FocusId);
    }

    [Fact]
    public void The_store_page_for_plex_shows_its_buttons_and_the_settings_screen_shows_updates_and_sign_out()
    {
        var page = Render<StoreApp>("/store/plex", true, false, id: "plex");
        Assert.Equal(["Open", "Settings", "Remove"], page.FindAll(".settings-buttons .setting-button").Select(b => b.TextContent.Trim()));

        var settings = Render2Settings();
        Assert.Equal(["Updates: Up to date", "Send sound to: Use box default", "Sign out of Plex"], settings.FindAll(".settings-buttons .setting-button").Select(b => b.TextContent.Trim()));
        Assert.Contains("Plex settings", settings.Markup);
    }

    [Fact]
    public void Pressing_the_updates_row_opens_the_plex_updates_screen_which_says_up_to_date()
    {
        var settings = Render2Settings();
        settings.FindAll(".settings-buttons .setting-button")[0].Click();
        Assert.EndsWith("/apps/plex/updates", settings.Services.GetRequiredService<NavigationManager>().Uri);

        InstalledStore.Write(Apps, [PlexKit.Record()]);
        var ctx = new Host();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddScoped<LauncherNavigation>();
        ctx.Services.AddSingleton(Apps);
        ctx.Services.AddSingleton(Player);
        ctx.Services.AddSingleton<ICatalogSource>(new FixedCatalogSource(PlexKit.Build()));
        ctx.Services.AddSingleton(Couchbox.Launcher.Apps.Host.AppRegistry.Empty);
        ctx.Services.AddSingleton(new Couchbox.Launcher.Apps.Host.AppState(Apps));
        ctx.Services.AddSingleton<IAppsClient>(new MockAppsClient());
        ctx.Services.AddSingleton(new GamePlayer(new FakeGameRunner(), new FakeInput(), Games, Apps, Time, _ => { }, TimeSpan.FromHours(1), fileExists: _ => true));
        ctx.Services.AddSingleton(new UpdateService(AppUpdateKit.UpdatePaths(Tmp.FullName), new AppUpdateKit.Checker(null), log: _ => { }));
        var page = ctx.RenderComponent<AppUpdatesScreen>(p => p.Add(x => x.Id, "plex"));
        Assert.Contains("Plex updates", page.Markup);
        Assert.Contains("Up to date", page.Markup);
    }

    private IRenderedComponent<PlexSettings> Render2Settings()
    {
        var ctx = new Host();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddScoped<LauncherNavigation>();
        ctx.Services.AddSingleton(Apps);
        ctx.Services.AddSingleton(Player);
        ctx.Services.AddSingleton<ICatalogSource>(new FixedCatalogSource(PlexKit.Build()));
        ctx.Services.AddSingleton(Couchbox.Launcher.Apps.Host.AppRegistry.Empty);
        ctx.Services.AddSingleton(new Couchbox.Launcher.Apps.Host.AppState(Apps));
        var sound = new SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound"), RunDir = Path.Combine(Tmp.FullName, "run") };
        ctx.Services.AddSingleton(sound);
        ctx.Services.AddSingleton(new SoundChoiceStore(sound));
        return ctx.RenderComponent<PlexSettings>();
    }

    public override void Dispose()
    {
        _ctx.Dispose();
        _home.Delete(true);
        base.Dispose();
    }
}
