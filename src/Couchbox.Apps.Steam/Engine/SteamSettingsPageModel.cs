using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;

namespace Couchbox.Apps.Steam;

/// <summary>
/// Steam's own settings (the Settings button of Steam's Store page, behind the PIN, never in the box's Settings): free space, "Steam is using X GB",
/// the library folder, the generic app Updates row and (Steam 1.1) "Keep Steam running for faster game launches" and the list of installed games
/// with "Show on Home". Nothing else.
/// </summary>
public sealed class SteamSettingsPageModel : INavPage
{
    public const string Title = "Steam settings";
    public const string UpdatesId = "updates";
    public const string UpdatesLabel = "Updates";
    public const string KeepId = "keep";
    public const string KeepLabel = "Keep Steam running for faster game launches";
    public const string GamesId = "games";
    public const string GamesLabel = "Games on Home";
    public const string KeepNote = "Off: Steam starts only when a game or Steam is opened. On: Steam waits hidden in the background.";
    public const string GamesNote = "Press OK on a game to change Show on Home. A game that is taken off Home stays installed.";
    public const string NoGamesText = "No games are installed yet.";
    public const string ShownText = "Show on Home: Yes";
    public const string HiddenText = "Show on Home: No";
    public const int RowsShown = 6;
    public const string GameIdPrefix = "g:";

    private readonly Func<SteamStorageInfo> _measure;
    private readonly Func<PendingAppUpdate?>? _pendingUpdate;
    private readonly string _libraryDir;
    private readonly Func<bool> _keepRunning;
    private readonly Action<bool>? _setKeepRunning;
    private readonly Func<IReadOnlyList<SteamGame>> _games;
    private readonly Func<string, bool> _isShown;
    private readonly Action<string, bool>? _setShown;
    private SteamStorageInfo? _info;
    private bool _listing;
    private int _focus;
    private int _top;

    public SteamSettingsPageModel(Func<SteamStorageInfo>? measure = null, Func<PendingAppUpdate?>? pendingUpdate = null, string? libraryDir = null,
        Func<bool>? keepRunning = null, Action<bool>? setKeepRunning = null, Func<IReadOnlyList<SteamGame>>? games = null, Func<string, bool>? isShown = null, Action<string, bool>? setShown = null)
    {
        _keepRunning = keepRunning ?? (() => false);
        _setKeepRunning = setKeepRunning;
        _games = games ?? (() => []);
        _isShown = isShown ?? (_ => true);
        _setShown = setShown;
        _libraryDir = libraryDir ?? SteamApp.LibraryDir;
        _measure = measure ?? (() => SteamStorage.Measure(_libraryDir));
        _pendingUpdate = pendingUpdate;
    }

    public event Action? Changed;

    /// <summary>Raised when the Updates row is pressed: open the generic updates screen for Steam.</summary>
    public event Action? UpdatesRequested;

    /// <summary>True while the list of games is showing (Back returns to the main settings).</summary>
    public bool ShowingGames => _listing;

    public string Heading => _listing ? GamesLabel : Title;

    public IReadOnlyList<string> Lines
    {
        get
        {
            if (_listing)
            {
                var all = _games();
                return all.Count == 0 ? [NoGamesText] : [GamesNote, $"{Math.Min(_focus + 1, all.Count)} of {all.Count}"];
            }

            return
            [
                SteamStorage.FreeLine(_info ?? SteamStorageInfo.Unknown with { FreeBytes = SteamStorage.Disk(_libraryDir).Free, TotalBytes = SteamStorage.Disk(_libraryDir).Total }),
                SteamStorage.UsingLine(_info),
                SteamStorage.LibraryLine(_libraryDir),
            ];
        }
    }

    /// <summary>A line under the buttons that explains the highlighted one (main view only).</summary>
    public string? Note => _listing ? null : FocusId == KeepId ? KeepNote : FocusId == GamesId ? GamesNote : null;

    public IReadOnlyList<AppButton> Buttons
    {
        get
        {
            if (_listing)
            {
                var all = _games();
                return all.Skip(_top).Take(RowsShown).Select(g => new AppButton(GameIdPrefix + g.AppId, g.Name + " · " + (_isShown(g.AppId) ? ShownText : HiddenText))).ToList();
            }

            return
            [
                new(UpdatesId, UpdatesText()),
                new(KeepId, KeepLabel + ": " + (_keepRunning() ? "On" : "Off")),
                new(GamesId, GamesLabel),
            ];
        }
    }

    public string FocusId
    {
        get
        {
            var buttons = Buttons;
            if (_listing)
            {
                return buttons.Count == 0 ? string.Empty : buttons[Math.Clamp(_focus - _top, 0, buttons.Count - 1)].Id;
            }

            return buttons[Math.Clamp(_focus, 0, buttons.Count - 1)].Id;
        }
    }

    private int Count => _listing ? _games().Count : 3;

    private string UpdatesText()
    {
        try
        {
            return UpdatesLabel + ": " + (_pendingUpdate?.Invoke()?.Reason ?? AppUpdatePageModel.UpToDateText);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return UpdatesLabel + ": " + AppUpdatePageModel.UpToDateText;
        }
    }

    /// <summary>Counts what the library holds, off the page's thread, then redraws. Safe to call more than once.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        try
        {
            var info = await Task.Run(_measure, ct);
            _info = info;
            Changed?.Invoke();
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    public bool Handle(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Select:
                Press(FocusId);
                return true;
            case NavCommand.Up or NavCommand.Left:
                Move(-1);
                return true;
            case NavCommand.Down or NavCommand.Right:
                Move(1);
                return true;
            case NavCommand.Back when _listing:
                // Back from the list of games returns to the main settings with "Games on Home" highlighted.
                _listing = false;
                _focus = 2;
                Changed?.Invoke();
                return true;
            default:
                // Back (to Steam's Store page), Home and Menu are the launcher's.
                return false;
        }
    }

    private void Move(int by)
    {
        var count = Count;
        _focus = count == 0 ? 0 : Math.Clamp(_focus + by, 0, count - 1);
        if (_listing)
        {
            _top = Math.Clamp(_top, Math.Max(0, _focus - RowsShown + 1), _focus);
        }

        Changed?.Invoke();
    }

    private void Press(string id)
    {
        if (id == UpdatesId)
        {
            UpdatesRequested?.Invoke();
        }
        else if (id == KeepId)
        {
            _setKeepRunning?.Invoke(!_keepRunning());
        }
        else if (id == GamesId)
        {
            _listing = true;
            _focus = 0;
            _top = 0;
        }
        else if (id.StartsWith(GameIdPrefix, StringComparison.Ordinal))
        {
            var appId = id[GameIdPrefix.Length..];
            _setShown?.Invoke(appId, !_isShown(appId));
        }

        Changed?.Invoke();
    }

    public bool HandleText(string key) => false;

    /// <summary>A mouse click on a row.</summary>
    public void Activate(string id)
    {
        var index = _listing
            ? _games().ToList().FindIndex(g => GameIdPrefix + g.AppId == id)
            : Buttons.ToList().FindIndex(b => b.Id == id);
        if (index >= 0)
        {
            _focus = index;
            Press(id);
        }
    }
}
