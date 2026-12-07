using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;

namespace Couchbox.Launcher.Apps;

/// <summary>Which tile has the highlight in a grid with a fixed number of columns.</summary>
public sealed class TileGrid
{
    public TileGrid(int columns) => Columns = columns;

    public int Columns { get; }

    public int Count { get; private set; }

    public int Index { get; private set; }

    public void Reset(int count, int index = 0)
    {
        Count = count;
        Index = count == 0 ? 0 : Math.Clamp(index, 0, count - 1);
    }

    public void Select(int index) => Index = Count == 0 ? 0 : Math.Clamp(index, 0, Count - 1);

    /// <summary>Arrow keys. True for any arrow, even at the edge, so it never leaks out to the launcher.</summary>
    public bool Move(NavCommand command)
    {
        if (Count == 0)
        {
            return command is NavCommand.Left or NavCommand.Right or NavCommand.Up or NavCommand.Down;
        }

        switch (command)
        {
            case NavCommand.Left:
                Index = Math.Max(0, Index - 1);
                return true;
            case NavCommand.Right:
                Index = Math.Min(Count - 1, Index + 1);
                return true;
            case NavCommand.Up:
                Index = Index - Columns >= 0 ? Index - Columns : Index;
                return true;
            case NavCommand.Down:
                if (Index + Columns < Count)
                {
                    Index += Columns;
                }
                else if (Index / Columns < (Count - 1) / Columns)
                {
                    // A shorter last row: land on its last tile.
                    Index = Count - 1;
                }

                return true;
            default:
                return false;
        }
    }
}

public sealed record StoreTile(string Id, string Name, string Short, string? State, string? Note, bool Supported);

/// <summary>The Store page: a grid of big tiles from the list in use (the built-in one, or a newer one from the feed).</summary>
public sealed class StoreViewModel : INavPage
{
    public const string NotForThisBox = "Not for this box";

    private readonly ICatalogSource _catalog;
    private readonly IAppsClient _client;
    private readonly AppsPaths _paths;
    private readonly string _arch;
    private readonly TileGrid _grid = new(3);

    public StoreViewModel(Catalog catalog, IAppsClient client, AppsPaths paths, string arch, int startIndex = 0)
        : this(new FixedCatalogSource(catalog), client, paths, arch, startIndex)
    {
    }

    public StoreViewModel(ICatalogSource catalog, IAppsClient client, AppsPaths paths, string arch, int startIndex = 0)
    {
        _catalog = catalog;
        _client = client;
        _paths = paths;
        _arch = arch;
        Tiles = Build(null);
        _grid.Reset(Tiles.Count, startIndex);
    }

    public event Action? Changed;

    /// <summary>Raised with the app's id when a tile is pressed.</summary>
    public event Action<string>? Opened;

    public IReadOnlyList<StoreTile> Tiles { get; private set; }

    public int Index => _grid.Index;

    /// <summary>One plain line when the online list could not be refreshed; null otherwise.</summary>
    public string? FeedLine => FeedResults.IsProblem(_catalog.LastRefreshResult) ? AppsSentences.FeedNotRefreshed : null;

    /// <summary>Asks the helper for a newer list, without waiting for it. The next poll shows what arrived.</summary>
    public void AskForFreshList()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await _client.RefreshFeedAsync();
            }
            catch (Exception)
            {
                // The Store keeps showing the list it has.
            }
        });
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        AppsJobStatus? status = null;
        try
        {
            status = await _client.StatusAsync(ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }

        Tiles = Build(status);
        _grid.Reset(Tiles.Count, _grid.Index);
        Changed?.Invoke();
    }

    private List<StoreTile> Build(AppsJobStatus? status)
    {
        var installed = InstalledStore.Read(_paths).Select(a => a.Id).ToHashSet();
        var tiles = new List<StoreTile>();
        foreach (var app in _catalog.Catalog.Apps)
        {
            var supported = app.SupportsArch(_arch);
            if (!supported && app.IsSystem)
            {
                // Only Games has a "Not for this box" tile; a system app that is not for this CPU is not shown.
                continue;
            }

            string? state = null;
            if (!supported)
            {
                state = NotForThisBox;
            }
            else if (status is { Running: true, Job: AppsJobKinds.Install } && status.Id == app.Id)
            {
                state = "Installing…";
            }
            else if (installed.Contains(app.Id!))
            {
                state = "Installed";
            }

            tiles.Add(new StoreTile(app.Id!, app.Name!, app.Short!, state, supported ? null : AppsSentences.PcsOnly, supported));
        }

        return tiles;
    }

    public bool Handle(NavCommand command)
    {
        if (command == NavCommand.Select)
        {
            if (Tiles.Count > 0)
            {
                Opened?.Invoke(Tiles[_grid.Index].Id);
            }

            return true;
        }

        var used = _grid.Move(command);
        Changed?.Invoke();
        return used;
    }

    public bool HandleText(string key) => false;

    /// <summary>A mouse click on a tile.</summary>
    public void Activate(int index)
    {
        _grid.Select(index);
        Handle(NavCommand.Select);
    }
}

public enum AppView
{
    Details,
    Pin,
    Confirm,
    Progress,
    Done,
    Failed,
}

public sealed record AppButton(string Id, string Label);

/// <summary>
/// One app's page (Games, or a system app): its details, then PIN, progress and the outcome of an install or remove.
/// Install and Remove each ask for the PIN, every time. Leaving the page never stops a job:
/// it keeps going in the helper, and coming back shows where it has got to.
/// </summary>
public sealed class AppPageViewModel : INavPage
{
    public const string InstallId = "install";
    public const string OpenId = "open";
    public const string RemoveId = "remove";
    public const string KeepId = "keep";
    public const string ConfirmRemoveId = "confirm-remove";
    public const string TryAgainId = "try-again";
    public const string BackId = "back";
    public const string DoneId = "done";

    /// <summary>A failure older than this is not shown again when the page opens.</summary>
    public static readonly TimeSpan FailureShownFor = TimeSpan.FromMinutes(10);

    private const int LostContactLimit = 10;

    private readonly CatalogApp _app;
    private readonly IAppsClient _client;
    private readonly PinStore _pins;
    private readonly AppsPaths _paths;
    private readonly string _arch;
    private readonly TimeProvider _time;
    private string _action = AppsJobKinds.Install;
    private int _focus;
    private int _lost;

    public AppPageViewModel(CatalogApp app, IAppsClient client, PinStore pins, AppsPaths paths, string arch, TimeProvider? time = null)
    {
        _app = app;
        _client = client;
        _pins = pins;
        _paths = paths;
        _arch = arch;
        _time = time ?? TimeProvider.System;
    }

    public event Action? Changed;

    /// <summary>Raised when the page should close: the app was removed (back to the Store grid).</summary>
    public event Action? Removed;

    /// <summary>Raised when Open is pressed (the Games grid, or the Tailscale page for Tailscale).</summary>
    public event Action? OpenRequested;

    public string Name => _app.Name!;

    /// <summary>A system app (a background service): no Home tile and no Open button.</summary>
    public bool IsSystem => _app.IsSystem;

    /// <summary>The one system app with a page of its own (Settings, Tailscale): it gets an Open button.</summary>
    public bool HasPage => IsSystem && _app.Id == TailscaleHelper.AppId;

    public string ConfirmText => HasPage
        ? "It signs this box out of Tailscale first. Its saved settings on this box are deleted too."
        : IsSystem ? "Its saved settings on this box are deleted too." : "Your game files are not touched.";

    public string UnsupportedText => IsSystem ? AppsSentences.NotForThisBox(Name) : AppsSentences.PcsOnly;

    private string CouldNotInstall => IsSystem ? AppsSentences.CouldNotInstallApp(Name) : AppsSentences.CouldNotInstall;

    private string CouldNotRemove => IsSystem ? AppsSentences.CouldNotRemoveApp(Name) : AppsSentences.CouldNotRemove;

    public string Short => _app.Short!;

    public string? Needs => $"Needs about {_app.Size} free.";

    public string? Download => $"About {_app.Download} to download.";

    public string? Note => _app.Note;

    public bool Supported => _app.SupportsArch(_arch);

    public AppView View { get; private set; } = AppView.Details;

    public PinFlowModel? Pin { get; private set; }

    public int Percent { get; private set; }

    public string Phase { get; private set; } = string.Empty;

    public string? FailureText { get; private set; }

    public bool Installed => InstalledStore.IsInstalled(_paths, _app.Id!);

    /// <summary>The job in progress is a removal (the progress screen words change a little).</summary>
    public bool Removing => _action == AppsJobKinds.Remove;

    public string Title => View switch
    {
        AppView.Confirm => $"Remove {Name} from this box?",
        AppView.Progress => Removing ? $"Removing {Name}" : $"Installing {Name}",
        AppView.Done => $"{Name} is ready.",
        AppView.Failed => "Something went wrong",
        _ => Name,
    };

    public const string KeepGoingLine = "You can keep using Couchbox. It keeps going if you leave this screen.";

    public IReadOnlyList<AppButton> Buttons => View switch
    {
        AppView.Details when !Supported => [],
        AppView.Details when Installed && HasPage => [new(OpenId, "Open"), new(RemoveId, "Remove")],
        AppView.Details when Installed && IsSystem => [new(RemoveId, "Remove")],
        AppView.Details when Installed => [new(OpenId, "Open"), new(RemoveId, "Remove")],
        AppView.Details => [new(InstallId, "Install")],
        AppView.Confirm => [new(KeepId, "Keep"), new(ConfirmRemoveId, "Remove")],
        AppView.Done when HasPage => [new(OpenId, "Open"), new(DoneId, "Done")],
        AppView.Done when IsSystem => [new(DoneId, "Done")],
        AppView.Done => [new(OpenId, "Open")],
        AppView.Failed => [new(TryAgainId, "Try again"), new(BackId, "Back")],
        _ => [],
    };

    public string? FocusId => Buttons.Count == 0 ? null : Buttons[Math.Clamp(_focus, 0, Buttons.Count - 1)].Id;

    // ---- looking at the helper ----------------------------------------------------------

    /// <summary>
    /// Called when the page opens and then about once a second. A job that is running shows its progress
    /// (also when it was started before the page was opened); a job that just ended shows how it ended.
    /// </summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var status = await _client.StatusAsync(ct);
        if (status is null)
        {
            // The helper didn't answer. A few misses in a row while a job is showing means we lost it.
            if (View == AppView.Progress && ++_lost >= LostContactLimit)
            {
                Fail(Removing ? CouldNotRemove : CouldNotInstall);
            }

            return;
        }

        _lost = 0;
        var mine = status.Id == _app.Id;
        if (mine && status.Running)
        {
            _action = status.Job ?? AppsJobKinds.Install;
            Phase = status.Phase ?? string.Empty;
            Percent = status.Percent;
            if (View is AppView.Details or AppView.Progress or AppView.Failed or AppView.Done)
            {
                View = AppView.Progress;
                _focus = 0;
            }
        }
        else if (View == AppView.Progress)
        {
            Finish(mine ? status : null);
        }
        else if (View == AppView.Details && mine && status.State == AppsJobStates.Failed
                 && status.FinishedAt is { } at && _time.GetUtcNow() - at < FailureShownFor)
        {
            _action = status.Job ?? AppsJobKinds.Install;
            Fail(status.Message ?? CouldNotInstall);
            return;
        }

        Changed?.Invoke();
    }

    private void Finish(AppsJobStatus? status)
    {
        // A job that is no longer running: the helper says how it ended. If it has forgotten (it restarted),
        // what is on the disk says whether it worked.
        var forgotten = status is null or { State: AppsJobStates.Idle };
        var worked = status is { State: AppsJobStates.Done } || (forgotten && (Removing ? !Installed : Installed));
        if (!worked)
        {
            Fail(status?.Message ?? (Removing ? CouldNotRemove : CouldNotInstall));
        }
        else if (Removing)
        {
            Removed?.Invoke();
        }
        else
        {
            View = AppView.Done;
            _focus = 0;
        }
    }

    private void Fail(string text)
    {
        FailureText = text;
        View = AppView.Failed;
        _focus = 0;
        Changed?.Invoke();
    }

    // ---- input --------------------------------------------------------------------------

    public bool Handle(NavCommand command)
    {
        if (View == AppView.Pin && Pin is not null)
        {
            if (command == NavCommand.Back)
            {
                // Esc on the pad: nothing happens, and we are back on the page.
                Leave(AppView.Details);
                return true;
            }

            return Pin.Handle(command);
        }

        switch (command)
        {
            case NavCommand.Up:
            case NavCommand.Left:
                _focus = Math.Max(0, _focus - 1);
                break;
            case NavCommand.Down:
            case NavCommand.Right:
                _focus = Math.Min(Math.Max(0, Buttons.Count - 1), _focus + 1);
                break;
            case NavCommand.Select:
                if (FocusId is { } id)
                {
                    Press(id);
                }

                break;
            case NavCommand.Back:
                if (View is AppView.Confirm or AppView.Failed)
                {
                    Leave(AppView.Details);
                    return true;
                }

                // From the details, the progress screen or "ready": leave the page. A job carries on.
                return false;
        }

        Changed?.Invoke();
        return true;
    }

    public bool HandleText(string key) => View == AppView.Pin && Pin?.HandleText(key) == true;

    /// <summary>A mouse click on a button.</summary>
    public void Activate(string id)
    {
        if (Buttons.Any(b => b.Id == id))
        {
            _focus = Buttons.ToList().FindIndex(b => b.Id == id);
            Press(id);
            Changed?.Invoke();
        }
    }

    private void Press(string id)
    {
        switch (id)
        {
            case InstallId:
            case TryAgainId:
                AskForPin(AppsJobKinds.Install);
                break;
            case RemoveId:
                View = AppView.Confirm;
                _focus = 0; // Keep is the safe answer and starts highlighted
                break;
            case ConfirmRemoveId:
                AskForPin(AppsJobKinds.Remove);
                break;
            case KeepId:
            case BackId:
            case DoneId:
                Leave(AppView.Details);
                break;
            case OpenId:
                OpenRequested?.Invoke();
                break;
        }
    }

    private void Leave(AppView view)
    {
        DropPin();
        View = view;
        _focus = 0;
        Changed?.Invoke();
    }

    private void AskForPin(string action)
    {
        _action = action;
        DropPin();
        // A session of its own: this PIN check never opens Settings.
        Pin = new PinFlowModel(_pins, new PinSession(), PinFlowMode.Unlock)
        {
            EnterPrompt = action == AppsJobKinds.Install ? $"Enter your PIN to install {Name}" : $"Enter your PIN to remove {Name}",
        };
        Pin.Finished += OnPinFinished;
        View = AppView.Pin;
    }

    private void DropPin()
    {
        if (Pin is not null)
        {
            Pin.Finished -= OnPinFinished;
            Pin = null;
        }
    }

    private void OnPinFinished() => Work = StartAsync();

    /// <summary>The last start request. Tests await it.</summary>
    public Task Work { get; private set; } = Task.CompletedTask;

    private async Task StartAsync()
    {
        var removing = _action == AppsJobKinds.Remove;
        DropPin();
        Phase = removing ? AppsPhases.Removing : AppsPhases.Downloading;
        Percent = 0;
        View = AppView.Progress;
        Changed?.Invoke();
        var result = removing ? await _client.RemoveAsync(_app.Id!) : await _client.InstallAsync(_app.Id!);
        if (!result.Ok)
        {
            Fail(result.Message ?? (removing ? CouldNotRemove : CouldNotInstall));
            return;
        }

        _lost = 0;
        Changed?.Invoke();
    }
}

/// <summary>The Games page: one tile per game found, no pictures.</summary>
public sealed class GamesViewModel : INavPage
{
    public const string OfflineText = "Your Games folder is offline right now.";
    public const string NoFolderText = "Add a Games folder in Settings, Network folders.";
    public const string EmptyText = "No NES or SNES games in your Games folder yet.";
    public const string DidNotStartText = "That game didn't start.";
    public const string ScanningText = "Looking for your games…";
    public const string AddFolderId = "add-folder";

    private readonly GameLibrary _library;
    private readonly GamePlayer _player;
    private readonly TileGrid _grid = new(4);
    private CancellationTokenSource? _scan;

    public GamesViewModel(GameLibrary library, GamePlayer player)
    {
        _library = library;
        _player = player;
        _player.Changed += OnPlayerChanged;
    }

    public event Action? Changed;

    /// <summary>Raised when the empty page's button is pressed: open Settings so a Games folder can be added.</summary>
    public event Action? AddFolderRequested;

    public bool Scanning { get; private set; } = true;

    public LibraryState State { get; private set; } = LibraryState.Found;

    public IReadOnlyList<GameEntry> Games { get; private set; } = [];

    public int Index => _grid.Index;

    public string? Notice { get; private set; }

    public bool Playing => _player.IsPlaying;

    public string? PlayingTitle => _player.Current?.Title;

    /// <summary>The last scan. Tests await it.</summary>
    public Task Work { get; private set; } = Task.CompletedTask;

    public string? EmptyMessage => Scanning || Games.Count > 0
        ? null
        : State switch
        {
            LibraryState.NoFolder => NoFolderText,
            LibraryState.Offline => OfflineText,
            _ => EmptyText,
        };

    public bool ShowAddFolder => !Scanning && Games.Count == 0 && State == LibraryState.NoFolder;

    /// <summary>Looks again. Runs apart from the page, so the screen never waits for a slow folder.</summary>
    public Task ScanAsync()
    {
        _scan?.Cancel();
        _scan = new CancellationTokenSource();
        var token = _scan.Token;
        Scanning = true;
        Changed?.Invoke();
        return Work = RunScanAsync(token);
    }

    private async Task RunScanAsync(CancellationToken token)
    {
        LibraryResult result;
        try
        {
            result = await _library.ScanAsync(token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested)
        {
            return;
        }

        State = result.State;
        Games = result.Games;
        var last = _player.LastPath is { } p ? result.Games.ToList().FindIndex(g => g.Path == p) : -1;
        _grid.Reset(result.Games.Count, Math.Max(0, last));
        Scanning = false;
        Changed?.Invoke();
    }

    private void OnPlayerChanged()
    {
        if (_player.DidNotStart)
        {
            Notice = DidNotStartText;
            _player.ClearNotice();
        }

        Changed?.Invoke();
    }

    public bool Handle(NavCommand command)
    {
        Notice = null;
        if (Playing)
        {
            // The keys are the game's.
            return true;
        }

        var used = true;
        if (command == NavCommand.Select)
        {
            if (ShowAddFolder)
            {
                AddFolderRequested?.Invoke();
            }
            else if (!Scanning && Games.Count > 0)
            {
                Work = PlayAsync(Games[_grid.Index]);
            }
        }
        else if (!_grid.Move(command))
        {
            used = false;
        }

        Changed?.Invoke();
        return used;
    }

    /// <summary>A mouse click on a tile.</summary>
    public void Activate(int index)
    {
        if (!Playing && !Scanning && index >= 0 && index < Games.Count)
        {
            _grid.Select(index);
            Handle(NavCommand.Select);
        }
    }

    public bool HandleText(string key) => false;

    private async Task PlayAsync(GameEntry game)
    {
        var outcome = await _player.LaunchAsync(game);
        Notice = outcome switch
        {
            LaunchOutcome.Offline => OfflineText,
            LaunchOutcome.Unavailable => DidNotStartText,
            _ => null,
        };
        Changed?.Invoke();
    }

    public void Forget()
    {
        _scan?.Cancel();
        _player.Changed -= OnPlayerChanged;
    }
}
