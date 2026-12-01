namespace Couchbox.Launcher.Updates;

/// <summary>
/// What the Settings screen talks to. Checking runs in this process. Installing
/// needs root, so it only drops a request file that a systemd path unit turns
/// into the root updater; progress comes back through status.json.
/// </summary>
public sealed class UpdateService
{
    private static readonly TimeSpan RequestGrace = TimeSpan.FromSeconds(30);

    private readonly UpdatePaths _paths;
    private readonly IUpdateChecker _checker;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private UpdateStatus _local;
    private DateTimeOffset _localAt = DateTimeOffset.MinValue;
    private DateTimeOffset? _requestedAt;
    private StatusFile? _root;

    public UpdateService(UpdatePaths paths, IUpdateChecker checker, TimeProvider? time = null)
    {
        _paths = paths;
        _checker = checker;
        _time = time ?? TimeProvider.System;
        CurrentVersion = VersionInfo.Read(paths);

        var last = UpdateRecord.Load(paths.StateFile).LastResult;
        _local = last is { Kind: LastResult.RolledBack }
            ? new UpdateStatus(UpdateState.RolledBack, last.BackTo ?? CurrentVersion.ToString())
            : UpdateStatus.Idle;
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

    public string Message => StatusText.Message(Status);

    public async Task CheckAsync()
    {
        if (Busy)
        {
            return;
        }

        SetLocal(new UpdateStatus(UpdateState.Checking));
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var offer = await _checker.CheckAsync(cts.Token);
            SetLocal(offer is null
                ? new UpdateStatus(UpdateState.UpToDate)
                : new UpdateStatus(UpdateState.Available, offer.Version.ToString()));
        }
        catch (Exception)
        {
            // Offline, a bad feed, a timeout: all of them are just "can't check right now".
            SetLocal(new UpdateStatus(UpdateState.CheckFailed));
        }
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
            var before = StatusFile.Resolve(_local, _localAt, _root, _time.GetUtcNow());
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
                }
            }

            changed = before != StatusFile.Resolve(_local, _localAt, _root, now);
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private void SetLocal(UpdateStatus status)
    {
        lock (_gate)
        {
            _local = status;
            _localAt = _time.GetUtcNow();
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
