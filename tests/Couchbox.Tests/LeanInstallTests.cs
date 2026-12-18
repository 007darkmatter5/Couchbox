using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Updates;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.54: the image carries no app copies. An install from the Store brings the app's screens or is undone, and an installed app with no screens gets them.</summary>
public class LeanInstallTests : SplitTestBase
{
    private const string PieceUrl = "https://example.invalid/p.tar.gz";

    private AppsCore Core(IAppsSystem system, string package, bool installed)
    {
        if (installed)
        {
            InstalledStore.Write(Split, [new InstalledApp("games", "1", "flatpak", "r", "c", TestCatalog.InstalledCores(), DateTimeOffset.UtcNow)]);
        }

        var core = new AppsCore(system, Split, Catalog.Parse(SplitKit.CatalogJson(package)), new AppsTimings { KeepAliveEvery = TimeSpan.FromMilliseconds(30) }, line =>
        {
            lock (Log)
            {
                Log.Add(line);
            }
        });
        core.UseCouchboxVersion(() => new SemVer(0, 6, 54));
        return core;
    }

    [Fact]
    public async Task A_new_install_whose_screens_do_not_download_is_undone_and_nothing_is_left()
    {
        var piece = SplitKit.Package("games", "Retro Games", "1.8");
        // The list promises one file (the fake network sends the cores archive for every address), so the screens fail the size and checksum check after the app itself went in.
        var core = Core(System, SplitKit.PackageBlock("1.8", 3, null, PieceUrl, piece), installed: false);

        Assert.True((await core.StartInstallAsync("games")).Ok);
        await core.Work;

        Assert.Equal(AppsJobStates.Failed, core.Status.State);
        Assert.Empty(InstalledStore.Read(Split));
        Assert.False(Directory.Exists(Path.Combine(Split.PackagesDir, "games")));
        Assert.Contains(System.Calls, c => c.Contains("flatpak") && c.Contains("uninstall"));
        Assert.Null(AppPackages.BestOnDisk(Split, "games", [1, 2, 3]));
        // The launcher is not restarted for an install that did not happen.
        Assert.DoesNotContain(System.Calls, c => c.Contains("systemctl") && c.Contains("restart"));
    }

    [Fact]
    public async Task Screens_only_downloads_just_the_screens_for_an_installed_app_with_no_copy_on_the_box()
    {
        var piece = SplitKit.Package("games", "Retro Games", "1.8", compat: 1);
        var system = new PieceSystem(piece);
        var core = Core(system, SplitKit.PackageBlock("1.8", 1, null, PieceUrl, piece), installed: true);
        Assert.Null(AppPackages.BestOnDisk(Split, "games", [1]));

        Assert.True((await core.StartInstallAsync("games", default, screensOnly: true)).Ok);
        await core.Work;

        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.True(File.Exists(Path.Combine(Split.PackagesDir, "games", "1.8", "app.json")));
        Assert.DoesNotContain(system.Calls, c => c.StartsWith("flatpak", StringComparison.Ordinal));
        Assert.Single(InstalledStore.Read(Split));
        // Only a new install restarts the launcher (to open the new app); restoring the screens of an installed app leaves that to the caller.
        Assert.DoesNotContain(system.Calls, c => c.StartsWith("systemctl", StringComparison.Ordinal));
        Assert.Equal("1.8", AppPackages.BestOnDisk(Split, "games", [1])!.ToString());
    }

    [Fact]
    public async Task Screens_only_is_refused_for_an_app_that_is_not_installed()
    {
        var piece = SplitKit.Package("games", "Retro Games", "1.8", compat: 1);
        var core = Core(new PieceSystem(piece), SplitKit.PackageBlock("1.8", 1, null, PieceUrl, piece), installed: false);
        Assert.False((await core.StartInstallAsync("games", default, screensOnly: true)).Ok);
        Assert.False(Directory.Exists(Path.Combine(Split.PackagesDir, "games")));
    }

    [Fact]
    public async Task A_new_install_is_refused_when_the_list_names_screens_that_need_a_newer_couchbox_and_none_are_on_the_box()
    {
        var piece = SplitKit.Package("games", "Retro Games", "1.8", compat: 1);
        var system = new PieceSystem(piece);
        var core = Core(system, SplitKit.PackageBlock("1.8", 1, "0.9.0", PieceUrl, piece), installed: false);
        var result = await core.StartInstallAsync("games");
        Assert.False(result.Ok);
        Assert.Empty(InstalledStore.Read(Split));
        Assert.DoesNotContain(system.Calls, c => c.StartsWith("flatpak", StringComparison.Ordinal));
    }

    [Fact]
    public void An_installed_app_with_no_screens_says_it_is_getting_ready_at_its_address_and_other_addresses_say_nothing()
    {
        Assert.Contains("Plex Player is getting ready", AppRegistry.GettingReady("plex"));
        Assert.Contains("Retro Games is getting ready", AppRegistry.GettingReady("games/library"));
        Assert.Null(AppRegistry.GettingReady("settings"));
        Assert.Null(AppRegistry.GettingReady("plexy"));
    }
}

public class RestoreScreensTests : SplitTestBase
{
    private readonly List<string> _lines = [];

    private AppUpdateContext Context() => new(Split, new SemVer(0, 6, 54), [1, 2, 3]);

    private AutoAppUpdater Updater(IAppsClient client, bool diagnostic, Func<Task>? after = null, bool withPiece = false)
    {
        var archive = SplitKit.Package("games", "Retro Games", "1.8", compat: 1);
        var catalog = new FixedCatalogSource(Catalog.Parse(SplitKit.CatalogJson(SplitKit.PackageBlock("1.8", 1, null, "https://example.invalid/p.tar.gz", archive))));
        InstalledStore.Write(Split, [new InstalledApp("games", "1", "flatpak", "r", "c", TestCatalog.InstalledCores(), DateTimeOffset.UtcNow)]);
        if (withPiece)
        {
            SplitKit.Installed(Split, "games", "Retro Games", "1.8", compat: 1);
        }

        return new AutoAppUpdater(catalog, client, Split, () => false, () => false, "x86_64", () => DateTimeOffset.UtcNow, new InstantTime(), _lines.Add,
            poll: TimeSpan.FromMilliseconds(1), jobLimit: TimeSpan.FromSeconds(10), context: Context, diagnosticOn: () => diagnostic, afterUpdates: after);
    }

    [Fact]
    public async Task Missing_screens_are_downloaded_at_the_first_start_even_while_diagnostic_mode_is_on_and_someone_is_at_the_tv()
    {
        var client = new ScriptedApps(Split);
        var restarted = 0;
        var updater = Updater(client, diagnostic: true, () =>
        {
            restarted++;
            return Task.CompletedTask;
        });
        Assert.Equal(["games"], updater.AppsMissingScreens().Select(a => a.Id));

        // Once the screens are on the box (what the real helper does) nothing is left to do.
        client.OnDone = () => SplitKit.Installed(Split, "games", "Retro Games", "1.8", compat: 1);
        await updater.RestoreMissingScreensAsync(CancellationToken.None);

        Assert.Equal(["games"], client.Installs);
        Assert.Equal(1, restarted);
        Assert.Contains(_lines, l => l == "couchbox-apps: app screens for games done");
        Assert.Empty(updater.AppsMissingScreens());
    }

    [Fact]
    public async Task A_box_that_already_has_the_screens_downloads_nothing_and_never_waits()
    {
        var client = new ScriptedApps(Split);
        var updater = Updater(client, diagnostic: true, withPiece: true);
        Assert.Empty(updater.AppsMissingScreens());
        await updater.RestoreMissingScreensAsync(CancellationToken.None);
        Assert.Empty(client.Installs);
    }

    [Fact]
    public async Task Offline_it_keeps_the_tile_and_tries_again_later_then_works_once_the_network_is_back()
    {
        var client = new ScriptedApps(Split) { Unreachable = true };
        var time = new InstantTime();
        var tries = 0;
        time.OnDelay = _ =>
        {
            // The helper stays unreachable for the first two waits, then the network is back.
            if (++tries == 3)
            {
                client.Unreachable = false;
                client.OnDone = () => SplitKit.Installed(Split, "games", "Retro Games", "1.8", compat: 1);
            }
        };
        var archive = SplitKit.Package("games", "Retro Games", "1.8", compat: 1);
        var catalog = new FixedCatalogSource(Catalog.Parse(SplitKit.CatalogJson(SplitKit.PackageBlock("1.8", 1, null, "https://example.invalid/p.tar.gz", archive))));
        InstalledStore.Write(Split, [new InstalledApp("games", "1", "flatpak", "r", "c", TestCatalog.InstalledCores(), DateTimeOffset.UtcNow)]);
        var updater = new AutoAppUpdater(catalog, client, Split, () => false, () => false, "x86_64", () => null, time, _lines.Add,
            poll: TimeSpan.FromMilliseconds(1), jobLimit: TimeSpan.FromSeconds(10), context: Context, diagnosticOn: () => true);

        await updater.RestoreMissingScreensAsync(CancellationToken.None);

        Assert.Equal(["games"], client.Installs);
        Assert.Contains(time.Delays, d => d == AutoAppUpdater.RestoreRetries[0]);
        Assert.Empty(updater.AppsMissingScreens());
    }

    [Fact]
    public async Task It_waits_while_a_game_plays_and_then_does_not_download_under_it()
    {
        var client = new ScriptedApps(Split);
        var archive = SplitKit.Package("games", "Retro Games", "1.8", compat: 1);
        var catalog = new FixedCatalogSource(Catalog.Parse(SplitKit.CatalogJson(SplitKit.PackageBlock("1.8", 1, null, "https://example.invalid/p.tar.gz", archive))));
        InstalledStore.Write(Split, [new InstalledApp("games", "1", "flatpak", "r", "c", TestCatalog.InstalledCores(), DateTimeOffset.UtcNow)]);
        var game = true;
        var time = new InstantTime();
        time.OnDelay = n =>
        {
            if (n == 3)
            {
                game = false;
                client.OnDone = () => SplitKit.Installed(Split, "games", "Retro Games", "1.8", compat: 1);
            }
        };
        var updater = new AutoAppUpdater(catalog, client, Split, () => game, () => false, "x86_64", () => null, time, _lines.Add,
            poll: TimeSpan.FromMilliseconds(1), jobLimit: TimeSpan.FromSeconds(10), context: Context, diagnosticOn: () => true);
        await updater.RestoreMissingScreensAsync(CancellationToken.None);
        Assert.Contains(_lines, l => l.Contains("wait (busy: game)"));
        Assert.Equal(["games"], client.Installs);
    }
}
