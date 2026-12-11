using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Updates;
using Xunit;

namespace Couchbox.Tests;

/// <summary>An apps helper that finishes an install after a few status looks, and writes the new cores like the real one does.</summary>
internal sealed class ScriptedApps(AppsPaths paths) : IAppsClient
{
    private readonly object _gate = new();
    private int _polls;
    private string? _id;
    private bool _running;

    /// <summary>Status looks a started job stays Running for.</summary>
    public int RunningPolls { get; set; } = 2;

    public AppsResult? Refuse { get; set; }

    public bool Unreachable { get; set; }

    public Exception? Throw { get; set; }

    /// <summary>Another job (the Store's) is already running.</summary>
    public bool ExternalJob { get; set; }

    /// <summary>The job ends Failed instead of Done.</summary>
    public bool JobFails { get; set; }

    public TaskCompletionSource? Gate { get; set; }

    public List<string> Installs { get; } = [];

    public List<string> Events { get; } = [];

    public Action? OnDone { get; set; }

    public Task RefreshFeedAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task<AppsResult> RemoveAsync(string id, CancellationToken ct = default) => Task.FromResult(AppsResult.Fail(AppsCodes.Invalid, "no"));

    public async Task<AppsResult> InstallAsync(string id, CancellationToken ct = default)
    {
        if (Throw is not null)
        {
            throw Throw;
        }

        if (Gate is not null)
        {
            await Gate.Task;
        }

        lock (_gate)
        {
            if (Refuse is { } refused)
            {
                return refused;
            }

            if (Unreachable)
            {
                return AppsResult.Fail(AppsCodes.Failed, AppsSentences.Unavailable);
            }

            if (_running || ExternalJob)
            {
                return AppsResult.Fail(AppsCodes.Busy, AppsSentences.Busy);
            }

            Installs.Add(id);
            Events.Add("install " + id);
            _id = id;
            _polls = 0;
            _running = true;
            return AppsResult.Success(new AppsJobStatus(AppsJobStates.Running, AppsJobKinds.Install, id, AppsPhases.Downloading, 0));
        }
    }

    public Task<AppsJobStatus?> StatusAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (Unreachable)
            {
                return Task.FromResult<AppsJobStatus?>(null);
            }

            if (ExternalJob)
            {
                return Task.FromResult<AppsJobStatus?>(new AppsJobStatus(AppsJobStates.Running, AppsJobKinds.Install, "games", AppsPhases.Downloading, 10));
            }

            if (!_running)
            {
                return Task.FromResult<AppsJobStatus?>(AppsJobStatus.Idle);
            }

            if (++_polls <= RunningPolls)
            {
                return Task.FromResult<AppsJobStatus?>(new AppsJobStatus(AppsJobStates.Running, AppsJobKinds.Install, _id, AppsPhases.Downloading, 40));
            }

            _running = false;
            Events.Add("done " + _id);
            if (JobFails)
            {
                return Task.FromResult<AppsJobStatus?>(new AppsJobStatus(AppsJobStates.Failed, AppsJobKinds.Install, _id, null, 0, AppsSentences.CouldNotUpdate, DateTimeOffset.UtcNow));
            }

            OnDone?.Invoke();
            return Task.FromResult<AppsJobStatus?>(new AppsJobStatus(AppsJobStates.Done, AppsJobKinds.Install, _id, null, 100, null, DateTimeOffset.UtcNow));
        }
    }
}

/// <summary>Fires every timer at once and records how long it was asked to wait, so a loop of waits runs instantly.</summary>
internal sealed class InstantTime : TimeProvider
{
    private readonly object _gate = new();

    public List<TimeSpan> Delays { get; } = [];

    public Action<int>? OnDelay { get; set; }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        int count;
        lock (_gate)
        {
            Delays.Add(dueTime);
            count = Delays.Count;
        }

        OnDelay?.Invoke(count);
        var timer = new InstantTimer();
        if (dueTime != Timeout.InfiniteTimeSpan)
        {
            ThreadPool.QueueUserWorkItem(_ => callback(state));
        }

        return timer;
    }

    public TimeSpan[] Waits
    {
        get
        {
            lock (_gate)
            {
                return [.. Delays.Where(d => d >= TimeSpan.FromSeconds(30))];
            }
        }
    }

    private sealed class InstantTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public class AppUpdatesPendingTests : AppsTestBase
{
    private static List<InstalledCore> OldCores() =>
        [new("fceumm_libretro.so", TestCatalog.Sha(TestCatalog.Nes)), new("snes9x_libretro.so", TestCatalog.Sha(TestCatalog.Snes))];

    private static List<InstalledCore> AllCores() => [.. OldCores(), new("mame2010_libretro.so", TestCatalog.Sha(TestCatalog.Mame))];

    private static InstalledApp Games(List<InstalledCore> cores) => new("games", "1", "flatpak", "r", "c", cores, DateTimeOffset.UtcNow);

    private static Catalog WithArcade => TestCatalog.BuildWithArcade();

    [Fact]
    public void A_record_without_the_arcade_core_is_pending_with_the_arcade_reason()
    {
        var pending = AppUpdates.Pending(WithArcade, [Games(OldCores())], "x86_64");
        var one = Assert.Single(pending);
        Assert.Equal("games", one.Id);
        Assert.Equal("Games", one.Name);
        Assert.Equal("new arcade emulator", one.Reason);
        Assert.Equal("Games: new arcade emulator", one.Line);
    }

    [Fact]
    public void Every_core_present_means_nothing_is_pending()
    {
        Assert.Empty(AppUpdates.Pending(WithArcade, [Games(AllCores())], "x86_64"));
        Assert.Empty(AppUpdates.Pending(WithArcade, [Games(AllCores().Select(c => c with { Sha256 = c.Sha256.ToUpperInvariant() }).ToList())], "x86_64"));
    }

    [Fact]
    public void An_app_that_is_not_installed_is_never_pending()
    {
        Assert.Empty(AppUpdates.Pending(WithArcade, [], "x86_64"));
        Assert.Empty(AppUpdates.Pending(WithArcade, [new InstalledApp("other", "1", "flatpak", "r", "c", [], DateTimeOffset.UtcNow)], "x86_64"));
    }

    [Fact]
    public void A_pi_has_nothing_pending_because_the_app_is_not_offered_there()
    {
        Assert.Empty(AppUpdates.Pending(WithArcade, [Games(OldCores())], "aarch64"));
    }

    [Fact]
    public void A_core_with_another_checksum_is_pending_and_a_missing_other_core_says_emulator_files()
    {
        var changed = AppUpdates.Pending(WithArcade, [Games([.. OldCores(), new("mame2010_libretro.so", new string('0', 64))])], "x86_64");
        Assert.Equal("new arcade emulator", Assert.Single(changed).Reason);

        var snes = AppUpdates.Pending(WithArcade, [Games([new("fceumm_libretro.so", TestCatalog.Sha(TestCatalog.Nes)), new("mame2010_libretro.so", TestCatalog.Sha(TestCatalog.Mame))])], "x86_64");
        Assert.Equal("new emulator files", Assert.Single(snes).Reason);

        // A list without an arcade core names no arcade reason.
        var plain = AppUpdates.Pending(TestCatalog.Build(), [Games([new("fceumm_libretro.so", TestCatalog.Sha(TestCatalog.Nes))])], "x86_64");
        Assert.Equal("new emulator files", Assert.Single(plain).Reason);
    }

    [Fact]
    public void The_store_page_and_the_shared_function_agree()
    {
        var app = WithArcade.Find("games")!;
        foreach (var cores in new[] { OldCores(), AllCores(), new List<InstalledCore>() })
        {
            InstalledStore.Write(Paths, [Games(cores)]);
            var page = new AppPageViewModel(app, new MockAppsClient(), new Couchbox.Launcher.Pin.PinStore(new Couchbox.Launcher.Pin.PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") }), Paths, "x86_64");
            Assert.Equal(AppUpdates.Pending(WithArcade, InstalledStore.Read(Paths), "x86_64").Count == 1, page.NeedsUpdate);
        }
    }

    [Fact]
    public void The_report_says_whether_any_app_is_installed()
    {
        var source = new FixedCatalogSource(WithArcade);
        Assert.False(AppUpdates.Report(source, Paths, "x86_64").AnyInstalled);
        InstalledStore.Write(Paths, [Games(AllCores())]);
        var report = AppUpdates.Report(source, Paths, "x86_64");
        Assert.True(report.AnyInstalled);
        Assert.Empty(report.Pending);
    }
}

public class AutoAppUpdaterTests : AppsTestBase
{
    private readonly ScriptedApps _client;
    private readonly FixedCatalogSource _catalog = new(TestCatalog.BuildWithArcade());
    private readonly List<string> _lines = [];
    private bool _game;
    private bool _osBusy;
    private DateTimeOffset? _input;

    public AutoAppUpdaterTests()
    {
        _client = new ScriptedApps(Paths) { OnDone = () => InstallCores(AllCores()) };
        InstallCores(OldCores());
    }

    private static List<InstalledCore> OldCores() =>
        [new("fceumm_libretro.so", TestCatalog.Sha(TestCatalog.Nes)), new("snes9x_libretro.so", TestCatalog.Sha(TestCatalog.Snes))];

    private static List<InstalledCore> AllCores() => [.. OldCores(), new("mame2010_libretro.so", TestCatalog.Sha(TestCatalog.Mame))];

    private void InstallCores(List<InstalledCore> cores) =>
        InstalledStore.Write(Paths, [new InstalledApp("games", "1", "flatpak", "r", "c", cores, DateTimeOffset.UtcNow)]);

    private AutoAppUpdater Updater(string arch = "x86_64", TimeProvider? time = null, IAppsClient? client = null) => new(
        _catalog, client ?? _client, Paths, () => _game, () => _osBusy, arch, () => _input, time, _lines.Add,
        poll: TimeSpan.FromMilliseconds(1), jobLimit: TimeSpan.FromSeconds(10));

    [Fact]
    public async Task An_idle_box_updates_a_pending_app_and_logs_started_and_done_without_any_pin()
    {
        var cycle = await Updater().RunCycleAsync();
        Assert.Equal(AutoUpdateCycle.Done, cycle);
        Assert.Equal(["games"], _client.Installs);
        Assert.Equal(["couchbox-apps: auto update games started (new arcade emulator)", "couchbox-apps: auto update games done"], _lines);
        Assert.Empty(AppUpdates.Pending(_catalog.Catalog, InstalledStore.Read(Paths), "x86_64"));

        // Nothing left: the next cycle does nothing and says nothing.
        _lines.Clear();
        Assert.Equal(AutoUpdateCycle.Nothing, await Updater().RunCycleAsync());
        Assert.Empty(_lines);
        Assert.Single(_client.Installs);
    }

    [Fact]
    public async Task A_pi_does_nothing_and_logs_nothing()
    {
        var updater = Updater("aarch64");
        Assert.Equal(AutoUpdateCycle.Nothing, await updater.RunCycleAsync());
        Assert.Empty(_lines);
        Assert.Empty(_client.Installs);
    }

    [Fact]
    public async Task A_running_game_defers_the_update_logs_once_and_runs_when_the_game_is_over()
    {
        _game = true;
        var updater = Updater();
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(AutoUpdateCycle.Deferred, await updater.RunCycleAsync());
        }

        Assert.Empty(_client.Installs);
        Assert.Equal(["couchbox-apps: auto update games deferred (busy: game)"], _lines);

        _game = false;
        Assert.Equal(AutoUpdateCycle.Done, await updater.RunCycleAsync());
        Assert.Equal(["games"], _client.Installs);
        Assert.Contains("couchbox-apps: auto update games done", _lines);
    }

    [Fact]
    public async Task A_change_of_reason_inside_one_busy_period_is_not_logged_again_but_a_later_period_is()
    {
        _game = true;
        var updater = Updater();
        await updater.RunCycleAsync();
        _game = false;
        _osBusy = true;
        await updater.RunCycleAsync();
        Assert.Equal(["couchbox-apps: auto update games deferred (busy: game)"], _lines);

        _osBusy = false;
        Assert.Equal(AutoUpdateCycle.Done, await updater.RunCycleAsync());
        _lines.Clear();
        InstallCores(OldCores());
        _game = true;
        await updater.RunCycleAsync();
        Assert.Equal(["couchbox-apps: auto update games deferred (busy: game)"], _lines);
    }

    [Fact]
    public async Task An_os_update_in_progress_defers()
    {
        _osBusy = true;
        Assert.Equal(AutoUpdateCycle.Deferred, await Updater().RunCycleAsync());
        Assert.Empty(_client.Installs);
        Assert.Equal(["couchbox-apps: auto update games deferred (busy: update)"], _lines);
    }

    [Fact]
    public async Task An_apps_job_already_running_defers()
    {
        _client.ExternalJob = true;
        Assert.Equal(AutoUpdateCycle.Deferred, await Updater().RunCycleAsync());
        Assert.Empty(_client.Installs);
        Assert.Equal(["couchbox-apps: auto update games deferred (busy: apps)"], _lines);
    }

    [Fact]
    public async Task A_remote_press_in_the_last_two_minutes_defers_and_an_older_one_does_not()
    {
        _input = DateTimeOffset.UtcNow.AddSeconds(-30);
        var updater = Updater();
        Assert.Equal(AutoUpdateCycle.Deferred, await updater.RunCycleAsync());
        Assert.Equal(["couchbox-apps: auto update games deferred (busy: input)"], _lines);

        _input = DateTimeOffset.UtcNow.AddMinutes(-3);
        Assert.Equal(AutoUpdateCycle.Done, await updater.RunCycleAsync());
    }

    [Fact]
    public async Task The_helper_turning_us_away_when_the_job_slot_was_taken_meanwhile_counts_as_busy()
    {
        _client.Refuse = AppsResult.Fail(AppsCodes.Busy, AppsSentences.Busy);
        Assert.Equal(AutoUpdateCycle.Deferred, await Updater().RunCycleAsync());
        Assert.Contains("couchbox-apps: auto update games deferred (busy: apps)", _lines);
    }

    [Theory]
    [InlineData(AppsCodes.Offline, "offline")]
    [InlineData(AppsCodes.Space, "space")]
    [InlineData(AppsCodes.Failed, "failed")]
    public async Task A_refused_update_is_logged_with_its_kind_and_not_hidden_in_a_loop(string code, string kind)
    {
        _client.Refuse = AppsResult.Fail(code, "x");
        Assert.Equal(AutoUpdateCycle.Failed, await Updater().RunCycleAsync());
        Assert.Equal(["couchbox-apps: auto update games started (new arcade emulator)", $"couchbox-apps: auto update games failed: {kind}"], _lines);
        Assert.Empty(_client.Installs);
    }

    [Fact]
    public async Task A_job_that_ends_failed_is_logged_and_the_next_cycle_tries_again()
    {
        _client.JobFails = true;
        var updater = Updater();
        Assert.Equal(AutoUpdateCycle.Failed, await updater.RunCycleAsync());
        Assert.Contains("couchbox-apps: auto update games failed: job", _lines);

        _client.JobFails = false;
        Assert.Equal(AutoUpdateCycle.Done, await updater.RunCycleAsync());
        Assert.Equal(2, _client.Installs.Count);
    }

    [Fact]
    public async Task A_helper_that_cannot_be_reached_is_a_logged_failure_and_never_an_exception()
    {
        _client.Unreachable = true;
        Assert.Equal(AutoUpdateCycle.Failed, await Updater().RunCycleAsync());
        Assert.Contains("couchbox-apps: auto update games failed: failed", _lines);
    }

    [Fact]
    public async Task Anything_that_throws_is_caught()
    {
        _client.Throw = new InvalidOperationException("boom");
        Assert.Equal(AutoUpdateCycle.Failed, await Updater().RunCycleAsync());
        Assert.Contains("couchbox-apps: auto update games failed: InvalidOperationException", _lines);

        // A check that throws counts as busy; a log that throws is ignored.
        var updater = new AutoAppUpdater(_catalog, new ScriptedApps(Paths), Paths, () => throw new IOException(), () => false, "x86_64",
            log: _ => throw new IOException());
        Assert.Equal(AutoUpdateCycle.Deferred, await updater.RunCycleAsync());
    }

    [Fact]
    public async Task Only_one_update_runs_at_a_time()
    {
        _client.Gate = new TaskCompletionSource();
        var updater = Updater();
        var first = updater.RunCycleAsync();
        await Task.Delay(50);
        Assert.Equal(AutoUpdateCycle.Deferred, await updater.RunCycleAsync());
        _client.Gate.SetResult();
        Assert.Equal(AutoUpdateCycle.Done, await first);
        Assert.Single(_client.Installs);
    }

    [Fact]
    public async Task The_loop_starts_after_two_minutes_then_every_six_hours_and_a_failure_does_not_make_it_spin()
    {
        _client.Refuse = AppsResult.Fail(AppsCodes.Offline, "x");
        var time = new InstantTime();
        var updater = Updater(time: time);
        await updater.StartAsync(CancellationToken.None);
        await WaitUntil(() => time.Waits.Length >= 4);
        await updater.StopAsync(CancellationToken.None);
        Assert.Equal([AutoAppUpdater.StartDelay, AutoAppUpdater.Every, AutoAppUpdater.Every, AutoAppUpdater.Every], time.Waits.Take(4).ToArray());
        Assert.Equal(TimeSpan.FromMinutes(2), AutoAppUpdater.StartDelay);
        Assert.Equal(TimeSpan.FromHours(6), AutoAppUpdater.Every);
        Assert.Equal(TimeSpan.FromMinutes(1), AutoAppUpdater.RecheckBusyEvery);
    }

    [Fact]
    public async Task While_busy_the_loop_looks_again_every_minute_and_then_goes_back_to_six_hours()
    {
        _game = true;
        var time = new InstantTime();
        // The game ends while the third wait starts.
        time.OnDelay = _ =>
        {
            if (time.Waits.Length >= 3)
            {
                _game = false;
            }
        };
        var updater = Updater(time: time);
        await updater.StartAsync(CancellationToken.None);
        await WaitUntil(() => time.Waits.Length >= 5);
        await updater.StopAsync(CancellationToken.None);
        Assert.Equal(
            [AutoAppUpdater.StartDelay, AutoAppUpdater.RecheckBusyEvery, AutoAppUpdater.RecheckBusyEvery, AutoAppUpdater.Every],
            time.Waits.Take(4).ToArray());
        Assert.Single(_client.Installs);
        Assert.Single(_lines, l => l.Contains("deferred"));
    }

    private static async Task WaitUntil(Func<bool> done)
    {
        for (var i = 0; i < 400 && !done(); i++)
        {
            await Task.Delay(25);
        }

        Assert.True(done());
    }
}
