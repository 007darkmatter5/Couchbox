namespace Couchbox.Launcher.Updates;

/// <summary>
/// What the Settings screen talks to. Checking runs in this process. Installing
/// needs root, so it only drops a request file that a systemd path unit turns
/// into the root updater; progress comes back through status.json.
/// </summary>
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

    public UpdateService(
        UpdatePaths paths,
        IUpdateChecker checker,
        TimeProvider? time = null,
        TimeSpan? checkTimeout = null,
        Action<string>? log = null)
    {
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

    public string Message => StatusText.Message(Status, _time.LocalTimeZone);

    public async Task CheckAsync()
    {
        if (Busy)
        {
            return;
        }

        var mine = SetLocal(new UpdateStatus(UpdateState.Checking));
        try
        {
            var result = await RunCheckAsync();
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

    /// <summary>Ask the root updater to look for a newer version and install it. Works even when nothing is known yet.</summary>
    public Task UpdateNowAsync()
    {
        if (Busy)
        {
            return Task.CompletedTask;
        }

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

        return Task.CompletedTask;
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
