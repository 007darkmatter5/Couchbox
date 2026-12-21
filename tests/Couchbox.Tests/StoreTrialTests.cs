using System.Text.Json;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Updates;
using Xunit;

namespace Couchbox.Tests;

/// <summary>
/// Store installs restart the launcher on purpose. That must not count against the first-start trial of the app installed just before,
/// while an app that really takes the launcher down is still set aside after <see cref="AppState.TrialLimit"/> starts.
/// </summary>
public class StoreRestartTrialTests : SplitTestBase
{
    private AppSelection OneStart() => Assert.Single(AppHost.Select(Split, State, [1], _ => { }, _ => { }));

    // One launcher run: it picks the apps (starts a trial), then ends the way the test says.
    private AppSelection Run(bool askedToStop, params string[] ids)
    {
        var selections = AppHost.Select(Split, State, [1], _ => { }, _ => { });
        using var shutdown = new GracefulShutdown(listen: false);
        if (askedToStop)
        {
            shutdown.Request();
        }

        new AppTrialRefund(new AppRegistry(selections, []), State, shutdown).StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        return selections.First(s => ids.Contains(s.Id));
    }

    [Fact]
    public void A_stop_the_launcher_was_asked_for_gives_the_trial_attempt_back()
    {
        SplitKit.Installed(Split, "weather", "Weather", "1.0");
        Assert.True(State.BeginTrial("weather", "1.0"));
        State.RefundTrial("weather", "1.0");
        Assert.False(File.Exists(Path.Combine(Split.AppStateDir, "weather", "trial")));
    }

    [Fact]
    public void Refunding_a_different_version_or_a_proven_copy_changes_nothing()
    {
        Assert.True(State.BeginTrial("weather", "1.1"));
        State.RefundTrial("weather", "1.0");
        Assert.Equal("1.1 1", File.ReadAllText(Path.Combine(Split.AppStateDir, "weather", "trial")).Trim());
        State.RefundTrial("nothing", "1.0");
    }

    [Fact]
    public void Five_installs_in_a_row_each_restarting_the_launcher_set_nothing_aside()
    {
        // Weather, Home, Plex, Retro Games one after another, nothing waiting a minute in between: the launcher is stopped for each install.
        var ids = new[] { "weather", "home", "plex", "games", "recomps" };
        foreach (var id in ids)
        {
            SplitKit.Builtin(Split, "base", "Base", "1.0");
            SplitKit.Installed(Split, id, id, "1.0");
            Run(askedToStop: true, id);
        }

        for (var restart = 0; restart < 6; restart++)
        {
            var selections = AppHost.Select(Split, State, [1], _ => { }, _ => { });
            Assert.All(selections, s => Assert.True(s.Loaded, s.Id + " was not loaded"));
            new AppTrialRefund(new AppRegistry(selections, []), State, AskedToStop()).StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        }

        foreach (var id in ids)
        {
            Assert.False(State.IsSetAside(id, "1.0"), id + " was set aside");
        }
    }

    private static GracefulShutdown AskedToStop()
    {
        var shutdown = new GracefulShutdown(listen: false);
        shutdown.Request();
        return shutdown;
    }

    [Fact]
    public void An_app_that_really_crashes_the_launcher_is_still_set_aside_after_the_limit()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        SplitKit.Installed(Split, "games", "Retro Games", "1.1");
        Assert.Equal("1.1", Run(askedToStop: false, "games").Version); // start 1, then the launcher died
        Assert.Equal("1.1", Run(askedToStop: false, "games").Version); // start 2, died again
        Assert.Equal("1.0", Run(askedToStop: false, "games").Version); // start 3: set aside, the built-in copy is used
        Assert.True(State.IsSetAside("games", "1.1"));
    }

    [Fact]
    public void Planned_restarts_between_crashes_do_not_hide_a_crash_loop_but_do_not_add_to_it()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        SplitKit.Installed(Split, "games", "Retro Games", "1.1");
        Run(askedToStop: false, "games"); // crash: 1 attempt counted
        for (var i = 0; i < 4; i++)
        {
            Run(askedToStop: true, "games"); // a Store install restarts: nothing added
        }

        Assert.False(State.IsSetAside("games", "1.1"));
        Assert.Equal("1.1", Run(askedToStop: false, "games").Version); // second crash: 2 attempts
        Assert.Equal("1.0", Run(askedToStop: false, "games").Version); // limit reached
        Assert.True(State.IsSetAside("games", "1.1"));
    }

    [Fact]
    public void A_copy_that_is_already_proven_or_built_in_is_not_touched_by_a_stop()
    {
        SplitKit.Builtin(Split, "plex", "Plex Player", "1.0");
        SplitKit.Installed(Split, "games", "Retro Games", "1.1");
        State.MarkProven("games", "1.1");
        Run(askedToStop: true, "games");
        Assert.Equal("1.1", State.Proven("games"));
        Assert.False(State.IsSetAside("games", "1.1"));
    }

    [Fact]
    public void Without_a_stop_request_nothing_is_refunded()
    {
        SplitKit.Installed(Split, "games", "Retro Games", "1.1");
        OneStart();
        var shutdown = new GracefulShutdown(listen: false);
        Assert.False(shutdown.Requested);
        shutdown.Request();
        Assert.True(shutdown.Requested);
    }
}

/// <summary>Removing a set-aside app cleans up like removing a healthy one, and a reinstall copes with whatever was left behind.</summary>
public class SetAsideRemoveAndReinstallTests : SplitTestBase
{
    private const string PieceUrl = "https://example.invalid/couchbox-app-weather-1.0.tar.gz";

    private AppsCore Setup()
    {
        var dll = SplitKit.DllBytes("weather", "1.0");
        var manifest = SplitKit.ManifestFor("weather", "Weather", "1.0", 1, dll);
        var piece = RecompsKit.Tgz(("app.json", global::System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest))), ("App.dll", dll));
        var catalog = Couchbox.Launcher.Apps.Catalog.Parse("""
            { "version": 1, "serial": 1, "apps": [ {
              "id": "weather", "name": "Weather", "short": "Forecast", "kind": "piece", "architectures": ["x86_64", "aarch64"],
              "size": "5 MB", "download": "1 MB", "needBytes": 50000000, "tile": { "accent": "#2f8f83", "icon": "weather" },
            """ + "\"package\": " + SplitKit.PackageBlock("1.0", 1, "0.6.1", PieceUrl, piece) + """
              , "note": "x" } ] }
            """);
        var box = new RoutedSystem(new() { [PieceUrl] = piece }, "x86_64");
        var core = new AppsCore(box, Split, catalog, new AppsTimings { KeepAliveEvery = TimeSpan.FromMilliseconds(30) }, _ => { });
        core.UseCouchboxVersion(() => new SemVer(0, 6, 62));
        return core;
    }

    private async Task Install(AppsCore core)
    {
        Assert.True((await core.StartInstallAsync("weather")).Ok);
        await core.Work;
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
    }

    private async Task Remove(AppsCore core)
    {
        Assert.True(core.StartRemove("weather").Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
    }

    private string Pkgs => Path.Combine(Split.PackagesDir, "weather");

    private string StateDir => Path.Combine(Split.AppStateDir, "weather");

    [Fact]
    public async Task Removing_a_set_aside_app_clears_its_screens_set_aside_mark_and_trial()
    {
        var core = Setup();
        await Install(core);
        Assert.True(Directory.Exists(Path.Combine(Pkgs, "1.0")));
        State.SetAsideNow("weather", "1.0", "kept stopping the launcher", _ => { });
        Assert.True(State.BeginTrial("weather", "0.9"));
        Assert.True(Directory.Exists(StateDir));

        await Remove(core);

        Assert.Empty(InstalledStore.Read(Split));
        Assert.False(Directory.Exists(Pkgs));
        Assert.False(Directory.Exists(StateDir));
        Assert.False(State.IsSetAside("weather", "1.0"));
    }

    [Fact]
    public async Task Removing_a_healthy_app_clears_the_same_things()
    {
        var core = Setup();
        await Install(core);
        State.MarkProven("weather", "1.0");
        await Remove(core);
        Assert.False(Directory.Exists(Pkgs));
        Assert.False(Directory.Exists(StateDir));
        Assert.Null(State.Proven("weather"));
    }

    [Fact]
    public async Task A_removed_set_aside_app_reinstalls_cleanly_and_is_not_set_aside_again()
    {
        var core = Setup();
        await Install(core);
        State.SetAsideNow("weather", "1.0", "kept stopping the launcher", _ => { });
        await Remove(core);

        await Install(core);

        Assert.Equal("1.0", Assert.Single(InstalledStore.Read(Split)).Version);
        Assert.False(State.IsSetAside("weather", "1.0"));
        Assert.Contains(AppHost.Discover(Split), c => c.Manifest.Id == "weather" && c.Manifest.Version == "1.0");
        Assert.Equal("1.0", Assert.Single(AppHost.Select(Split, State, [1], _ => { }, _ => { })).Version);
    }

    [Fact]
    public async Task Reinstall_over_a_set_aside_copy_a_remove_of_the_old_launcher_left_behind_does_not_fail()
    {
        // The state the 0.6.62 Remove left: no record, the screens still in app-pkgs, marked set aside.
        var core = Setup();
        SplitKit.Installed(Split, "weather", "Weather", "1.0");
        State.SetAsideNow("weather", "1.0", "kept stopping the launcher", _ => { });
        Assert.Empty(InstalledStore.Read(Split));

        await Install(core);

        Assert.Equal("1.0", Assert.Single(InstalledStore.Read(Split)).Version);
        Assert.False(State.IsSetAside("weather", "1.0"));
        Assert.Equal("1.0", Assert.Single(AppHost.Select(Split, State, [1], _ => { }, _ => { })).Version);
    }

    [Fact]
    public async Task Reinstall_replaces_damaged_and_half_moved_leftovers_in_the_screens_folder()
    {
        var core = Setup();
        SplitKit.Installed(Split, "weather", "Weather", "1.0", damaged: true);
        SplitKit.Write(Path.Combine(Pkgs, "1.0.old"), "weather", "Weather", "1.0");
        State.SetAsideNow("weather", "1.0", "damaged", _ => { });
        Assert.True(State.BeginTrial("weather", "1.0"));

        await Install(core);

        Assert.False(Directory.Exists(Path.Combine(Pkgs, "1.0.old")));
        Assert.True(AppHost.FilesMatch(Assert.Single(AppHost.Discover(Split), c => c.Manifest.Id == "weather"), out _));
        Assert.False(State.IsSetAside("weather", "1.0"));
        Assert.False(File.Exists(Path.Combine(StateDir, "trial")));
    }

    [Fact]
    public async Task Reinstall_over_an_unrelated_junk_folder_in_the_screens_folder_succeeds()
    {
        var core = Setup();
        Directory.CreateDirectory(Path.Combine(Pkgs, "1.0"));
        File.WriteAllText(Path.Combine(Pkgs, "1.0", "stray.txt"), "left over");

        await Install(core);

        Assert.True(File.Exists(Path.Combine(Pkgs, "1.0", "app.json")));
        Assert.False(File.Exists(Path.Combine(Pkgs, "1.0", "stray.txt")));
    }
}
