using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Apps;

/// <summary>What the generic app updates screen is doing.</summary>
public enum AppUpdateView
{
    /// <summary>Showing "Up to date" or the pending reason.</summary>
    Ready,

    /// <summary>The install request is running (or waiting for another apps job to end).</summary>
    Updating,
}

/// <summary>
/// The updates screen of one installed Store app ("Retro Games updates"), opened from that app's own PIN-gated settings.
/// It shows "Up to date" or why an update is pending (from <see cref="AppUpdates"/>) and an Update button that sends the same
/// install request the Store's Update button sends, with progress. Generic: it only needs the app id. The pending state is
/// read when the page opens and again after a job. Back is the launcher's.
/// </summary>
public sealed class AppUpdatePageModel : INavPage, IDisposable
{
    public const string UpdateLabel = "Update";
    public const string BackLabel = "Back";
    public const string UpToDateText = "Up to date";
    public const string NotInstalledText = "Not installed.";
    public const string WaitingText = "Waiting for another update to finish…";
    public const string GamePlayingText = "A game is playing. Update when it is over.";
    public const string AppOpenText = "Plex is open. Close it first, then try again.";
    public const string SteamOpenText = "Steam is open. Close it first, then try again.";
    public const string SystemBusyText = "Couchbox is updating. Try again in a few minutes.";
    public const string OfflineText = "Couldn't update. Check the network and try again.";
    public const string NoRoomText = "Not enough room to update. Free some space and try again.";
    public const string FailedText = "Couldn't update. Try again.";

    private readonly string _id;
    private readonly ICatalogSource _catalog;
    private readonly IAppsClient _client;
    private readonly AppsPaths _paths;
    private readonly string _arch;
    private readonly Func<bool> _gameRunning;
    private readonly Func<bool> _osUpdateBusy;
    private readonly Func<bool> _appRunning;
    private readonly Func<AppUpdateContext?> _context;
    private readonly Func<string?> _versionOf;
    private readonly Func<Task>? _afterUpdate;
    private readonly TimeProvider _time;
    private readonly TimeSpan _poll;
    private readonly TimeSpan _limit;
    private readonly CancellationTokenSource _stop = new();
    private PendingAppUpdate? _pending;
    private bool _present;
    private bool _waiting;
    private string? _message;

    public AppUpdatePageModel(
        string id,
        ICatalogSource catalog,
        IAppsClient client,
        AppsPaths paths,
        string arch,
        Func<bool>? gameRunning = null,
        Func<bool>? osUpdateBusy = null,
        TimeProvider? time = null,
        TimeSpan? poll = null,
        TimeSpan? limit = null,
        Func<bool>? appRunning = null,
        Func<AppUpdateContext?>? context = null,
        Func<string?>? versionOf = null,
        Func<Task>? afterUpdate = null)
    {
        _context = context ?? (() => null);
        _versionOf = versionOf ?? (() => null);
        _afterUpdate = afterUpdate;
        _appRunning = appRunning ?? (() => false);
        _id = id;
        _catalog = catalog;
        _client = client;
        _paths = paths;
        _arch = arch;
        _gameRunning = gameRunning ?? (() => false);
        _osUpdateBusy = osUpdateBusy ?? (() => false);
        _time = time ?? TimeProvider.System;
        _poll = poll ?? AppJobRunner.DefaultPoll;
        _limit = limit ?? AppJobRunner.DefaultLimit;
        Reload();
    }

    public AppUpdateView View { get; private set; }

    /// <summary>The update this app needs, or null.</summary>
    public PendingAppUpdate? PendingUpdate => _pending;

    /// <summary>False when the app is not installed or not for this box: nothing to update, nothing to say but "Not installed."</summary>
    public bool Present => _present;

    public string AppName { get; private set; } = string.Empty;

    public string Title => AppName + " updates";

    /// <summary>"Version 1.0": the version of the app's own screens in use right now. Empty for an app that has none (it is only a program).</summary>
    public string VersionLine => _versionOf() is { Length: > 0 } v ? $"Version {v}" : string.Empty;

    /// <summary>Progress of the running update, 0 to 100.</summary>
    public int Percent { get; private set; }

    /// <summary>How the last update ended, in a plain line, when it failed; cleared when the next one starts.</summary>
    public string? FailureText { get; private set; }

    /// <summary>The running (or last) update, for tests and callers that wait for the end.</summary>
    public Task Running { get; private set; } = Task.CompletedTask;

    public event Action? Changed;

    /// <summary>Raised when the Back row is pressed: the launcher goes back.</summary>
    public event Action? BackRequested;

    /// <summary>The line the page shows: the state of the app, or the progress.</summary>
    public string StatusLine => View == AppUpdateView.Updating
        ? _waiting ? WaitingText : $"Updating… {Percent}%"
        : !_present ? NotInstalledText
        : FailureText is not null ? FailureText
        : _message ?? (_pending is null ? UpToDateText
            : _pending.NewVersion is not null ? (_pending.NeedsCouchbox ? _pending.Describe(couchboxUpdateOut: true) : $"Update available: {_pending.Describe(true)}")
            : $"Update available: {_pending.Reason}");

    /// <summary>Whether the Update button is offered (something is pending and no update is running).</summary>
    public bool CanUpdate => _present && _pending is not null && !_pending.NeedsCouchbox && View == AppUpdateView.Ready;

    /// <summary>The focusable rows: Update when there is one to run, otherwise Back, so there is always something highlighted.</summary>
    public IReadOnlyList<string> Rows => CanUpdate ? [UpdateLabel] : [BackLabel];

    /// <summary>Reads the app and what it needs from the list in use and the install record.</summary>
    public void Reload()
    {
        try
        {
            var app = _catalog.Catalog.Find(_id);
            AppName = app?.Name ?? _id;
            var installed = InstalledStore.Read(_paths);
            _present = app is not null && app.SupportsArch(_arch) && installed.Any(a => a.Id == _id);
            _pending = app is null ? null : AppUpdates.For(app, installed, _arch, _context());
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _present = false;
            _pending = null;
            AppName = string.IsNullOrEmpty(AppName) ? _id : AppName;
        }
    }

    public bool Handle(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Select:
                Press();
                return true;
            case NavCommand.Up:
            case NavCommand.Down:
            case NavCommand.Left:
            case NavCommand.Right:
                // One row: nothing to move to, but the page keeps the arrows.
                return true;
            default:
                // Back, Home and Menu are the launcher's. A running update goes on in the helper when the page is left.
                return false;
        }
    }

    public bool HandleText(string key) => false;

    /// <summary>A click or a press of the one row.</summary>
    public void Press()
    {
        if (CanUpdate)
        {
            StartUpdate();
        }
        else if (View == AppUpdateView.Ready)
        {
            BackRequested?.Invoke();
        }

        Changed?.Invoke();
    }

    private void StartUpdate()
    {
        _message = null;
        if (Safe(_gameRunning))
        {
            _message = GamePlayingText;
            return;
        }

        if (Safe(_appRunning))
        {
            // The app itself is open (Plex): nothing is updated under it.
            _message = _id == SteamApp.Id ? SteamOpenText : AppOpenText;
            return;
        }

        if (Safe(_osUpdateBusy))
        {
            _message = SystemBusyText;
            return;
        }

        FailureText = null;
        View = AppUpdateView.Updating;
        Percent = 0;
        _waiting = false;
        Running = RunAsync(_pending!.Id, _stop.Token);
    }

    private async Task RunAsync(string id, CancellationToken ct)
    {
        try
        {
            // A job that is already running (the Store, the automatic update) finishes first, like Update now does.
            if (await AppJobRunner.JobRunningAsync(_client, ct))
            {
                _waiting = true;
                Changed?.Invoke();
                if (!await AppJobRunner.WaitFreeAsync(_client, _time, _poll, _limit, ct))
                {
                    End(FailedText);
                    return;
                }

                _waiting = false;
            }

            var outcome = await AppJobRunner.UpdateAsync(_client, id, _time, _poll, _limit, p =>
            {
                Percent = p;
                Changed?.Invoke();
            }, ct);
            Reload();
            if (!outcome.Done && !outcome.Busy && _pending is null && _present)
            {
                // The helper lost track of the job but the disk shows it worked.
                outcome = AppJobOutcome.Finished;
            }

            if (outcome.Done && _afterUpdate is not null)
            {
                await _afterUpdate();
            }

            End(outcome.Done ? null : outcome.Kind switch
            {
                AppsCodes.Offline => OfflineText,
                AppsCodes.Space => NoRoomText,
                AppsCodes.Busy => AppsSentences.Busy,
                _ => FailedText,
            });
        }
        catch (OperationCanceledException)
        {
            // The page was left: the helper carries on by itself.
        }
        catch (Exception)
        {
            End(FailedText);
        }
    }

    private void End(string? failure)
    {
        FailureText = failure;
        View = AppUpdateView.Ready;
        _waiting = false;
        Reload();
        Changed?.Invoke();
    }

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

    public void Dispose()
    {
        _stop.Cancel();
    }
}
