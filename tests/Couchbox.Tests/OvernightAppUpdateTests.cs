using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;
using Xunit;

namespace Couchbox.Tests;

/// <summary>
/// A clock whose timers fire at once and move it forward by the wait, so a night's waits and rechecks run in a moment and the
/// loop's own arithmetic is what is tested. Waits of an hour or more are "big": after <see cref="MaxBigWaits"/> of them the next
/// one never fires and <see cref="Blocked"/> completes, so a test can stop the loop where it wants.
/// </summary>
internal sealed class NightClock(DateTimeOffset start) : TimeProvider
{
    private readonly object _gate = new();
    private DateTimeOffset _now = start;
    private int _big;

    public int MaxBigWaits { get; set; } = 1;

    public List<TimeSpan> Delays { get; } = [];

    public TaskCompletionSource Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Called, after the clock moved, with the new time.</summary>
    public Action<DateTimeOffset>? OnAdvance { get; set; }

    public DateTimeOffset Now
    {
        get
        {
            lock (_gate)
            {
                return _now;
            }
        }
    }

    public override DateTimeOffset GetUtcNow() => Now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        DateTimeOffset after;
        lock (_gate)
        {
            if (dueTime == Timeout.InfiniteTimeSpan)
            {
                return new Timer0();
            }

            if (dueTime >= TimeSpan.FromHours(1) && ++_big > MaxBigWaits)
            {
                Delays.Add(dueTime);
                Blocked.TrySetResult();
                return new Timer0();
            }

            Delays.Add(dueTime);
            _now += dueTime;
            after = _now;
        }

        OnAdvance?.Invoke(after);
        ThreadPool.QueueUserWorkItem(_ => callback(state));
        return new Timer0();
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

    private sealed class Timer0 : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public class OvernightWindowTests
{
    private static readonly TimeZoneInfo Chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");

    private static DateTimeOffset Utc(int y, int mo, int d, int h, int mi) => new(y, mo, d, h, mi, 0, TimeSpan.Zero);

    private static string Local(DateTimeOffset at, TimeZoneInfo? zone = null) =>
        TimeZoneInfo.ConvertTime(at, zone ?? Chicago).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void The_window_is_ten_minutes_before_the_os_timer_for_one_hour_in_Chicago()
    {
        Assert.Equal(new TimeSpan(2, 50, 0), OvernightWindow.Start);
        Assert.Equal(TimeSpan.FromHours(1), OvernightWindow.Length);
        Assert.Equal("America/Chicago", OvernightWindow.ZoneId);
        Assert.Equal("America/Chicago", OvernightWindow.ResolveZone().Id);

        // The OS timer: 03:00 plus up to 45 minutes, so its latest start (03:45) is inside the window and its earliest is after it opens.
        var timer = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/etc/systemd/system/couchbox-update.timer"));
        Assert.Contains("OnCalendar=*-*-* 03:00:00 America/Chicago", timer);
        Assert.Contains("RandomizedDelaySec=45min", timer);
        Assert.True(new TimeSpan(3, 0, 0) - OvernightWindow.Start == TimeSpan.FromMinutes(10));
        Assert.True(new TimeSpan(3, 45, 0) < OvernightWindow.Start + OvernightWindow.Length);
    }

    [Fact]
    public void From_midday_the_next_window_opens_at_0250_that_night()
    {
        var (open, close) = OvernightWindow.NextAfter(Utc(2026, 12, 11, 18, 0), Chicago);
        Assert.Equal("2026-12-12 02:50", Local(open));
        Assert.Equal("2026-12-12 03:50", Local(close));
        Assert.Equal(Utc(2026, 12, 12, 8, 50), open);
        Assert.Equal(TimeSpan.FromHours(1), close - open);
    }

    [Fact]
    public void Inside_the_window_it_is_the_open_one_and_after_it_the_next_night_is_next()
    {
        var inside = OvernightWindow.NextAfter(Utc(2026, 12, 12, 9, 10), Chicago);
        Assert.Equal(Utc(2026, 12, 12, 8, 50), inside.Open);

        // The very start counts as inside, the very end as after.
        Assert.Equal(Utc(2026, 12, 12, 8, 50), OvernightWindow.NextAfter(Utc(2026, 12, 12, 8, 50), Chicago).Open);
        Assert.Equal(Utc(2026, 12, 13, 8, 50), OvernightWindow.NextAfter(Utc(2026, 12, 12, 9, 50), Chicago).Open);
        Assert.Equal(Utc(2026, 12, 13, 8, 50), OvernightWindow.NextAfter(Utc(2026, 12, 12, 12, 0), Chicago).Open);

        // Just after midnight local is still "tonight".
        Assert.Equal(Utc(2026, 12, 12, 8, 50), OvernightWindow.NextAfter(Utc(2026, 12, 12, 6, 30), Chicago).Open);
    }

    [Fact]
    public void Spring_forward_night_opens_at_the_same_moment_summer_0250_would_and_closes_at_0350_summer_time()
    {
        // 2027-03-14: 02:00 jumps to 03:00 in Chicago, so 02:50 does not exist.
        var (open, close) = OvernightWindow.NextAfter(Utc(2027, 3, 13, 18, 0), Chicago);
        Assert.Equal(Utc(2027, 3, 14, 7, 50), open);
        Assert.Equal(Utc(2027, 3, 14, 8, 50), close);
        Assert.Equal("2027-03-14 03:50", Local(close));
        Assert.Equal(TimeSpan.FromHours(1), close - open);

        // The night after is the normal one again and is not skipped.
        Assert.Equal(Utc(2027, 3, 15, 7, 50), OvernightWindow.NextAfter(close, Chicago).Open);
    }

    [Fact]
    public void Fall_back_night_is_a_normal_0250_and_the_night_before_and_after_are_a_day_apart_in_local_time()
    {
        // 2026-11-01: 02:00 CDT falls back to 01:00 CST, so 02:50 is the winter one.
        var (open, close) = OvernightWindow.NextAfter(Utc(2026, 10, 31, 18, 0), Chicago);
        Assert.Equal("2026-11-01 02:50", Local(open));
        Assert.Equal(Utc(2026, 11, 1, 8, 50), open);
        Assert.Equal(TimeSpan.FromHours(1), close - open);
        Assert.Equal("2026-11-02 02:50", Local(OvernightWindow.NextAfter(close, Chicago).Open));
    }

    [Fact]
    public void A_zone_where_0250_happens_twice_opens_at_the_first_one_and_one_where_it_is_skipped_does_not_throw()
    {
        // UTC+0 winter, DST (+1) from Mar 1 02:00 until Nov 1 03:00 DST time (back to 02:00): 02:50 is skipped in March and doubled in November.
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2020, 1, 1), DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 3, 0, 0), 11, 1));
        var zone = TimeZoneInfo.CreateCustomTimeZone("test-zone", TimeSpan.Zero, "test", "test", "test dst", [rule]);

        var november = OvernightWindow.On(new DateTime(2026, 11, 1), zone);
        Assert.Equal(Utc(2026, 11, 1, 1, 50), november.Open);

        var march = OvernightWindow.On(new DateTime(2026, 3, 1), zone);
        Assert.Equal(march.Open + TimeSpan.FromHours(1), march.Close);
        var next = OvernightWindow.NextAfter(Utc(2026, 2, 28, 12, 0), zone);
        Assert.True(next.Open > Utc(2026, 2, 28, 12, 0));
    }

    [Fact]
    public void Every_night_of_a_year_has_a_window_of_one_hour_and_walking_window_to_window_never_stands_still_or_skips()
    {
        var at = Utc(2026, 12, 11, 18, 0);
        var seen = new HashSet<DateTimeOffset>();
        for (var i = 0; i < 400; i++)
        {
            var (open, close) = OvernightWindow.NextAfter(at, Chicago);
            Assert.True(seen.Add(open));
            Assert.Equal(TimeSpan.FromHours(1), close - open);
            Assert.True(close > at);
            var gap = open - at;
            Assert.InRange(gap, TimeSpan.Zero, TimeSpan.FromHours(49));
            at = close;
        }

        // 400 steps are 400 consecutive nights.
        Assert.InRange(at, Utc(2028, 1, 10, 0, 0), Utc(2028, 1, 20, 0, 0));
    }

    [Fact]
    public void A_fixed_offset_zone_and_the_local_fallback_both_work()
    {
        var utc = OvernightWindow.NextAfter(Utc(2026, 6, 1, 12, 0), TimeZoneInfo.Utc);
        Assert.Equal(Utc(2026, 6, 2, 2, 50), utc.Open);
        Assert.Equal(Utc(2026, 6, 2, 3, 50), utc.Close);

        var local = OvernightWindow.NextAfter(Utc(2026, 6, 1, 12, 0), TimeZoneInfo.Local);
        Assert.Equal(TimeSpan.FromHours(1), local.Close - local.Open);
    }
}

public class OvernightAutoAppUpdaterTests : AppsTestBase
{
    private static readonly TimeZoneInfo Chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    private static readonly DateTimeOffset Midday = new(2026, 12, 11, 18, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Open1 = new(2026, 12, 12, 8, 50, 0, TimeSpan.Zero);

    private readonly ScriptedApps _client;
    private readonly FixedCatalogSource _catalog = new(TestCatalog.BuildWithArcade());
    private readonly List<string> _lines = [];
    private readonly object _gate = new();
    private bool _game;
    private DateTimeOffset? _input;
    private DateTimeOffset? _doneAt;
    private NightClock _clock = null!;

    public OvernightAutoAppUpdaterTests()
    {
        _client = new ScriptedApps(Paths);
    }

    private static List<InstalledCore> OldCores() =>
        [new("fceumm_libretro.so", TestCatalog.Sha(TestCatalog.Nes)), new("snes9x_libretro.so", TestCatalog.Sha(TestCatalog.Snes))];

    private static List<InstalledCore> AllCores() => [.. OldCores(), new("mame2010_libretro.so", TestCatalog.Sha(TestCatalog.Mame))];

    private void InstallCores(List<InstalledCore> cores) =>
        InstalledStore.Write(Paths, [new InstalledApp("games", "1", "flatpak", "r", "c", cores, DateTimeOffset.UtcNow)]);

    private string[] Lines()
    {
        lock (_gate)
        {
            return [.. _lines];
        }
    }

    private async Task RunAsync(DateTimeOffset start, int bigWaits, TimeZoneInfo? zone = null, Func<DateTimeOffset?>? input = null, string arch = "x86_64")
    {
        _client.OnDone = () =>
        {
            _doneAt = _clock.Now;
            InstallCores(AllCores());
        };
        _clock.MaxBigWaits = bigWaits;
        var updater = new AutoAppUpdater(
            _catalog, _client, Paths, () => _game, () => false, arch, input ?? (() => _input), _clock,
            line =>
            {
                lock (_gate)
                {
                    _lines.Add(line);
                }
            },
            poll: TimeSpan.FromMilliseconds(1), jobLimit: TimeSpan.FromSeconds(10), zone: zone ?? Chicago);
        await updater.StartAsync(CancellationToken.None);
        await _clock.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await updater.StopAsync(CancellationToken.None);
    }

    private void Prepare(DateTimeOffset start, Action<DateTimeOffset>? onAdvance = null) =>
        _clock = new NightClock(start) { OnAdvance = onAdvance };

    [Fact]
    public async Task The_start_check_runs_after_two_minutes_then_the_next_wait_is_to_the_nightly_window_and_never_six_hours()
    {
        InstallCores(OldCores());
        Prepare(Midday);
        await RunAsync(Midday, bigWaits: 2);

        Assert.Equal(["games"], _client.Installs);
        var lines = Lines();
        Assert.Equal("couchbox-apps: auto update games started (new arcade emulator)", lines[0]);
        Assert.Equal("couchbox-apps: auto update games done", lines[1]);
        Assert.Equal("couchbox-apps: next overnight app check 2026-12-12 02:50 (America/Chicago)", lines[2]);
        Assert.Equal("couchbox-apps: next overnight app check 2026-12-13 02:50 (America/Chicago)", lines[3]);

        var waits = _clock.Waits;
        Assert.Equal(AutoAppUpdater.StartDelay, waits[0]);
        // (The few milliseconds are the install's own polling.)
        Assert.InRange((Open1 - (Midday + AutoAppUpdater.StartDelay) - waits[1]).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(1));
        // Nothing was left to do when the window opened, so the next wait is to the next 02:50: a day, not 6 hours.
        Assert.Equal(TimeSpan.FromHours(24), waits[2]);
        Assert.DoesNotContain(TimeSpan.FromHours(6), _clock.Delays);
        Assert.Single(_client.Installs);
    }

    [Fact]
    public async Task In_the_window_a_press_ten_minutes_ago_waits_until_it_is_thirty_minutes_old_then_updates_once()
    {
        // Nothing is pending at the start check; an app part arrives during the day and is there when the window opens.
        InstallCores(AllCores());
        var pending = false;
        Prepare(Midday, now =>
        {
            if (!pending && now >= Open1)
            {
                pending = true;
                InstallCores(OldCores());
            }
        });
        // Someone pressed a key ten minutes before the window opens... and again never.
        _input = Open1.AddMinutes(-10);
        await RunAsync(Midday, bigWaits: 1);

        Assert.Equal(["games"], _client.Installs);
        // 02:40 + 30 minutes = 03:10: the window cycle that ran at or after 03:10 did it.
        Assert.NotNull(_doneAt);
        Assert.InRange(_doneAt!.Value, Open1.AddMinutes(20), Open1.AddMinutes(25));
        Assert.Single(Lines(), l => l == "couchbox-apps: auto update games deferred (busy: input)");
        var rechecks = _clock.Delays.Count(d => d == AutoAppUpdater.RecheckBusyEvery);
        Assert.InRange(rechecks, 19, 21);
        Assert.Contains("couchbox-apps: auto update games done", Lines());
    }

    [Fact]
    public async Task The_start_check_still_uses_the_two_minute_rule_so_a_press_five_minutes_ago_does_not_hold_it()
    {
        InstallCores(OldCores());
        _input = Midday.AddMinutes(-5);
        Prepare(Midday);
        await RunAsync(Midday, bigWaits: 1);
        Assert.Equal(["games"], _client.Installs);
        Assert.DoesNotContain(Lines(), l => l.Contains("busy"));
    }

    [Fact]
    public async Task Busy_rechecks_every_minute_stop_when_the_window_closes_and_the_loop_waits_for_the_next_night()
    {
        InstallCores(AllCores());
        var started = false;
        Prepare(Midday, now =>
        {
            if (!started && now >= Open1)
            {
                started = true;
                InstallCores(OldCores());
                _game = true;
            }
        });
        await RunAsync(Midday, bigWaits: 1);

        Assert.Empty(_client.Installs);
        var lines = Lines();
        Assert.Equal(1, lines.Count(l => l == "couchbox-apps: auto update games deferred (busy: game)"));
        Assert.Equal(1, lines.Count(l => l == "couchbox-apps: overnight window closed; games still pending (busy: game)"));
        Assert.InRange(_clock.Delays.Count(d => d == AutoAppUpdater.RecheckBusyEvery), 58, 60);
        // The closing line is followed by the wait for the next night (the one that is held back here).
        var close = Array.IndexOf(lines, "couchbox-apps: overnight window closed; games still pending (busy: game)");
        Assert.Equal("couchbox-apps: next overnight app check 2026-12-13 02:50 (America/Chicago)", lines[close + 1]);
        // No cycle ran after the window closed (03:50): the clock never went past it before the wait.
        Assert.True(_clock.Now < Open1.AddHours(1) + TimeSpan.FromMinutes(2));
    }

    [Fact]
    public async Task A_failure_in_the_window_is_logged_and_waits_for_the_next_window_with_no_loop()
    {
        InstallCores(OldCores());
        _client.Refuse = AppsResult.Fail(AppsCodes.Offline, "x");
        Prepare(Midday);
        await RunAsync(Midday, bigWaits: 1);

        var lines = Lines();
        // The start check and the first night each tried once.
        Assert.Equal(2, lines.Count(l => l == "couchbox-apps: auto update games failed: offline"));
        Assert.Equal(2, lines.Count(l => l == "couchbox-apps: auto update games started (new arcade emulator)"));
        Assert.DoesNotContain(AutoAppUpdater.RecheckBusyEvery, _clock.Delays);
        Assert.Empty(_client.Installs);
    }

    [Fact]
    public async Task A_launcher_that_starts_inside_the_window_checks_at_once_and_then_waits_for_the_next_night()
    {
        var inside = new DateTimeOffset(2026, 12, 12, 8, 53, 0, TimeSpan.Zero);
        InstallCores(OldCores());
        Prepare(inside);
        await RunAsync(inside, bigWaits: 1);

        Assert.Equal(["games"], _client.Installs);
        var lines = Lines();
        Assert.Contains("couchbox-apps: auto update games done", lines);
        // The window this start check fell into is handled: the next wait is for the night after.
        Assert.DoesNotContain("couchbox-apps: next overnight app check 2026-12-12 02:50 (America/Chicago)", lines);
        Assert.Contains("couchbox-apps: next overnight app check 2026-12-13 02:50 (America/Chicago)", lines);
    }

    [Fact]
    public async Task Nothing_pending_logs_only_the_schedule_and_a_pi_does_nothing_at_all()
    {
        InstallCores(AllCores());
        Prepare(Midday);
        await RunAsync(Midday, bigWaits: 1);
        Assert.Empty(_client.Installs);
        Assert.All(Lines(), l => Assert.StartsWith("couchbox-apps: next overnight app check", l));

        // aarch64: the app is not offered, so nothing is pending, nothing is installed and only the schedule is ever logged.
        var pi = new OvernightAutoAppUpdaterTests();
        pi.InstallCores(OldCores());
        pi.Prepare(Midday);
        await pi.RunAsync(Midday, bigWaits: 1, arch: "aarch64");
        Assert.Empty(pi._client.Installs);
        Assert.All(pi.Lines(), l => Assert.StartsWith("couchbox-apps: next overnight app check", l));
        pi.Dispose();
    }

    [Fact]
    public async Task The_loop_crosses_the_spring_forward_night_without_skipping_or_spinning()
    {
        var start = new DateTimeOffset(2027, 3, 13, 18, 0, 0, TimeSpan.Zero);
        InstallCores(AllCores());
        Prepare(start);
        await RunAsync(start, bigWaits: 3);

        // Three nights in a row (13th to 14th, 14th to 15th, 15th to 16th) and nothing else.
        Assert.Equal(4, Lines().Length);
        Assert.Empty(_clock.Delays.Where(d => d == AutoAppUpdater.RecheckBusyEvery));
        var gaps = _clock.Waits.Skip(1).ToArray();
        Assert.Equal(new DateTimeOffset(2027, 3, 14, 7, 50, 0, TimeSpan.Zero) - (start + AutoAppUpdater.StartDelay), gaps[0]);
        // 07:50 UTC (the spring forward window) to the next 07:50 UTC (02:50 summer time): a day, then another night after that.
        Assert.Equal(TimeSpan.FromHours(24), gaps[1]);
        Assert.Equal(TimeSpan.FromHours(24), gaps[2]);
    }

    [Fact]
    public async Task The_zone_can_be_injected()
    {
        InstallCores(AllCores());
        Prepare(Midday);
        await RunAsync(Midday, bigWaits: 1, zone: TimeZoneInfo.Utc);
        Assert.Contains("couchbox-apps: next overnight app check 2026-12-12 02:50 (UTC)", Lines());
    }
}

/// <summary>An apps helper whose status says "running" for a few looks and then idle (or is never reachable).</summary>
internal sealed class StatusScript(int runningLooks, bool unreachable = false) : IAppsClient
{
    private int _looks;

    public int Looks => Volatile.Read(ref _looks);

    public Task RefreshFeedAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task<AppsResult> RestartLauncherAsync(CancellationToken ct = default) => Task.FromResult(AppsResult.Success(AppsJobStatus.Idle));

    public Task<AppsResult> RemoveAsync(string id, CancellationToken ct = default) => Task.FromResult(AppsResult.Fail(AppsCodes.Invalid, "no"));

    public Task<AppsResult> InstallAsync(string id, CancellationToken ct = default) => Task.FromResult(AppsResult.Fail(AppsCodes.Invalid, "no"));

    public Task<AppsJobStatus?> StatusAsync(CancellationToken ct = default)
    {
        var looks = Interlocked.Increment(ref _looks);
        if (unreachable)
        {
            return Task.FromResult<AppsJobStatus?>(null);
        }

        return Task.FromResult<AppsJobStatus?>(looks <= runningLooks
            ? new AppsJobStatus(AppsJobStates.Running, AppsJobKinds.Install, "games", AppsPhases.Downloading, 30)
            : AppsJobStatus.Idle);
    }
}
