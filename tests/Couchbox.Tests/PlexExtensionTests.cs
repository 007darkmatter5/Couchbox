using System.Text.Json;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.39: the optional "extensions" list of a flatpak app (Plex: the Intel VA-API driver), as the list validates it.</summary>
public class PlexExtensionCatalogTests
{
    private static string Repo(string relative) => File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    [Fact]
    public void The_shipped_list_pins_the_intel_vaapi_driver_for_plex_only()
    {
        var catalog = Catalog.Parse(Repo("store/catalog.json"));
        var ext = Assert.Single(catalog.Find("plex")!.Flatpak!.ExtensionList);
        Assert.Equal("runtime/org.freedesktop.Platform.VAAPI.Intel/x86_64/23.08", ext.Ref);
        Assert.Equal("7eeba1b5e659586dca8b285eec6d8bc561b71cfe9ff814810da7ca25cab84b79", ext.Commit);
        Assert.Empty(catalog.Find("games")!.Flatpak!.ExtensionList);
        Assert.Equal("770 MB", catalog.Find("plex")!.Download);
        Assert.Equal(Repo("store/catalog.json"), Repo("image/mkosi.extra/usr/lib/couchbox/store/catalog.json"));
    }

    [Fact]
    public void A_good_extension_is_read_and_a_list_without_one_still_is()
    {
        var plex = PlexKit.Build(games: false, extension: true).Find("plex")!;
        Assert.Equal([new CatalogExtension(PlexKit.ExtRef, PlexKit.ExtCommit)], plex.Flatpak!.ExtensionList);
        Assert.Empty(PlexKit.Build(games: false).Find("plex")!.Flatpak!.ExtensionList);
    }

    [Theory]
    [InlineData("runtime/org.freedesktop.Platform.VAAPI.Intel/x86_64/23.08", "runtime/org.freedesktop.Platform.VAAPI.Intel/aarch64/23.08")]
    [InlineData("runtime/org.freedesktop.Platform.VAAPI.Intel/x86_64/23.08", "app/org.freedesktop.Platform.VAAPI.Intel/x86_64/23.08")]
    [InlineData("runtime/org.freedesktop.Platform.VAAPI.Intel/x86_64/23.08", "runtime/org.freedesktop.Platform.VAAPI.Intel/x86_64")]
    [InlineData("runtime/org.freedesktop.Platform.VAAPI.Intel/x86_64/23.08", "runtime/org free/x86_64/23.08")]
    [InlineData("runtime/org.freedesktop.Platform.VAAPI.Intel/x86_64/23.08", "runtime/a;b/x86_64/23.08")]
    [InlineData("runtime/org.freedesktop.Platform.VAAPI.Intel/x86_64/23.08", "-runtime/a/x86_64/b")]
    [InlineData("{E}", "abc")]
    [InlineData("{E}", "")]
    public void A_bad_extension_makes_the_app_unusable(string from, string to)
    {
        var json = PlexKit.Json(games: false, extension: true).Replace(from.Replace("{E}", PlexKit.ExtCommit, StringComparison.Ordinal), to, StringComparison.Ordinal);
        Assert.NotEqual(PlexKit.Json(games: false, extension: true), json);
        Assert.Empty(Catalog.Parse(json).Apps);
    }

    [Fact]
    public void An_uppercase_commit_a_null_entry_a_repeat_and_too_many_are_refused()
    {
        string With(string list) => PlexKit.Json(games: false).Replace("\"version\": \"1.70.1\"", "\"version\": \"1.70.1\", \"extensions\": " + list, StringComparison.Ordinal);
        string One(string name, string commit) => "{ \"ref\": \"runtime/" + name + "/x86_64/23.08\", \"commit\": \"" + commit + "\" }";
        Assert.Single(Catalog.Parse(With("[" + One("a.b", PlexKit.ExtCommit) + "]")).Apps);
        Assert.Empty(Catalog.Parse(With("[" + One("a.b", PlexKit.ExtCommit.ToUpperInvariant()) + "]")).Apps);
        Assert.Empty(Catalog.Parse(With("[null]")).Apps);
        Assert.Empty(Catalog.Parse(With("[{ \"ref\": \"runtime/a.b/x86_64/23.08\" }]")).Apps);
        Assert.Empty(Catalog.Parse(With("[" + One("a.b", PlexKit.ExtCommit) + "," + One("a.b", PlexKit.ExtCommit) + "]")).Apps);
        var five = string.Join(",", Enumerable.Range(0, 5).Select(i => One("a.b" + i, PlexKit.ExtCommit)));
        Assert.Empty(Catalog.Parse(With("[" + five + "]")).Apps);
        var four = string.Join(",", Enumerable.Range(0, 4).Select(i => One("a.b" + i, PlexKit.ExtCommit)));
        Assert.Single(Catalog.Parse(With("[" + four + "]")).Apps);
    }

    [Fact]
    public void Retro_Games_may_not_carry_extensions()
    {
        var json = TestCatalog.Json().Replace("\"more\": 1", "\"more\": 1, \"extensions\": [ { \"ref\": \"runtime/a.b/x86_64/23.08\", \"commit\": \"" + PlexKit.ExtCommit + "\" } ]", StringComparison.Ordinal);
        Assert.NotEqual(TestCatalog.Json(), json);
        Assert.NotNull(Catalog.Parse(TestCatalog.Json()).Find("games"));
        Assert.Null(Catalog.Parse(json).Find("games"));
    }

    [Fact]
    public void An_older_reader_that_does_not_know_the_key_still_reads_the_flatpak_block()
    {
        var doc = JsonDocument.Parse(PlexKit.Entry(extension: true));
        var flatpak = JsonSerializer.Deserialize<OldFlatpak>(doc.RootElement.GetProperty("flatpak").GetRawText(), AppsJson.Options)!;
        Assert.Equal("tv.plex.PlexHTPC", flatpak.AppId);
        Assert.Equal(PlexKit.Commit, flatpak.Commit);
    }

    private sealed record OldFlatpak(string? Ref, string? AppId, string? Remote, string? Commit, string? Version);
}

public class PlexExtensionAppsCoreTests : AppsTestBase
{
    private const string Flat = "/usr/bin/flatpak --installation=couchbox ";

    public PlexExtensionAppsCoreTests()
    {
        System.ActiveCommit = PlexKit.Commit;
    }

    private AppsCore Core(string? commit = null, string? extCommit = null) => NewCore(PlexKit.Build(commit, extension: true, extCommit: extCommit));

    private string[] FlatpakCalls() => System.Calls.Where(c => c.StartsWith("/usr/bin/flatpak", StringComparison.Ordinal)).ToArray();

    private async Task<AppsJobStatus> Run(AppsCore core)
    {
        var started = await core.StartInstallAsync("plex");
        Assert.True(started.Ok, started.Message);
        await core.Work;
        return core.Status;
    }

    [Fact]
    public async Task A_fresh_install_adds_the_extension_after_the_app_pins_it_and_checks_it()
    {
        var status = await Run(Core());
        Assert.Equal(AppsJobStates.Done, status.State);
        Assert.Equal(
            [
                Flat + "info tv.plex.PlexHTPC",
                Flat + "remote-add --if-not-exists flathub /usr/lib/couchbox/store/flathub.flatpakrepo",
                Flat + "install -y --noninteractive flathub app/tv.plex.PlexHTPC/x86_64/stable",
                Flat + "update -y --noninteractive --commit=" + PlexKit.Commit + " tv.plex.PlexHTPC",
                Flat + "info --show-commit tv.plex.PlexHTPC",
                Flat + "info " + PlexKit.ExtRef,
                Flat + "install -y --noninteractive flathub " + PlexKit.ExtRef,
                Flat + "update -y --noninteractive --commit=" + PlexKit.ExtCommit + " " + PlexKit.ExtRef,
                Flat + "info --show-commit " + PlexKit.ExtRef,
            ],
            FlatpakCalls());
        var record = Assert.Single(InstalledStore.Read(Paths));
        Assert.Equal([new InstalledExtension(PlexKit.ExtRef, PlexKit.ExtCommit)], record.Extensions);
        Assert.Equal(PlexKit.ExtCommit, System.Runtimes[PlexKit.ExtRef]);
    }

    [Fact]
    public async Task The_record_has_the_extensions_in_installed_json_and_an_old_record_without_them_still_reads()
    {
        await Run(Core());
        var json = File.ReadAllText(Paths.InstalledFile);
        Assert.Contains("\"extensions\":[{\"ref\":\"" + PlexKit.ExtRef + "\",\"commit\":\"" + PlexKit.ExtCommit + "\"}]", json.Replace(" ", string.Empty).Replace("\n", string.Empty).Replace("\r", string.Empty), StringComparison.Ordinal);

        InstalledStore.Write(Paths, [PlexKit.Record()]);
        Assert.DoesNotContain("extensions", File.ReadAllText(Paths.InstalledFile), StringComparison.Ordinal);
        var old = "{\"version\":1,\"apps\":[{\"id\":\"plex\",\"version\":\"1\",\"kind\":\"flatpak\",\"ref\":\"r\",\"commit\":\"" + PlexKit.Commit + "\",\"cores\":[],\"installedAt\":\"2026-01-01T00:00:00+00:00\"}]}";
        File.WriteAllText(Paths.InstalledFile, old);
        var read = Assert.Single(InstalledStore.Read(Paths));
        Assert.Null(read.Extensions);
    }

    [Fact]
    public async Task Without_the_static_delta_the_extension_install_retries_the_plain_way()
    {
        System.RuntimeDeltaFails.Add(PlexKit.ExtRef);
        var status = await Run(Core());
        Assert.Equal(AppsJobStates.Done, status.State);
        Assert.Contains(Flat + "install -y --noninteractive --no-static-deltas flathub " + PlexKit.ExtRef, FlatpakCalls());
    }

    [Fact]
    public async Task An_extension_that_cannot_be_installed_undoes_it_and_the_new_app_and_records_nothing()
    {
        System.RuntimeInstallFails.Add(PlexKit.ExtRef);
        var status = await Run(Core());
        Assert.Equal(AppsJobStates.Failed, status.State);
        Assert.Equal("Couldn't finish installing Plex. Nothing on your box changed. Try again.", status.Message);
        Assert.Empty(InstalledStore.Read(Paths));
        var calls = FlatpakCalls();
        Assert.Contains(Flat + "install -y --noninteractive --no-static-deltas flathub " + PlexKit.ExtRef, calls);
        Assert.Contains(Flat + "uninstall -y --noninteractive tv.plex.PlexHTPC", calls);
        Assert.Contains(Flat + "uninstall -y --noninteractive --unused", calls);
        Assert.False(System.FlatpakInstalled);
    }

    [Fact]
    public async Task An_extension_pin_that_does_not_land_is_undone_the_same_way()
    {
        System.RuntimePinIgnored.Add(PlexKit.ExtRef);
        var status = await Run(Core());
        Assert.Equal(AppsJobStates.Failed, status.State);
        Assert.Empty(InstalledStore.Read(Paths));
        Assert.Contains(Flat + "uninstall -y --noninteractive " + PlexKit.ExtRef, FlatpakCalls());
        Assert.Contains(Flat + "uninstall -y --noninteractive tv.plex.PlexHTPC", FlatpakCalls());
        Assert.DoesNotContain(PlexKit.ExtRef, System.Runtimes.Keys);
    }

    [Fact]
    public async Task An_installed_plex_without_the_extension_gets_it_without_reinstalling_the_app()
    {
        InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.Commit)]);
        System.FlatpakInstalled = true;
        var status = await Run(Core());
        Assert.Equal(AppsJobStates.Done, status.State);
        Assert.Equal(
            [
                Flat + "info tv.plex.PlexHTPC",
                Flat + "remote-add --if-not-exists flathub /usr/lib/couchbox/store/flathub.flatpakrepo",
                Flat + "update -y --noninteractive --commit=" + PlexKit.Commit + " tv.plex.PlexHTPC",
                Flat + "info --show-commit tv.plex.PlexHTPC",
                Flat + "info " + PlexKit.ExtRef,
                Flat + "install -y --noninteractive flathub " + PlexKit.ExtRef,
                Flat + "update -y --noninteractive --commit=" + PlexKit.ExtCommit + " " + PlexKit.ExtRef,
                Flat + "info --show-commit " + PlexKit.ExtRef,
            ],
            FlatpakCalls());
        Assert.Equal(PlexKit.ExtCommit, Assert.Single(InstalledStore.Read(Paths)).Extensions!.Single().Commit);
    }

    [Fact]
    public async Task A_failed_extension_on_an_update_removes_only_what_the_job_added()
    {
        InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.Commit)]);
        System.FlatpakInstalled = true;
        System.RuntimePinIgnored.Add(PlexKit.ExtRef);
        var status = await Run(Core());
        Assert.Equal(AppsJobStates.Failed, status.State);
        Assert.Equal("Couldn't finish updating Plex. Nothing on your box changed. Try again.", status.Message);
        Assert.Null(Assert.Single(InstalledStore.Read(Paths)).Extensions);
        Assert.Contains(Flat + "uninstall -y --noninteractive " + PlexKit.ExtRef, FlatpakCalls());
        Assert.DoesNotContain(Flat + "uninstall -y --noninteractive tv.plex.PlexHTPC", FlatpakCalls());

        // One that was already there stays, even when the pin fails.
        System.ClearCalls();
        System.Runtimes[PlexKit.ExtRef] = "old";
        status = await Run(Core());
        Assert.Equal(AppsJobStates.Failed, status.State);
        Assert.DoesNotContain(FlatpakCalls(), c => c.Contains(" uninstall ", StringComparison.Ordinal));
        Assert.Equal("old", System.Runtimes[PlexKit.ExtRef]);
    }

    [Fact]
    public async Task An_extension_at_an_old_commit_is_only_pinned_to_the_new_one_and_never_installed_again()
    {
        InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.Commit, new string('1', 64))]);
        System.FlatpakInstalled = true;
        System.Runtimes[PlexKit.ExtRef] = new string('1', 64);
        var status = await Run(Core());
        Assert.Equal(AppsJobStates.Done, status.State);
        Assert.DoesNotContain(FlatpakCalls(), c => c.Contains(" install ", StringComparison.Ordinal));
        Assert.Contains(Flat + "update -y --noninteractive --commit=" + PlexKit.ExtCommit + " " + PlexKit.ExtRef, FlatpakCalls());
        Assert.Equal(PlexKit.ExtCommit, Assert.Single(InstalledStore.Read(Paths)).Extensions!.Single().Commit);
    }

    [Fact]
    public async Task Retro_Games_and_a_plex_without_extensions_never_touch_a_runtime()
    {
        var status = await Run(NewCore(PlexKit.Build()));
        Assert.Equal(AppsJobStates.Done, status.State);
        Assert.DoesNotContain(System.Calls, c => c.Contains("runtime/", StringComparison.Ordinal));
        Assert.Null(Assert.Single(InstalledStore.Read(Paths)).Extensions);

        System.ClearCalls();
        System.FlatpakInstalled = false;
        var core = NewCore(PlexKit.Build());
        var games = await core.StartInstallAsync("games");
        Assert.True(games.Ok, games.Message);
        await core.Work;
        Assert.DoesNotContain(System.Calls, c => c.Contains("runtime/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Remove_takes_the_extension_off_too_then_unused_and_keeps_the_sign_in_and_games()
    {
        InstalledStore.Write(Paths, [PlexKit.GamesRecord(), PlexKit.Record(PlexKit.Commit, PlexKit.ExtCommit)]);
        var signIn = Path.Combine(Paths.PlexHomeDir, ".var", "signin");
        Directory.CreateDirectory(Path.GetDirectoryName(signIn)!);
        File.WriteAllText(signIn, "token");
        System.FlatpakInstalled = true;
        System.Runtimes[PlexKit.ExtRef] = PlexKit.ExtCommit;
        var core = Core();
        Assert.True(core.StartRemove("plex").Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Equal(
            [
                Flat + "info tv.plex.PlexHTPC",
                Flat + "uninstall -y --noninteractive tv.plex.PlexHTPC",
                Flat + "info " + PlexKit.ExtRef,
                Flat + "uninstall -y --noninteractive " + PlexKit.ExtRef,
                Flat + "uninstall -y --noninteractive --unused",
            ],
            FlatpakCalls());
        Assert.Equal(["games"], InstalledStore.Read(Paths).Select(a => a.Id));
        Assert.Empty(System.Runtimes);
        Assert.Equal("token", File.ReadAllText(signIn));
        Assert.DoesNotContain(System.Calls, c => c.Contains("libretro", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Remove_uses_the_record_when_the_list_no_longer_names_the_extension_and_skips_a_ref_that_is_not_a_runtime()
    {
        var record = PlexKit.Record(PlexKit.Commit, PlexKit.ExtCommit) with
        {
            Extensions = [new InstalledExtension(PlexKit.ExtRef, PlexKit.ExtCommit), new InstalledExtension("app/org.libretro.RetroArch/x86_64/stable", PlexKit.ExtCommit), new InstalledExtension("runtime/x;y/x86_64/1", PlexKit.ExtCommit)],
        };
        InstalledStore.Write(Paths, [record]);
        System.FlatpakInstalled = true;
        System.Runtimes[PlexKit.ExtRef] = PlexKit.ExtCommit;
        var core = NewCore(PlexKit.Build());
        Assert.True(core.StartRemove("plex").Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Contains(Flat + "uninstall -y --noninteractive " + PlexKit.ExtRef, FlatpakCalls());
        Assert.DoesNotContain(System.Calls, c => c.Contains("RetroArch", StringComparison.Ordinal) || c.Contains("x;y", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_extension_another_installed_app_also_has_is_left_alone_on_remove()
    {
        var other = new InstalledApp("other", "1", "flatpak", "app/o.O/x86_64/stable", "c", [], DateTimeOffset.UtcNow, Extensions: [new InstalledExtension(PlexKit.ExtRef, PlexKit.ExtCommit)]);
        InstalledStore.Write(Paths, [other, PlexKit.Record(PlexKit.Commit, PlexKit.ExtCommit)]);
        System.FlatpakInstalled = true;
        System.Runtimes[PlexKit.ExtRef] = PlexKit.ExtCommit;
        var core = Core();
        Assert.True(core.StartRemove("plex").Ok);
        await core.Work;
        Assert.DoesNotContain(FlatpakCalls(), c => c.Contains(PlexKit.ExtRef, StringComparison.Ordinal));
    }
}

public class PlexExtensionUpdatesTests : AppsTestBase
{
    private static Catalog WithExt => PlexKit.Build(extension: true);

    [Fact]
    public void A_missing_extension_or_another_commit_makes_the_app_pending_as_a_new_version()
    {
        var missing = Assert.Single(AppUpdates.Pending(WithExt, [PlexKit.Record(PlexKit.Commit)], "x86_64"));
        Assert.Equal(("plex", "new version", "Plex: new version"), (missing.Id, missing.Reason, missing.Line));
        Assert.Single(AppUpdates.Pending(WithExt, [PlexKit.Record(PlexKit.Commit, PlexKit.NewExtCommit)], "x86_64"));
        var other = PlexKit.Record(PlexKit.Commit) with { Extensions = [new InstalledExtension("runtime/other.Thing/x86_64/1", PlexKit.ExtCommit)] };
        Assert.Single(AppUpdates.Pending(WithExt, [other], "x86_64"));
    }

    [Fact]
    public void The_same_extension_commit_is_nothing_in_any_case_and_a_list_without_extensions_ignores_the_record()
    {
        Assert.Empty(AppUpdates.Pending(WithExt, [PlexKit.Record(PlexKit.Commit, PlexKit.ExtCommit)], "x86_64"));
        Assert.Empty(AppUpdates.Pending(WithExt, [PlexKit.Record(PlexKit.Commit, PlexKit.ExtCommit.ToUpperInvariant())], "x86_64"));
        Assert.Empty(AppUpdates.Pending(PlexKit.Build(), [PlexKit.Record(PlexKit.Commit, PlexKit.ExtCommit)], "x86_64"));
        Assert.Empty(AppUpdates.Pending(WithExt, [], "x86_64"));
        Assert.Empty(AppUpdates.Pending(WithExt, [PlexKit.Record(PlexKit.Commit)], "aarch64"));
    }

    [Fact]
    public void Retro_Games_is_never_pending_for_an_extension()
    {
        var catalog = TestCatalog.Build();
        var games = catalog.Find("games")!;
        var withExt = games with { Flatpak = games.Flatpak! with { Extensions = [new CatalogExtension(PlexKit.ExtRef, PlexKit.ExtCommit)] } };
        var current = new InstalledApp("games", "1", "flatpak", "r", "c", TestCatalog.InstalledCores(), DateTimeOffset.UtcNow);
        Assert.Null(AppUpdates.For(withExt, [current], "x86_64"));
    }

    [Fact]
    public void The_report_the_store_page_and_the_updates_screen_all_see_it()
    {
        InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.Commit)]);
        var source = new FixedCatalogSource(WithExt);
        Assert.Equal(["Plex: new version"], AppUpdates.Report(source, Paths, "x86_64").Pending.Select(p => p.Line).ToArray());
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        var page = new AppPageViewModel(WithExt.Find("plex")!, new MockAppsClient(), pins, Paths, "x86_64");
        Assert.True(page.NeedsUpdate);
        var model = new AppUpdatePageModel("plex", source, new MockAppsClient(), Paths, "x86_64");
        Assert.Equal("Update available: new version", model.StatusLine);
        Assert.True(model.CanUpdate);
        InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.Commit, PlexKit.ExtCommit)]);
        Assert.False(page.NeedsUpdate);
    }

    [Fact]
    public async Task The_overnight_updater_picks_up_a_missing_extension()
    {
        InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.Commit)]);
        var client = new ScriptedApps(Paths) { OnDone = () => InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.Commit, PlexKit.ExtCommit)]) };
        var lines = new List<string>();
        var updater = new AutoAppUpdater(new FixedCatalogSource(WithExt), client, Paths, () => false, () => false, "x86_64", null, null, lines.Add,
            poll: TimeSpan.FromMilliseconds(1), jobLimit: TimeSpan.FromSeconds(10), plexRunning: () => false);
        Assert.Equal(AutoUpdateCycle.Done, await updater.RunCycleAsync());
        Assert.Equal(["plex"], client.Installs);
        Assert.Equal(["couchbox-apps: auto update plex started (new version)", "couchbox-apps: auto update plex done"], lines);
    }
}

public class PlexSettingsUpdatesRowTests : AppsTestBase
{
    private bool _plexOpen;
    private readonly ScriptedApps _client;

    public PlexSettingsUpdatesRowTests()
    {
        _client = new ScriptedApps(Paths) { OnDone = () => InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.Commit, PlexKit.ExtCommit)]) };
    }

    [Fact]
    public void The_row_comes_first_and_names_the_state_and_pressing_it_asks_for_the_updates_screen()
    {
        var pending = (PendingAppUpdate?)null;
        var model = new PlexSettingsPageModel(Paths, () => false, pendingUpdate: () => pending);
        Assert.Equal(["Updates: Up to date", "Send sound to: Use box default", "Sign out of Plex"], model.Buttons.Select(b => b.Label));
        Assert.Equal("updates", model.FocusId);
        pending = new PendingAppUpdate("plex", "Plex", "new version");
        Assert.Equal("Updates: new version", model.Buttons[0].Label);
        var asked = 0;
        model.UpdatesRequested += () => asked++;
        Assert.True(model.Handle(NavCommand.Select));
        Assert.Equal(1, asked);
        model.Activate("updates");
        Assert.Equal(2, asked);
        Assert.False(model.Confirming);
        model.Handle(NavCommand.Down);
        Assert.Equal("sound", model.FocusId);
        model.Handle(NavCommand.Down);
        Assert.Equal("signout", model.FocusId);
        model.FocusUpdates();
        Assert.Equal("updates", model.FocusId);
    }

    [Fact]
    public void A_failing_lookup_reads_as_up_to_date()
    {
        var model = new PlexSettingsPageModel(Paths, () => false, pendingUpdate: () => throw new IOException("x"));
        Assert.Equal("Updates: Up to date", model.Buttons[0].Label);
    }

    [Fact]
    public async Task The_generic_screen_for_plex_updates_it_and_ends_up_to_date()
    {
        InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.Commit)]);
        var page = new AppUpdatePageModel("plex", new FixedCatalogSource(PlexKit.Build(extension: true)), _client, Paths, "x86_64",
            poll: TimeSpan.FromMilliseconds(1), limit: TimeSpan.FromSeconds(10), appRunning: () => _plexOpen);
        Assert.Equal("Plex updates", page.Title);
        Assert.Equal("Update available: new version", page.StatusLine);
        page.Handle(NavCommand.Select);
        await page.Running;
        Assert.Equal(["plex"], _client.Installs);
        Assert.Equal("Up to date", page.StatusLine);
        page.Dispose();
    }

    [Fact]
    public void An_open_plex_is_never_updated()
    {
        InstalledStore.Write(Paths, [PlexKit.Record(PlexKit.Commit)]);
        _plexOpen = true;
        var page = new AppUpdatePageModel("plex", new FixedCatalogSource(PlexKit.Build(extension: true)), _client, Paths, "x86_64",
            poll: TimeSpan.FromMilliseconds(1), limit: TimeSpan.FromSeconds(10), appRunning: () => _plexOpen);
        page.Handle(NavCommand.Select);
        Assert.Equal("Plex is open. Close it first, then try again.", page.StatusLine);
        Assert.Equal(AppUpdateView.Ready, page.View);
        Assert.Empty(_client.Installs);
        page.Dispose();
    }

    [Fact]
    public void Back_from_the_updates_screen_returns_to_plex_settings_with_the_row_highlighted_then_to_the_store_page()
    {
        var session = new PinSession();
        var nav = new LauncherNavigation(session);
        nav.SyncFromPath("/plex/settings");
        session.Unlock();
        nav.OpenAppUpdates("plex");
        Assert.Equal(LauncherScreen.AppUpdates, nav.Screen);
        Assert.Equal("/apps/plex/updates", nav.Path);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.PlexSettings, nav.Screen);
        Assert.True(nav.TakePlexSettingsUpdatesReturn());
        Assert.False(nav.TakePlexSettingsUpdatesReturn());
        Assert.False(nav.GameSettingsReturnsToUpdates);
        nav.Page = new PlexSettingsPageModel(Paths, () => false);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.StoreApp, nav.Screen);
        Assert.Equal("plex", nav.StoreAppId);
        Assert.True(nav.PlexSettingsReturns);
    }

    [Fact]
    public void Home_from_the_updates_screen_goes_home_and_forgets_the_return()
    {
        var session = new PinSession();
        var nav = new LauncherNavigation(session);
        session.Unlock();
        nav.OpenAppUpdates("plex");
        nav.Apply(NavCommand.Home);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.False(nav.TakePlexSettingsUpdatesReturn());
    }

    [Fact]
    public void A_locked_pad_Esc_on_the_plex_updates_screen_goes_back_to_plex_settings_not_retro_games()
    {
        var nav = new LauncherNavigation(new PinSession());
        nav.OpenAppUpdates("plex");
        Assert.True(nav.NeedsPin);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.PlexSettings, nav.Screen);
        Assert.True(nav.TakePlexSettingsUpdatesReturn());
    }

    [Fact]
    public void The_plex_updates_address_goes_home_without_plex_and_retro_games_still_returns_to_its_settings()
    {
        var nav = new LauncherNavigation { PlexInstalledCheck = () => false };
        nav.SyncFromPath("/apps/plex/updates");
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.True(nav.GamesPathBlocked);
        var withPlex = new LauncherNavigation { PlexInstalledCheck = () => true };
        withPlex.SyncFromPath("/apps/plex/updates");
        Assert.Equal(LauncherScreen.AppUpdates, withPlex.Screen);

        var session = new PinSession();
        var games = new LauncherNavigation(session);
        session.Unlock();
        games.OpenAppUpdates("games");
        games.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.GameSettings, games.Screen);
        Assert.True(games.TakeGameSettingsUpdatesReturn());
        Assert.False(games.TakePlexSettingsUpdatesReturn());
    }

    [Fact]
    public void Main_settings_has_nothing_new_for_plex()
    {
        Assert.Equal(12, LauncherNavigation.MenuEntries.Length);
        Assert.DoesNotContain(new LauncherNavigation().Menu, m => m.Contains("plex", StringComparison.OrdinalIgnoreCase));
    }
}
