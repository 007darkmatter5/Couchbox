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
/// missing pieces), shortly after the launcher starts (which is the first start after an OS update) and then every
/// few hours. It only starts while nothing is playing and no OS update or apps job runs, and never interrupts anything.
/// Failures are logged and retried at the next regular cycle; nothing here ever throws into the launcher.
/// </summary>
public sealed class AutoAppUpdater : BackgroundService
{
    public static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Every = TimeSpan.FromHours(6);
    public static readonly TimeSpan RecheckBusyEvery = TimeSpan.FromMinutes(1);

    /// <summary>A remote or pad press this recent means someone is at the TV.</summary>
    public static readonly TimeSpan QuietAfterInput = TimeSpan.FromMinutes(2);

    private readonly ICatalogSource _catalog;
    private readonly IAppsClient _client;
    private readonly AppsPaths _paths;
    private readonly string _arch;
    private readonly Func<bool> _gameRunning;
    private readonly Func<bool> _osUpdateBusy;
    private readonly Func<bool> _plexRunning;
    private readonly Func<DateTimeOffset?> _lastInput;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly TimeSpan _poll;
    private readonly TimeSpan _jobLimit;
    private int _running;
    private bool _deferLogged;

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
        Func<bool>? plexRunning = null)
    {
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
    }

    /// <summary>The apps updated by the last cycle that finished one (names), for a notice. Empty otherwise.</summary>
    public IReadOnlyList<string> LastUpdated { get; private set; } = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartDelay, _time, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                var cycle = await RunCycleAsync(stoppingToken);
                await Task.Delay(cycle == AutoUpdateCycle.Deferred ? RecheckBusyEvery : Every, _time, stoppingToken);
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

    /// <summary>One look at what is pending and, if nothing is busy, the updates themselves. Never throws except for cancellation.</summary>
    public async Task<AutoUpdateCycle> RunCycleAsync(CancellationToken ct = default)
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
                pending = AppUpdates.Pending(_catalog.Catalog, InstalledStore.Read(_paths), _arch);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                SafeLog($"couchbox-apps: auto update failed: {e.GetType().Name}");
                return AutoUpdateCycle.Failed;
            }

            if (pending.Count == 0)
            {
                _deferLogged = false;
                return AutoUpdateCycle.Nothing;
            }

            if (await BusyReasonAsync(ct) is { } busy)
            {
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
            return AppUpdates.Pending(_catalog.Catalog, InstalledStore.Read(_paths), _arch).Any(p => p.Id == id);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Why now is not a good time, or null. Playing wins over everything: nothing is ever started under a game.</summary>
    private async Task<string?> BusyReasonAsync(CancellationToken ct)
    {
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
            if (_lastInput() is { } at && _time.GetUtcNow() - at < QuietAfterInput)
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
