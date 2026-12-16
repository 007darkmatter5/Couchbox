using Couchbox.Launcher.Apps;

namespace Couchbox.Launcher.Updates;

/// <summary>
/// What the Settings screen talks to. Checking runs in this process. Installing
/// needs root, so it only drops a request file that a systemd path unit turns
/// into the root updater; progress comes back through status.json.
/// </summary>
/// <summary>One line on the Updates screen for an app, with its own What's new items under it (only when it has more than one).</summary>
public sealed record AppUpdateRow(string Id, string Line, IReadOnlyList<string> Notes);

public sealed class UpdateService
{
    private static readonly TimeSpan RequestGrace = TimeSpan.FromSeconds(30);

    /// <summary>The whole check, even if the checker ignores its token. Under the 60 s "Checking…" expiry.</summary>
    public static readonly TimeSpan DefaultCheckTimeout = TimeSpan.FromSeconds(50);

    private readonly UpdatePaths _paths;
    private readonly IUpdateChecker _checker;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private UpdateStatus _local;
    private DateTimeOffset _localAt = DateTimeOffset.MinValue;
    private DateTimeOffset? _requestedAt;
    private StatusFile? _root;
    private readonly TimeSpan _checkTimeout;
    private readonly Action<string> _log;
    private int _generation;
    private UpdateStatus _shown;
    private readonly IAppsClient? _apps;
    private readonly Func<AppUpdateReport>? _appReport;
    private readonly TimeSpan _appsPoll;
    private readonly TimeSpan _appsLimit;
    private readonly Func<string, bool>? _appRunning;
    private readonly Func<bool>? _launcherStale;
    private readonly Func<CancellationToken, Task>? _refreshAppList;
    private IReadOnlyList<string> _appFailures = [];

    public UpdateService(
        UpdatePaths paths,
        IUpdateChecker checker,
        TimeProvider? time = null,
        TimeSpan? checkTimeout = null,
        Action<string>? log = null,
        IAppsClient? apps = null,
        Func<AppUpdateReport>? appReport = null,
        TimeSpan? appsPoll = null,
        TimeSpan? appsLimit = null,
        Func<string, bool>? appRunning = null,
        Func<bool>? launcherStale = null,
        Func<CancellationToken, Task>? refreshAppList = null)
    {
        _refreshAppList = refreshAppList;
        _launcherStale = launcherStale;
        _appRunning = appRunning;
        _apps = apps;
        _appReport = appReport;
        _appsPoll = appsPoll ?? AppJobRunner.DefaultPoll;
        _appsLimit = appsLimit ?? AppJobRunner.DefaultLimit;
        _paths = paths;
        _checker = checker;
        _time = time ?? TimeProvider.System;
        _checkTimeout = checkTimeout ?? DefaultCheckTimeout;
        _log = log ?? Console.Error.WriteLine;
        CurrentVersion = VersionInfo.Read(paths);

        var last = UpdateRecord.Load(paths.StateFile).LastResult;
        _local = last is { Kind: LastResult.RolledBack }
            ? new UpdateStatus(UpdateState.RolledBack, last.BackTo ?? CurrentVersion.ToString())
            : UpdateStatus.Idle;
        _shown = _local;
    }

    public SemVer CurrentVersion { get; }

    public event Action? Changed;

    public UpdateStatus Status
    {
        get
        {
            lock (_gate)
            {
                return StatusFile.Resolve(_local, _localAt, _root, _time.GetUtcNow());
            }
        }
    }

    public bool Busy => Status.Busy;

    /// <summary>The last Update now (its app part and the request). Tests await it.</summary>
    public Task Work { get; private set; } = Task.CompletedTask;

    /// <summary>Installed apps that need an update, and whether any app is installed. Read from disk each time; empty without a Store.</summary>
    public AppUpdateReport Apps
    {
        get
        {
            try
            {
                return _appReport?.Invoke() ?? AppUpdateReport.None;
            }
            catch (Exception)
            {
                return AppUpdateReport.None;
            }
        }
    }

    /// <summary>One plain line per app that needs an update: "Retro Games: new arcade emulator". Not shown while an update runs.</summary>
    public IReadOnlyList<string> AppLines => AppRows.Select(r => r.Line).ToList();

    /// <summary>
    /// The same, with each app's own What's new list under it when there are several notes. An app piece that needs a newer Couchbox says
    /// so, and says "installs right after" only while a Couchbox update is actually ready.
    /// </summary>
    public IReadOnlyList<AppUpdateRow> AppRows
    {
        get
        {
            if (Busy)
            {
                return [];
            }

            var couchboxReady = Status.State == UpdateState.Available;
            return Apps.Pending.Select(p => new AppUpdateRow(p.Id, p.Describe(couchboxReady), p.ListedNotes)).ToList();
        }
    }

    /// <summary>Apps whose update did not work the last time Update now ran: "Retro Games update didn't work. Kept the old version."</summary>
    public IReadOnlyList<string> AppFailures
    {
        get
        {
            lock (_gate)
            {
                return _appFailures;
            }
        }
    }

    public string Message => Words(Status, Apps);

    private string Words(UpdateStatus status, AppUpdateReport apps)
    {
        var text = StatusText.Message(status, _time.LocalTimeZone);
        // With apps on the box, the line says which thing is ready: "Couchbox 0.7.3 is ready" (the apps have lines of their own).
        if (status.State == UpdateState.Available && apps.AnyInstalled && text.StartsWith("Version ", StringComparison.Ordinal))
        {
            return "Couchbox " + text["Version ".Length..];
        }

        if (status.State != UpdateState.UpToDate || !text.StartsWith(StatusText.UpToDate, StringComparison.Ordinal))
        {
            return text;
        }

        // Couchbox itself is current: say so about the apps too (or only about Couchbox while an app has something new).
        var head = apps.Pending.Count > 0 ? "Couchbox is up to date" : apps.AnyInstalled ? "Couchbox and your apps are up to date" : StatusText.UpToDate;
        var rest = text[StatusText.UpToDate.Length..];
        return head + (rest.Length == 0 && head != StatusText.UpToDate ? "." : rest);
    }

    public async Task CheckAsync()
    {
        if (Busy)
        {
            return;
        }

        var mine = SetLocal(new UpdateStatus(UpdateState.Checking));
        try
        {
            // The signed online app list is looked at in the same breath (at most a few seconds; nothing here can fail the check).
            var listRefresh = RefreshAppListAsync();
            var result = await RunCheckAsync();
            await listRefresh;
            var saved = result.SavedListAt?.ToUnixTimeSeconds() ?? 0;
            SetLocalFor(mine, result.Offer is null
                ? new UpdateStatus(UpdateState.UpToDate, SavedListAt: saved)
                : new UpdateStatus(UpdateState.Available, result.Offer.Version.ToString(), SavedListAt: saved, Notes: result.Offer.Notes));
        }
        catch (FeedRateLimitedException e)
        {
            _log($"couchbox-update: rate limited, retry in {e.RetryMinutes} min");
            SetLocalFor(mine, new UpdateStatus(UpdateState.RateLimited, RetryMinutes: e.RetryMinutes));
        }
        catch (Exception e)
        {
            // Offline, a bad feed, a timeout: all of them are just "can't check right now".
            _log(FailureLine(e));
            SetLocalFor(mine, new UpdateStatus(UpdateState.CheckFailed));
        }
    }

    private async Task RefreshAppListAsync()
    {
        if (_refreshAppList is null)
        {
            return;
        }

        try
        {
            using var cap = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            await _refreshAppList(cap.Token);
        }
        catch (Exception e)
        {
            _log($"couchbox-update: app list not refreshed: {e.GetType().Name}");
        }
    }

    /// <summary>Runs the checker but gives up after the check timeout, whether or not it listens to its token.</summary>
    private async Task<UpdateCheckResult> RunCheckAsync()
    {
        using var cts = new CancellationTokenSource();
        using var delayCts = new CancellationTokenSource();
        var work = _checker is IDetailedUpdateChecker detailed
            ? detailed.CheckDetailedAsync(cts.Token)
            : WrapAsync(_checker.CheckAsync(cts.Token));
        var delay = Task.Delay(_checkTimeout, _time, delayCts.Token);
        if (await Task.WhenAny(work, delay) != work)
        {
            cts.Cancel();
            _ = work.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); // abandoned: ignore its end
            throw new TimeoutException($"no answer after {(int)_checkTimeout.TotalSeconds}s");
        }

        delayCts.Cancel();
        return await work;
    }

    private static async Task<UpdateCheckResult> WrapAsync(Task<UpdateOffer?> offer) => new(await offer);

    private static string FailureLine(Exception e)
    {
        var code = e is HttpRequestException { StatusCode: { } status } ? $"HTTP {(int)status}: " : string.Empty;
        var message = e.Message.ReplaceLineEndings(" ");
        return $"couchbox-update: check failed: {e.GetType().Name}: {code}{message}";
    }

    /// <summary>
    /// Update now. Installed apps that need an update go first (they are quick, and the OS update restarts the box), then
    /// the root updater is asked to look for a newer version and install it, which works even when nothing is known yet.
    /// When the last check said Couchbox is up to date and only apps are pending, only the apps are updated: no request, no restart.
    /// </summary>
    public Task UpdateNowAsync()
    {
        if (Busy)
        {
            return Task.CompletedTask;
        }

        lock (_gate)
        {
            _appFailures = [];
        }

        // An app piece that needs a newer Couchbox waits for it: Couchbox goes first, the app installs by itself after the restart.
        var pending = _apps is null ? [] : Apps.Pending.Where(p => !p.NeedsCouchbox).ToList();
        if (pending.Count == 0)
        {
            RequestOs();
            return Task.CompletedTask;
        }

        var osWanted = Status.State != UpdateState.UpToDate;
        var mine = SetLocal(new UpdateStatus(UpdateState.UpdatingApps, Percent: 0, AppName: pending[0].Name));
        Work = Task.Run(() => UpdateAppsThenAsync(pending, osWanted, mine));
        return Task.CompletedTask;
    }

    private async Task UpdateAppsThenAsync(IReadOnlyList<PendingAppUpdate> pending, bool osWanted, int generation)
    {
        var failed = false;
        var failures = new List<string>();
        try
        {
            foreach (var app in pending)
            {
                SetLocalFor(generation, new UpdateStatus(UpdateState.UpdatingApps, Percent: 0, AppName: app.Name));
                if (_appRunning?.Invoke(app.Id) == true)
                {
                    // An app that is open (Plex) is never updated under the person; the automatic update does it later.
                    failed = true;
                    _log($"couchbox-apps: update now {app.Id} skipped: open");
                    continue;
                }

                // A job that is already running (the Store, the automatic update) finishes first.
                if (!await AppJobRunner.WaitFreeAsync(_apps!, _time, _appsPoll, _appsLimit, CancellationToken.None))
                {
                    failed = true;
                    _log($"couchbox-apps: update now {app.Id} failed: busy");
                    continue;
                }

                var outcome = await AppJobRunner.UpdateAsync(
                    _apps!, app.Id, _time, _appsPoll, _appsLimit,
                    percent => SetLocalFor(generation, new UpdateStatus(UpdateState.UpdatingApps, Percent: percent, AppName: app.Name)));
                if (!outcome.Done && Apps.Pending.All(p => p.Id != app.Id) && !outcome.Busy)
                {
                    outcome = AppJobOutcome.Finished;
                }

                if (!outcome.Done)
                {
                    failed = true;
                    failures.Add(AppsSentences.CouldNotUpdateApp(app.Name));
                    _log($"couchbox-apps: update now {app.Id} failed: {outcome.Kind}");
                }
            }
        }
        catch (Exception e)
        {
            failed = true;
            _log($"couchbox-apps: update now failed: {e.GetType().Name}");
        }

        lock (_gate)
        {
            _appFailures = failures;
        }

        if (osWanted)
        {
            // An app that could not be updated does not hold the Couchbox update back; it is tried again by the automatic update.
            RequestOs();
        }
        else
        {
            SetLocalFor(generation, failed ? new UpdateStatus(UpdateState.InstallFailed) : new UpdateStatus(UpdateState.UpToDate));
            await RestartLauncherIfStaleAsync();
        }
    }

    /// <summary>When an app piece on disk is newer than the one the launcher opened, restart the launcher (a few seconds, not the box).</summary>
    public async Task RestartLauncherIfStaleAsync()
    {
        try
        {
            if (_apps is not null && _launcherStale?.Invoke() == true)
            {
                _log("couchbox-apps: restarting the launcher for new app screens");
                await _apps.RestartLauncherAsync();
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-apps: could not restart the launcher: {e.GetType().Name}");
        }
    }

    private void RequestOs()
    {
        try
        {
            Directory.CreateDirectory(_paths.RunDir);
            File.WriteAllText(_paths.RequestFile, "now\n");
            lock (_gate)
            {
                _requestedAt = _time.GetUtcNow();
            }

            SetLocal(new UpdateStatus(UpdateState.Checking));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SetLocal(new UpdateStatus(UpdateState.InstallFailed));
        }
    }

    /// <summary>Re-read status.json. The Settings page calls this about once a second.</summary>
    public void Refresh()
    {
        var root = StatusFile.Read(_paths.StatusFile);
        var changed = false;
        lock (_gate)
        {
            _root = root;
            var now = _time.GetUtcNow();
            if (_requestedAt is { } requested)
            {
                if (root is not null && DateTimeOffset.FromUnixTimeSeconds(root.UpdatedAt) >= requested.AddSeconds(-1))
                {
                    _requestedAt = null;
                }
                else if (now - requested > RequestGrace)
                {
                    // Nothing picked the request up. Say so instead of spinning forever.
                    _requestedAt = null;
                    _local = new UpdateStatus(UpdateState.InstallFailed);
                    _localAt = now;
                    _generation++;
                }
            }

            // Compared with what was last shown, not with a moment ago, so a status that merely
            // expired with the clock (an old "Checking…") still repaints.
            var after = StatusFile.Resolve(_local, _localAt, _root, now);
            changed = _shown != after;
            _shown = after;
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Sets the launcher's own status and returns its generation, so a late result can tell it is old.</summary>
    private int SetLocal(UpdateStatus status)
    {
        int generation;
        lock (_gate)
        {
            _local = status;
            _localAt = _time.GetUtcNow();
            generation = ++_generation;
            _shown = StatusFile.Resolve(_local, _localAt, _root, _localAt);
        }

        Changed?.Invoke();
        return generation;
    }

    /// <summary>Sets the status only if nothing newer has been set since <paramref name="generation"/>.</summary>
    private void SetLocalFor(int generation, UpdateStatus status)
    {
        lock (_gate)
        {
            if (_generation != generation)
            {
                return;
            }

            _local = status;
            _localAt = _time.GetUtcNow();
            _shown = StatusFile.Resolve(_local, _localAt, _root, _localAt);
        }

        Changed?.Invoke();
    }
}

/// <summary>
/// Stamps /run/couchbox/last-input when the keyboard or a pad is used, so the
/// overnight update can leave a box alone that is being watched.
/// </summary>
public static class InputActivity
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(10);
    private static long _lastTicks;

    public static void Touch(UpdatePaths? paths = null)
    {
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastTicks);
        if (last != 0 && now - last < Every.TotalMilliseconds)
        {
            return;
        }

        Interlocked.Exchange(ref _lastTicks, now);
        paths ??= UpdatePaths.Default;
        try
        {
            if (!Directory.Exists(paths.RunDir))
            {
                return;
            }

            File.WriteAllBytes(paths.LastInputFile, []);
            File.SetLastWriteTimeUtc(paths.LastInputFile, DateTime.UtcNow);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
