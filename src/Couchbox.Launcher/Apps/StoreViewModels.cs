using Couchbox.Launcher.Apps.Host;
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

/// <summary><paramref name="Beta"/> is the badge text of a beta thing ("Beta", or "Beta available" on an app that has a beta build to try), else null.</summary>
public sealed record StoreTile(string Id, string Name, string Short, string? State, string? Note, bool Supported, string? Beta = null);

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
            if (!supported && app.Id != AppsCore.GamesId)
            {
                // Only Games has a "Not for this box" tile; any other app (Tailscale, Plex) that is not for this CPU is not shown.
                continue;
            }

            string? state = null;
            if (!supported)
            {
                state = NotForThisBox;
            }
            else if (status is { Running: true, Job: AppsJobKinds.Install } && status.Id == app.Id)
            {
                state = installed.Contains(app.Id!) ? "Updating…" : "Installing…";
            }
            else if (installed.Contains(app.Id!))
            {
                state = "Installed";
            }

            tiles.Add(new StoreTile(app.Id!, app.Name!, app.Short!, state, supported ? null : AppsSentences.PcsOnly, supported, supported ? BetaBadge(app, installed.Contains(app.Id!)) : null));
        }

        return tiles;
    }

    // "Beta" on a beta-only app and on an app whose installed copy is a beta build; "Beta available" on an app that has a newer beta build to try (switch on only).
    private string? BetaBadge(CatalogApp app, bool isInstalled)
    {
        if (app.IsBetaOnly)
        {
            return BetaText.Badge;
        }

        var catalog = _catalog.Catalog;
        var installedVersion = isInstalled && app.Package is not null ? AppPackages.BestOnDisk(_paths, app.Id!, AppApi.Supported) : null;
        if (BetaText.RunningBeta(app, installedVersion))
        {
            return BetaText.Badge;
        }

        return catalog.BetaBuildOf(app) is { } beta && BetaText.Newer(beta.Version, installedVersion) ? BetaText.Available : null;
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

/// <summary>The plain words and small checks of the beta channel (0.6.66), shared by the Store grid and an app's page.</summary>
public static class BetaText
{
    public const string Badge = "Beta";
    public const string Available = "Beta available";
    public const string SwitchLabel = "Include beta apps";
    public const string SwitchHelp = "Show test versions of apps in the Store. They may not work as well as the normal versions.";
    public const string GoBackLabel = "Go back to the stable version";

    /// <summary>The version text is newer than what is installed (or nothing is installed).</summary>
    public static bool Newer(string? version, Version? installed) =>
        AppManifest.ParseVersion(version) is { } v && (installed is null || v > installed);

    /// <summary>The installed copy is newer than the stable version the list names: it can only be a beta build.</summary>
    public static bool RunningBeta(CatalogApp app, Version? installed) =>
        installed is not null && app.Package is { Downloadable: true } stable && AppManifest.ParseVersion(stable.Version) is { } sv && installed > sv;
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
public sealed class AppPageViewModel : INavPage, IHoldsUserPage
{
    public const string InstallId = "install";
    public const string OpenId = "open";
    public const string UpdateId = "update";
    public const string RemoveId = "remove";
    public const string KeepId = "keep";
    public const string ConfirmRemoveId = "confirm-remove";
    public const string ConfirmRemoveForgetId = "confirm-remove-forget";
    public const string TryAgainId = "try-again";
    public const string BackId = "back";
    public const string DoneId = "done";
    public const string SettingsId = "settings";
    public const string BetaId = "beta";
    public const string StableId = "stable";

    /// <summary>Said when Install, Update or Remove is pressed while the app is open (Plex): the helper must not change it under the person.</summary>
    public const string IsOpenText = "Plex is open. Close it first, then try again.";
    public const string SteamIsOpenText = "Steam is open. Close it first, then try again.";

    /// <summary>A failure older than this is not shown again when the page opens.</summary>
    public static readonly TimeSpan FailureShownFor = TimeSpan.FromMinutes(10);

    private const int LostContactLimit = 10;
    private const string StableChannel = "stable";

    private readonly CatalogApp _app;
    private readonly IAppsClient _client;
    private readonly PinStore _pins;
    private readonly AppsPaths _paths;
    private readonly string _arch;
    private readonly TimeProvider _time;
    private readonly Func<bool>? _appRunning;
    private readonly IPieceRemoveChoice? _removeChoice;
    private readonly Catalog? _list;
    private string? _channel;
    private bool _forget;
    private string _action = AppsJobKinds.Install;
    private bool _updating;
    private int _focus;
    private int _lost;
    private bool _readyShown;

    public AppPageViewModel(CatalogApp app, IAppsClient client, PinStore pins, AppsPaths paths, string arch, TimeProvider? time = null, Func<bool>? appRunning = null, IPieceRemoveChoice? removeChoice = null, Catalog? list = null)
    {
        _list = list;
        _appRunning = appRunning;
        _removeChoice = removeChoice;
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

    /// <summary>Raised when Settings is pressed (Plex): open Plex settings, which ask for the PIN themselves.</summary>
    public event Action? SettingsRequested;

    /// <summary>Retro Games: cores, saves and its own games folder. Every other flatpak app is just the app.</summary>
    public bool IsGames => _app.Id == AppsCore.GamesId;

    /// <summary>The app has a settings page of its own behind the PIN (Plex).</summary>
    public bool HasSettings => _app.Id is AppsCore.PlexId or AppsCore.RecompsId or SteamApp.Id;

    /// <summary>Where the Settings button goes (the app's own settings, behind the PIN).</summary>
    public LauncherScreen SettingsScreen => _app.Id == AppsCore.RecompsId ? LauncherScreen.RecompsSettings : _app.Id == SteamApp.Id ? LauncherScreen.PieceAppSettings : LauncherScreen.PlexSettings;

    /// <summary>Puts the highlight on a button of the details (Back from Plex settings lands on Settings).</summary>
    public void FocusButton(string id)
    {
        var index = Buttons.ToList().FindIndex(b => b.Id == id);
        if (index >= 0)
        {
            _focus = index;
            Changed?.Invoke();
        }
    }

    public string Name => _app.Name!;

    /// <summary>A system app (a background service): no Home tile and no Open button.</summary>
    public bool IsSystem => _app.IsSystem;

    /// <summary>The one system app with a page of its own (Settings, Tailscale): it gets an Open button.</summary>
    public bool HasPage => IsSystem && _app.Id == TailscaleHelper.AppId;

    /// <summary>Where Open goes: Tailscale's page, Plex, Recomps' own grid, otherwise the Games grid.</summary>
    public LauncherScreen OpenScreen =>
        HasPage ? LauncherScreen.Tailscale
        : _app.Id == AppsCore.PlexId ? LauncherScreen.Plex
        : _app.Id == LauncherNavigation.RecompsId ? LauncherScreen.Recomps
        : _app.IsPiece ? LauncherScreen.PieceApp
        : LauncherScreen.Games;

    /// <summary>The Store id of an app that opens its own piece screens (Weather): Open goes to its first route.</summary>
    public bool OpensPieceApp => (_app.IsPiece && _app.Id != LauncherNavigation.RecompsId && !HasPage && _app.Id != AppsCore.PlexId) || _app.Id == SteamApp.Id;

    public string AppId => _app.Id!;

    public string ConfirmText => _removeChoice is not null ? _removeChoice.Question
        : HasPage
        ? "It signs this box out of Tailscale first. Its saved settings on this box are deleted too."
        : IsSystem ? "Its saved settings on this box are deleted too."
        : _app.Id == AppsCore.PlexId ? "Your Plex sign-in stays on this box."
        : _app.Id == SteamApp.Id ? "Your Steam sign-in and your games stay on this box."
        : OpensPieceApp ? "Its saved settings on this box are deleted too."
        : "Your game files are not touched.";

    public string UnsupportedText => IsGames ? AppsSentences.PcsOnly : AppsSentences.NotForThisBox(Name);

    private string CouldNotInstall => !IsGames ? (_updating ? AppsSentences.CouldNotUpdateApp(Name) : AppsSentences.CouldNotInstallApp(Name)) : _updating ? AppsSentences.CouldNotUpdate : AppsSentences.CouldNotInstall;

    private string CouldNotRemove => !IsGames ? AppsSentences.CouldNotRemoveApp(Name) : AppsSentences.CouldNotRemove;

    public string Short => _app.Short!;

    public string? Needs => $"Needs about {_app.Size} free.";

    public string? Download => $"About {_app.Download} to download.";

    public string? Note => _app.Note;

    // ---- beta (0.6.66) ------------------------------------------------------------------

    /// <summary>The app only exists as a beta: its page says Beta.</summary>
    public bool BetaOnly => _app.IsBetaOnly;

    /// <summary>The version of the app's screens that is on the box and in use, or null (not installed, or no screens of its own).</summary>
    public Version? InstalledVersion => Installed && _app.IsPiece ? Host.AppPackages.BestOnDisk(_paths, _app.Id!, Host.AppApi.Supported) : null;

    /// <summary>The installed copy is a beta build (a beta-only app, or a copy newer than the stable version the list names).</summary>
    public bool RunningBeta => Installed && (_app.IsBetaOnly || BetaText.RunningBeta(_app, InstalledVersion));

    /// <summary>The beta build the list offers right now (switch on, newer than what is installed), or null.</summary>
    public CatalogPackage? BetaOffer => !_app.IsBetaOnly && _list?.BetaBuildOf(_app) is { } beta && BetaText.Newer(beta.Version, InstalledVersion) ? beta : null;

    /// <summary>"Go back to the stable version" is on offer: a beta build is installed and the list names a stable version to return to.</summary>
    public bool CanReturnToStable => Installed && !_app.IsBetaOnly && _app.IsPiece && BetaText.RunningBeta(_app, InstalledVersion);

    /// <summary>One plain line under the title: "Beta" on a beta-only app, "Version 1.1 (Beta)" on an installed beta build.</summary>
    public string? BetaLine =>
        RunningBeta && InstalledVersion is { } v ? $"Version {BetaVersionText(v)} (Beta)"
        : _app.IsBetaOnly ? "This is a beta app. It is here for trying things out."
        : BetaOffer is { } offer ? $"A beta version ({offer.Version}) is available to try." : null;

    private static string BetaVersionText(Version v) => v.Build >= 0 ? v.ToString(3) : v.ToString(2);

    /// <summary>The badge shown next to the title, or null.</summary>
    public string? Badge => _app.IsBetaOnly || RunningBeta ? BetaText.Badge : BetaOffer is not null ? BetaText.Available : null;

    public bool Supported => _app.SupportsArch(_arch);

    public AppView View { get; private set; } = AppView.Details;

    public PinFlowModel? Pin { get; private set; }

    public int Percent { get; private set; }

    public string Phase { get; private set; } = string.Empty;

    public string? FailureText { get; private set; }

    public bool Installed => InstalledStore.IsInstalled(_paths, _app.Id!);

    /// <summary>
    /// Retro Games is installed but its record lacks a core file the list in use names (by name or checksum): it was installed
    /// before that core (arcade) was added. Pressing Update runs the install again, which keeps the emulator and replaces the cores.
    /// </summary>
    public bool NeedsUpdate => AppUpdates.For(_app, InstalledStore.Read(_paths), _arch) is not null;

    /// <summary>The job in progress (or the one just asked for) is an update of Retro Games that is already installed.</summary>
    public bool Updating => _updating && !Removing;

    /// <summary>The job in progress is a removal (the progress screen words change a little).</summary>
    public bool Removing => _action == AppsJobKinds.Remove;

    public string Title => View switch
    {
        AppView.Confirm => $"Remove {Name} from this box?",
        AppView.Progress => Removing ? $"Removing {Name}" : _channel == StableChannel ? $"Going back to the stable {Name}" : Updating ? $"Updating {Name}" : $"Installing {Name}",
        AppView.Done => _channel == StableChannel ? $"{Name} is back on the stable version." : Updating ? $"{Name} is up to date." : $"{Name} is ready.",
        AppView.Failed => "Something went wrong",
        _ => Name,
    };

    /// <summary>Said while a new app's screens are being opened (the launcher restarts once).</summary>
    public string FinishingLine => _updating ? $"Couchbox is restarting to change {Name}. It will be back in a few seconds. Please wait." : $"Couchbox is restarting to add {Name}. It will be on Home in a few seconds. Please wait.";

    /// <summary>The install is over but the launcher is still restarting to open the new app: the page holds the person here, so Back and Home cannot show a Home without the new tile.</summary>
    public bool Finishing => View == AppView.Progress && !Removing && Phase == AppsPhases.Finishing;

    bool IHoldsUserPage.HoldsUser => Finishing;

    /// <summary>An install that ended this recently is still shown as "ready" when the page opens (the page was reloaded by the restart).</summary>
    public static readonly TimeSpan ReadyShownFor = TimeSpan.FromSeconds(30);

    public const string KeepGoingLine = "You can keep using Couchbox. It keeps going if you leave this screen.";

    public IReadOnlyList<AppButton> Buttons => WithBeta(DetailButtons);

    // The beta buttons sit just before Remove (or after Install on an app that is not installed yet).
    private IReadOnlyList<AppButton> WithBeta(IReadOnlyList<AppButton> buttons)
    {
        if (View != AppView.Details || !Supported)
        {
            return buttons;
        }

        var extra = new List<AppButton>();
        if (BetaOffer is { } offer)
        {
            extra.Add(new(BetaId, Installed ? $"Update to beta {offer.Version}" : $"Install beta {offer.Version}"));
        }

        if (CanReturnToStable)
        {
            extra.Add(new(StableId, BetaText.GoBackLabel));
        }

        if (extra.Count == 0)
        {
            return buttons;
        }

        var at = buttons.ToList().FindIndex(b => b.Id == RemoveId);
        var all = buttons.ToList();
        all.InsertRange(at < 0 ? all.Count : at, extra);
        return all;
    }

    private IReadOnlyList<AppButton> DetailButtons => View switch
    {
        AppView.Details when !Supported => [],
        AppView.Details when Installed && HasPage => [new(OpenId, "Open"), new(RemoveId, "Remove")],
        AppView.Details when Installed && IsSystem => [new(RemoveId, "Remove")],
        AppView.Details when Installed && HasSettings && NeedsUpdate => [new(OpenId, "Open"), new(UpdateId, "Update"), new(SettingsId, "Settings"), new(RemoveId, "Remove")],
        AppView.Details when Installed && HasSettings => [new(OpenId, "Open"), new(SettingsId, "Settings"), new(RemoveId, "Remove")],
        AppView.Details when Installed && NeedsUpdate => [new(OpenId, "Open"), new(UpdateId, "Update"), new(RemoveId, "Remove")],
        AppView.Details when Installed => [new(OpenId, "Open"), new(RemoveId, "Remove")],
        AppView.Details => [new(InstallId, "Install")],
        AppView.Confirm when _removeChoice is not null => [new(KeepId, "Keep"), new(ConfirmRemoveId, _removeChoice.KeepLabel), new(ConfirmRemoveForgetId, _removeChoice.ForgetLabel)],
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
            if (View is AppView.Details or AppView.Failed or AppView.Done)
            {
                // A job started somewhere else (the web page, an earlier visit): an install of what is already installed is an update.
                _updating = _action == AppsJobKinds.Install && Installed && !IsSystem;
            }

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
        else if (View == AppView.Details && mine && status.State == AppsJobStates.Done && status.Job == AppsJobKinds.Install && !_readyShown
                 && status.FinishedAt is { } doneAt && _time.GetUtcNow() - doneAt < ReadyShownFor && Installed && !IsSystem)
        {
            // The launcher restarted to open the new app and this page opened after it: it says "ready", as the page before the restart would have.
            _readyShown = true;
            _action = AppsJobKinds.Install;
            View = AppView.Done;
            _focus = 0;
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
        var worked = status is { State: AppsJobStates.Done } || (forgotten && (Removing ? !Installed : Updating ? !NeedsUpdate : Installed));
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

                // Finishing up: stay until the launcher is back with the new app (a few seconds).
                if (Finishing)
                {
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
                _channel = null;
                AskForPin(AppsJobKinds.Install, update: false);
                break;
            case UpdateId:
                _channel = null;
                AskForPin(AppsJobKinds.Install, update: true);
                break;
            case BetaId:
                _channel = Catalog.BetaChannel;
                AskForPin(AppsJobKinds.Install, update: Installed);
                break;
            case StableId:
                _channel = StableChannel;
                AskForPin(AppsJobKinds.Install, update: true);
                break;
            case TryAgainId:
                AskForPin(AppsJobKinds.Install, update: _updating);
                break;
            case RemoveId:
                View = AppView.Confirm;
                _focus = 0; // Keep is the safe answer and starts highlighted
                break;
            case ConfirmRemoveId:
                _forget = false;
                AskForPin(AppsJobKinds.Remove, update: false);
                break;
            case ConfirmRemoveForgetId:
                _forget = true;
                AskForPin(AppsJobKinds.Remove, update: false);
                break;
            case KeepId:
            case BackId:
            case DoneId:
                Leave(AppView.Details);
                break;
            case OpenId:
                OpenRequested?.Invoke();
                break;
            case SettingsId:
                SettingsRequested?.Invoke();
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

    private void AskForPin(string action, bool update)
    {
        _action = action;
        _updating = update;
        DropPin();
        // A session of its own: this PIN check never opens Settings.
        Pin = new PinFlowModel(_pins, new PinSession(), PinFlowMode.Unlock)
        {
            EnterPrompt = action == AppsJobKinds.Remove ? $"Enter your PIN to remove {Name}"
                : _channel == Catalog.BetaChannel ? $"Enter your PIN to get the beta of {Name}"
                : _channel == StableChannel ? $"Enter your PIN to go back to the stable {Name}" : update ? $"Enter your PIN to update {Name}" : $"Enter your PIN to install {Name}",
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
        if (_appRunning?.Invoke() == true)
        {
            // Never change an app under the person while it is open.
            Fail(_app.Id == SteamApp.Id ? SteamIsOpenText : IsOpenText);
            return;
        }

        if (removing && _forget)
        {
            // The PIN is in: the app forgets what it kept (Home: the Home Assistant connection) before the removal starts.
            _removeChoice?.Forget();
        }

        var result = removing ? await _client.RemoveAsync(_app.Id!)
            : _channel == Catalog.BetaChannel ? await _client.InstallBetaAsync(_app.Id!)
            : _channel == StableChannel ? await _client.ReturnToStableAsync(_app.Id!)
            : await _client.InstallAsync(_app.Id!);
        if (!result.Ok)
        {
            Fail(result.Message ?? (removing ? CouldNotRemove : CouldNotInstall));
            return;
        }

        _lost = 0;
        Changed?.Invoke();
    }
}
