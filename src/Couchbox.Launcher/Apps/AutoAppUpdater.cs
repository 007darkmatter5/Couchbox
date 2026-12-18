using Couchbox.Launcher.Apps.Host;
using Microsoft.Extensions.Hosting;

namespace Couchbox.Launcher.Apps;

public enum AutoUpdateCycle
{
    /// <summary>No installed app needs an update (always the case on a Pi).</summary>
    Nothing,

    /// <summary>Something is playing or updating: look again in a minute.</summary>
    Deferred,

    /// <summary>Every pending app was updated.</summary>
    Done,

    /// <summary>An update failed (offline, no room, ...): the next regular cycle tries again.</summary>
    Failed,
}

/// <summary>
/// Keeps installed Store apps (Retro Games) up to date without anyone pressing Update. It runs the same install
/// request the Store's Update button sends (no PIN: nothing new is installed, an app that is already there gets its
/// missing pieces). One check runs shortly after the launcher starts (which is the first start after an OS update, and an
/// OS update can bring new app parts); it starts nothing while a game plays, an OS update or apps job runs, or someone pressed
/// a remote or pad key in the last 2 minutes, and looks again every minute while busy. After that, routine checks run only in
/// the nightly window (<see cref="OvernightWindow"/>: 02:50 to 03:50 America/Chicago, ahead of the overnight OS update),
/// with the overnight update's own idle rules: no game, no OS update, no apps job, and no input in the last 30 minutes.
/// While busy it looks again every minute until the window closes, then waits for the next night; nothing pending means
/// waiting for the next night. Failures are logged and retried at the next window (or the next launcher start), never in a
/// loop. It never interrupts a game or someone using the box, and nothing here ever throws into the launcher.
/// </summary>
public sealed class AutoAppUpdater : BackgroundService
{
    public static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan RecheckBusyEvery = TimeSpan.FromMinutes(1);

    /// <summary>The start check: a remote or pad press this recent means someone is at the TV.</summary>
    public static readonly TimeSpan QuietAfterInput = TimeSpan.FromMinutes(2);

    /// <summary>In the nightly window: the same quiet time as the overnight OS update (<see cref="Updates.UpdaterCli.Quiet"/>, 30 minutes).</summary>
    public static readonly TimeSpan OvernightQuietAfterInput = Updates.UpdaterCli.Quiet;

    private readonly ICatalogSource _catalog;
    private readonly IAppsClient _client;
    private readonly AppsPaths _paths;
    private readonly string _arch;
    private readonly Func<bool> _gameRunning;
    private readonly Func<bool> _osUpdateBusy;
    private readonly Func<bool> _plexRunning;
    private readonly Func<AppUpdateContext?> _context;
    private readonly Func<bool> _diagnosticOn;
    private readonly Func<Task>? _afterUpdates;
    private readonly Func<DateTimeOffset?> _lastInput;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly TimeSpan _poll;
    private readonly TimeSpan _jobLimit;
    private readonly TimeZoneInfo _zone;
    private int _running;
    private bool _deferLogged;
    private string? _lastBusyId;
    private string? _lastBusy;

    public AutoAppUpdater(
        ICatalogSource catalog,
        IAppsClient client,
        AppsPaths paths,
        Func<bool> gameRunning,
        Func<bool> osUpdateBusy,
        string? arch = null,
        Func<DateTimeOffset?>? lastInput = null,
        TimeProvider? time = null,
        Action<string>? log = null,
        TimeSpan? poll = null,
        TimeSpan? jobLimit = null,
        TimeZoneInfo? zone = null,
        Func<bool>? plexRunning = null,
        Func<AppUpdateContext?>? context = null,
        Func<bool>? diagnosticOn = null,
        Func<Task>? afterUpdates = null)
    {
        _context = context ?? (() => null);
        _diagnosticOn = diagnosticOn ?? (() => false);
        _afterUpdates = afterUpdates;
        _plexRunning = plexRunning ?? (() => false);
        _catalog = catalog;
        _client = client;
        _paths = paths;
        _gameRunning = gameRunning;
        _osUpdateBusy = osUpdateBusy;
        _arch = arch ?? Catalog.CurrentArch();
        _lastInput = lastInput ?? (() => null);
        _time = time ?? TimeProvider.System;
        _log = log ?? (line => Console.Error.WriteLine(line));
        _poll = poll ?? AppJobRunner.DefaultPoll;
        _jobLimit = jobLimit ?? AppJobRunner.DefaultLimit;
        _zone = zone ?? OvernightWindow.ResolveZone();
    }

    /// <summary>The apps updated by the last cycle that finished one (names), for a notice. Empty otherwise.</summary>
    public IReadOnlyList<string> LastUpdated { get; private set; } = [];

    /// <summary>Soon after the launcher starts: the screens of an installed app that has none on the box are downloaded (see <see cref="RestoreMissingScreensAsync"/>).</summary>
    public static readonly TimeSpan RestoreStartDelay = TimeSpan.FromSeconds(20);

    /// <summary>How long to wait before trying again when the screens could not be downloaded (offline, busy), growing to the last one.</summary>
    public static readonly TimeSpan[] RestoreRetries = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Runs beside the normal updates and ignores Diagnostic mode: it only keeps an installed app working (no new version of anything).
        _ = RestoreMissingScreensAsync(stoppingToken);
        try
        {
            await Task.Delay(StartDelay, _time, stoppingToken);

            // The start check (an OS update can bring new app parts): busy means look again in a minute.
            // It stops looking when the nightly window opens: that has its own, stricter rules.
            var firstOpen = OvernightWindow.NextAfter(_time.GetUtcNow(), _zone).Open;
            while (!stoppingToken.IsCancellationRequested && await RunCycleAsync(stoppingToken) == AutoUpdateCycle.Deferred && _time.GetUtcNow() + RecheckBusyEvery < firstOpen)
            {
                await Task.Delay(RecheckBusyEvery, _time, stoppingToken);
            }

            // After that only the nightly window; a window that is done (or was handled) is never run twice.
            var from = _time.GetUtcNow();
            while (!stoppingToken.IsCancellationRequested)
            {
                var (open, close) = OvernightWindow.NextAfter(from, _zone);
                var now = _time.GetUtcNow();
                if (now < open)
                {
                    SafeLog($"couchbox-apps: next overnight app check {FormatLocal(open)} ({_zone.Id})");
                    await Task.Delay(open - now, _time, stoppingToken);
                    if (_time.GetUtcNow() < open)
                    {
                        // Woke early (the clock was set meanwhile): work the same window out again.
                        from = _time.GetUtcNow();
                        continue;
                    }
                }

                await RunWindowAsync(close, stoppingToken);
                from = close;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            // Never into the launcher: automatic app updates just stop until the next start.
            SafeLog($"couchbox-apps: auto update stopped: {e.GetType().Name}");
        }
    }

    /// <summary>The installed apps whose own screens are not on the box (the image no longer carries a copy) and that the Store list can download now.</summary>
    public IReadOnlyList<CatalogApp> AppsMissingScreens()
    {
        if (_context() is not { } context)
        {
            return [];
        }

        var installed = InstalledStore.Read(_paths);
        return _catalog.Catalog.Apps
            .Where(app => !app.IsSystem && app.Id is not null && app.SupportsArch(_arch) && installed.Any(a => a.Id == app.Id)
                && AppPackages.BestOnDisk(context.Paths, app.Id, context.Supported) is null
                && AppPackages.Evaluate(app, context.Paths, context.Supported, context.Couchbox, context.State) is { Status: PackageStatus.Update })
            .ToList();
    }

    /// <summary>
    /// Boxes that used the app screens built into an older image: the first start after the update sees the app is installed but its screens are
    /// missing and downloads just those, right away. It runs even while Diagnostic mode is on and does not wait for a quiet TV (nothing about the
    /// app changes, it only starts working again), but it never starts under a game, an OS update or another apps job. Until it succeeds the tile stays
    /// and says the app is getting ready; it tries again after a growing wait (offline, busy) until nothing is missing. Never throws.
    /// </summary>
    public async Task RestoreMissingScreensAsync(CancellationToken ct)
    {
        try
        {
            if (AppsMissingScreens().Count == 0)
            {
                return;
            }

            await Task.Delay(RestoreStartDelay, _time, ct);
            var attempt = 0;
            while (!ct.IsCancellationRequested)
            {
                var missing = AppsMissingScreens();
                if (missing.Count == 0)
                {
                    return;
                }

                var worked = await RestoreOnceAsync(missing, ct);
                if (worked)
                {
                    continue;
                }

                await Task.Delay(RestoreRetries[Math.Min(attempt++, RestoreRetries.Length - 1)], _time, ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            SafeLog($"couchbox-apps: restoring app screens stopped: {e.GetType().Name}");
        }
    }

    // One pass over the apps that miss their screens. True when every one was downloaded (the launcher then restarts to open them).
    private async Task<bool> RestoreOnceAsync(IReadOnlyList<CatalogApp> missing, CancellationToken ct)
    {
        string? busy = Safe(_gameRunning) ? "game" : Safe(_osUpdateBusy) ? "update" : await AppJobRunner.JobRunningAsync(_client, ct) ? "apps" : null;
        if (busy is not null)
        {
            SafeLog($"couchbox-apps: app screens for {missing[0].Id} wait (busy: {busy})");
            return false;
        }

        var all = true;
        foreach (var app in missing)
        {
            SafeLog($"couchbox-apps: app screens for {app.Id} downloading");
            var outcome = await AppJobRunner.UpdateAsync(_client, app.Id!, _time, _poll, _jobLimit, null, ct, screensOnly: true);
            if (!outcome.Done)
            {
                SafeLog($"couchbox-apps: app screens for {app.Id} not yet: {(outcome.Busy ? "busy" : outcome.Kind)}");
                all = false;
                continue;
            }

            SafeLog($"couchbox-apps: app screens for {app.Id} done");
        }

        if (_afterUpdates is not null)
        {
            try
            {
                await _afterUpdates();
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                SafeLog($"couchbox-apps: after restoring screens failed: {e.GetType().Name}");
            }
        }

        return all;
    }

    private string FormatLocal(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, _zone).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// One night's window: a cycle with the 30 minute input quiet, again every minute while busy, until it is done, nothing is
    /// pending, an update failed (the next window tries again) or the window closes.
    /// </summary>
    private async Task RunWindowAsync(DateTimeOffset close, CancellationToken ct)
    {
        _lastBusy = null;
        while (true)
        {
            var cycle = await RunCycleAsync(ct, OvernightQuietAfterInput);
            if (cycle != AutoUpdateCycle.Deferred)
            {
                return;
            }

            if (_time.GetUtcNow() + RecheckBusyEvery >= close)
            {
                SafeLog($"couchbox-apps: overnight window closed; {_lastBusyId ?? "apps"} still pending (busy: {_lastBusy ?? "apps"})");
                return;
            }

            await Task.Delay(RecheckBusyEvery, _time, ct);
        }
    }

    /// <summary>
    /// One look at what is pending and, if nothing is busy, the updates themselves. Never throws except for cancellation.
    /// <paramref name="quiet"/> is how long ago the last remote or pad press must be (default 2 minutes, the start check).
    /// </summary>
    public async Task<AutoUpdateCycle> RunCycleAsync(CancellationToken ct = default, TimeSpan? quiet = null)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            return AutoUpdateCycle.Deferred;
        }

        try
        {
            IReadOnlyList<PendingAppUpdate> pending;
            try
            {
                pending = AppUpdates.Pending(_catalog.Catalog, InstalledStore.Read(_paths), _arch, _context());
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                SafeLog($"couchbox-apps: auto update failed: {e.GetType().Name}");
                return AutoUpdateCycle.Failed;
            }

            // An app piece that needs a newer Couchbox waits for it (the Couchbox update comes first, then this runs again after the restart).
            pending = pending.Where(p => !p.NeedsCouchbox).ToList();
            if (pending.Count == 0)
            {
                _deferLogged = false;
                return AutoUpdateCycle.Nothing;
            }

            if (await BusyReasonAsync(quiet ?? QuietAfterInput, ct) is { } busy)
            {
                _lastBusyId = pending[0].Id;
                _lastBusy = busy;
                if (!_deferLogged)
                {
                    _deferLogged = true;
                    SafeLog($"couchbox-apps: auto update {pending[0].Id} deferred (busy: {busy})");
                }

                return AutoUpdateCycle.Deferred;
            }

            _deferLogged = false;
            var updated = new List<string>();
            foreach (var app in pending)
            {
                SafeLog($"couchbox-apps: auto update {app.Id} started ({app.Reason})");
                var outcome = await AppJobRunner.UpdateAsync(_client, app.Id, _time, _poll, _jobLimit, null, ct);
                if (!outcome.Done && !outcome.Busy && StillPending(app.Id) is false)
                {
                    // The helper lost track of the job but the disk shows it worked.
                    outcome = AppJobOutcome.Finished;
                }

                if (outcome.Busy)
                {
                    // Something else (the Store, a manual update) took the helper between the look and the request.
                    SafeLog($"couchbox-apps: auto update {app.Id} deferred (busy: apps)");
                    _lastBusyId = app.Id;
                    _lastBusy = "apps";
                    _deferLogged = true;
                    return AutoUpdateCycle.Deferred;
                }

                if (!outcome.Done)
                {
                    SafeLog($"couchbox-apps: auto update {app.Id} failed: {outcome.Kind}");
                    return AutoUpdateCycle.Failed;
                }

                SafeLog($"couchbox-apps: auto update {app.Id} done");
                updated.Add(app.Name);
            }

            LastUpdated = updated;
            if (_afterUpdates is not null)
            {
                try
                {
                    await _afterUpdates();
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    SafeLog($"couchbox-apps: after updates failed: {e.GetType().Name}");
                }
            }

            return AutoUpdateCycle.Done;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            SafeLog($"couchbox-apps: auto update failed: {e.GetType().Name}");
            return AutoUpdateCycle.Failed;
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }

    private bool? StillPending(string id)
    {
        try
        {
            return AppUpdates.Pending(_catalog.Catalog, InstalledStore.Read(_paths), _arch, _context()).Any(p => p.Id == id);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Why now is not a good time, or null. Playing wins over everything: nothing is ever started under a game.</summary>
    private async Task<string?> BusyReasonAsync(TimeSpan quiet, CancellationToken ct)
    {
        if (Safe(_diagnosticOn))
        {
            // Diagnostic mode is on: someone is looking at this box. Updates wait for the maintainer's OK (Update now on the TV is that OK).
            return "diagnostic";
        }

        if (Safe(_gameRunning))
        {
            return "game";
        }

        if (Safe(_plexRunning))
        {
            // Plex open counts like a game: nothing is updated under it.
            return "plex";
        }

        if (Safe(_osUpdateBusy))
        {
            return "update";
        }

        if (await AppJobRunner.JobRunningAsync(_client, ct))
        {
            return "apps";
        }

        try
        {
            if (_lastInput() is { } at && _time.GetUtcNow() - at < quiet)
            {
                return "input";
            }
        }
        catch (Exception)
        {
            // An unreadable stamp means no signal.
        }

        return null;
    }

    // A check that throws counts as busy: the safe answer.
    private static bool Safe(Func<bool> check)
    {
        try
        {
            return check();
        }
        catch (Exception)
        {
            return true;
        }
    }

    private void SafeLog(string line)
    {
        try
        {
            _log(line);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>The time of the last remote or pad press, from the stamp file the overnight update uses. Null when there is none.</summary>
    public static DateTimeOffset? ReadLastInput(Updates.UpdatePaths paths)
    {
        try
        {
            return File.Exists(paths.LastInputFile) ? new DateTimeOffset(File.GetLastWriteTimeUtc(paths.LastInputFile), TimeSpan.Zero) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
