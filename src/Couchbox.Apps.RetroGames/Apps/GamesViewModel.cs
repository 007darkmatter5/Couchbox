using Couchbox.Launcher.Hardware;
using System.Globalization;
using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Apps;

/// <summary>One thing in the bar above the grid: the Search tile, or a chip (All, then one per system).</summary>
public sealed record BarItem(string Id, string Label, bool IsSearch);

/// <summary>
/// The Games page: a bar (Search, All, one chip per system that has games, then Controls (the gear), View, ROMs folder, Games library) above the games, shown as a grid of
/// tiles with box art or as a list (title and system per row, with the highlighted game's box art on the right). The View
/// chip is the last one in the bar so the other chips keep their places; pressing it flips tiles and list, keeps the
/// highlighted game and remembers the choice (<see cref="GamesViewStore"/>). Search and the chip combine, in both views.
/// Back clears both before it goes Home.
/// </summary>
public sealed class GamesViewModel : INavPage, IReadyToLeavePage
{
    public const string OfflineText = "Your Games folder is offline right now.";
    public const string NoFolderText = "Add a Games folder in Settings, Network folders.";
    public const string EmptyText = "No NES or SNES games in your Games folder yet.";
    public const string DidNotStartText = "That game didn't start.";
    public const string ArcadeUpdateText = "Arcade games need an update: open Store, Retro Games, then Update.";
    public const string AllOffText = "All your game systems are switched off. Turn some on in Retro Games settings, Systems.";
    public const string ScanningText = "Looking for your games…";
    public const string ChooseRomsTitle = "Choose your ROMs folder";
    public const string ChooseRomsLine = "Pick the folder inside your Games folder that holds your games.";
    public const string RomsMissingTitle = "Couldn't find your ROMs folder.";
    public const string ChooseRomsButton = "Choose ROMs folder";
    public const string AddFolderId = "add-folder";
    public const string SearchId = "search";
    public const string AllId = "all";
    public const string ViewId = "view";
    public const string RomsId = "roms-folder";
    public const string RomsLabel = "ROMs folder";
    public const string LibraryId = "games-library";
    public const string LibraryLabel = "Games library";
    public const string SettingsId = "games-settings";
    public const string SettingsLabel = "Settings";
    public const string ControllerMapId = "controller-map";
    public const string ControllerMapLabel = "Controls";
    public const string SearchLabel = "Search your games";
    public const string BackHintText = "Press Back to see all your games.";
    private const int Columns = 4;
    private const int MaxSearch = 40;

    private readonly GameLibrary _library;
    private readonly GamePlayer _player;
    private readonly GameArtResolver? _art;
    private readonly SystemSwitches? _switches;
    private IReadOnlyList<GameEntry> _scanned = [];
    private LibraryState _scanState = LibraryState.Found;
    private CancellationToken _artToken;
    private readonly GamesViewStore? _viewStore;
    private TileGrid _grid = new(Columns);
    private IReadOnlyList<GameEntry> _all = [];
    private CancellationTokenSource? _scan;
    private string? _focusEntry;

    private readonly GameTidyService? _tidy;

    public GamesViewModel(GameLibrary library, GamePlayer player, GameArtResolver? art = null, GamesViewStore? viewStore = null, GameTidyService? tidy = null, SystemSwitches? switches = null)
    {
        _switches = switches;
        _library = library;
        _tidy = tidy;
        if (_tidy is not null)
        {
            // A tidy-up (here or from the web page) renamed games: look again so the grid shows the new places. The
            // player has already moved the last-played path (it is subscribed first), so the highlight stays on its game.
            _tidy.PathsMoved += OnPathsMoved;
        }

        _player = player;
        _art = art;
        _viewStore = viewStore;
        View = viewStore?.Load() ?? GamesView.Tiles;
        _grid = new TileGrid(View == GamesView.List ? 1 : Columns);
        _player.Changed += OnPlayerChanged;
        if (_art is not null)
        {
            _art.ArtFound += OnArtFound;
        }
    }

    public event Action? Changed;

    /// <summary>Raised when the empty page's button is pressed: open Settings so a Games folder can be added.</summary>
    public event Action? AddFolderRequested;

    /// <summary>Raised when the ROMs folder chip or the "Choose ROMs folder" / "ROMs folder" button is pressed: open the picker (it asks for the PIN like Settings).</summary>
    public event Action? ChooseRomsRequested;

    /// <summary>Raised when the Controls (gear) chip is pressed: open the Controller map (no PIN).</summary>
    public event Action? ControllerMapRequested;

    /// <summary>Raised when the Games library chip or button is pressed: open the library (it asks for the PIN like Settings).</summary>
    public event Action? OpenLibraryRequested;

    /// <summary>Raised when the Settings chip or button is pressed: open Retro Games settings (it asks for the PIN like Settings).</summary>
    public event Action? OpenSettingsRequested;

    public bool Scanning { get; private set; } = true;

    /// <summary>True when arcade games were found but the arcade core is not on this box yet; they are not shown.</summary>
    public bool ArcadeNeedsUpdate { get; private set; }

    /// <summary>The one line that tells how to get arcade (above the games, or instead of "no games" when nothing else is there).</summary>
    public string? ArcadeUpdateLine => !Scanning && ArcadeNeedsUpdate ? ArcadeUpdateText : null;

    public LibraryState State { get; private set; } = LibraryState.Found;

    /// <summary>The games shown now: the scan result with the search and the chip applied.</summary>
    public IReadOnlyList<GameEntry> Games { get; private set; } = [];

    public int Index => _grid.Index;

    /// <summary>Tiles or list. Read from the saved choice when the page opens.</summary>
    public GamesView View { get; private set; }

    public bool IsList => View == GamesView.List;

    /// <summary>The View chip says what is showing now.</summary>
    public string ViewChipText => IsList ? "View: List" : "View: Tiles";

    /// <summary>The game the list's side panel shows: the one the highlight is on (or would land on), null with no games.</summary>
    public GameEntry? Highlighted => Games.Count > 0 && _grid.Index < Games.Count ? Games[_grid.Index] : null;

    public string? Notice { get; private set; }

    public bool Playing => _player.IsPlaying;

    public string? PlayingTitle => _player.Current?.Title;

    /// <summary>The game's process is over and the launcher is tidying up: the card says so instead of "Playing …".</summary>
    public bool Closing => _player.Closing;

    /// <summary>The text of the search (as typed; compared ignoring case and extra spaces).</summary>
    public string Search { get; private set; } = string.Empty;

    /// <summary>The system id the chip filters on, or null for All.</summary>
    public string? SystemFilter { get; private set; }

    /// <summary>The search keyboard, while it is open.</summary>
    public KeyboardModel? Keyboard { get; private set; }

    /// <summary>True while the highlight is in the bar above the grid.</summary>
    public bool InBar { get; private set; }

    public int BarIndex { get; private set; }

    public IReadOnlyList<BarItem> Bar { get; private set; } = [];

    /// <summary>The bar shows once there are games, never while looking.</summary>
    public bool ShowBar => !Scanning && _all.Count > 0;

    public bool Filtered => NormalizedSearch.Length > 0 || SystemFilter is not null;

    public string NormalizedSearch => Normalize(Search);

    /// <summary>The Home key leaves at once (Back would first close the keyboard or clear the search); not while a game runs.</summary>
    public bool ReadyToLeave => !Playing;

    /// <summary>The last scan. Tests await it.</summary>
    public Task Work { get; private set; } = Task.CompletedTask;

    public string? EmptyMessage => Scanning || _all.Count > 0
        ? null
        : _scanned.Count > 0 ? AllOffText : State switch
        {
            LibraryState.NoFolder => ArcadeNeedsUpdate ? ArcadeUpdateText : NoFolderText,
            LibraryState.Offline => OfflineText,
            _ => ArcadeNeedsUpdate ? ArcadeUpdateText : EmptyText,
        };

    /// <summary>The "Choose your ROMs folder" prompt (also above local games, which stay shown).</summary>
    public bool ShowRomsPrompt => !Scanning && State is LibraryState.ChooseRomsFolder or LibraryState.RomsFolderMissing;

    public string RomsPromptTitle => State == LibraryState.RomsFolderMissing ? RomsMissingTitle : ChooseRomsTitle;

    /// <summary>
    /// A "ROMs folder" button for the page with no games where a Games folder answers (so the pick can be changed). Not for
    /// "no folder" (the picker has nothing to browse; that page keeps "Add a Games folder") nor "offline" (nothing to look in).
    /// </summary>
    public bool ShowRomsButton => !Scanning && _all.Count == 0 && State == LibraryState.Empty;

    /// <summary>The button below the text: the prompt's, or the empty page's.</summary>
    public bool ShowRomsAction => ShowRomsPrompt || ShowRomsButton;

    /// <summary>
    /// A "Games library" button below the ROMs folder button, for the pages with no games (and so no bar) that have the
    /// ROMs folder button. With games the bar has the chip.
    /// </summary>
    public bool ShowLibraryButton => ShowRomsAction && _all.Count == 0;

    /// <summary>
    /// A "Settings" button below the "Games library" button, on the same pages: with no games (and so no bar), box art logins
    /// can still be entered before the first scan. With games the bar has the chip.
    /// </summary>
    public bool ShowSettingsButton => ShowLibraryButton;

    /// <summary>True while the highlight is on the prompt's button.</summary>
    public bool InPrompt { get; private set; }

    /// <summary>True while the highlight is on the "Settings" button (below the "Games library" button).</summary>
    public bool InSettingsButton { get; private set; }

    /// <summary>A mouse click on the "Settings" button.</summary>
    public void ActivateSettings()
    {
        if (!Playing && ShowSettingsButton && Keyboard is null)
        {
            OpenSettingsRequested?.Invoke();
        }
    }

    /// <summary>True while the highlight is on the "Games library" button (below the prompt's button).</summary>
    public bool InLibraryButton { get; private set; }

    /// <summary>A mouse click on the "Games library" button.</summary>
    public void ActivateLibrary()
    {
        if (!Playing && ShowLibraryButton && Keyboard is null)
        {
            OpenLibraryRequested?.Invoke();
        }
    }

    /// <summary>A mouse click on the prompt's button.</summary>
    public void ActivateChooseRoms()
    {
        if (!Playing && ShowRomsAction && Keyboard is null)
        {
            ChooseRomsRequested?.Invoke();
        }
    }

    public bool ShowAddFolder => !Scanning && _all.Count == 0 && State == LibraryState.NoFolder;

    public string SearchTileText => NormalizedSearch.Length == 0 ? "Search" : "Search: " + NormalizedSearch;

    /// <summary>A line like: Search "zel" · SNES · 3 games. Null when nothing is applied or nothing matches.</summary>
    public string? FilterLine
    {
        get
        {
            if (!ShowBar || !Filtered || Games.Count == 0)
            {
                return null;
            }

            var count = Games.Count == 1 ? "1 game" : Games.Count.ToString(CultureInfo.InvariantCulture) + " games";
            return string.Join(" · ", Applied().Append(count));
        }
    }

    /// <summary>The line when the search or chip leaves nothing, else null.</summary>
    public string? NoMatchLine
    {
        get
        {
            if (!ShowBar || !Filtered || Games.Count > 0)
            {
                return null;
            }

            var system = SystemFilter is null ? string.Empty : SystemName(SystemFilter);
            if (NormalizedSearch.Length == 0)
            {
                return "No " + system + " games.";
            }

            var quoted = "\"" + NormalizedSearch + "\"";
            return "No games match " + quoted + (system.Length > 0 ? " in " + system : string.Empty) + ".";
        }
    }

    /// <summary>The picture for this game, or null while it is not known (the tile draws a title card).</summary>
    public string? ArtUrl(GameEntry game) => _art?.ArtUrl(game);

    /// <summary>Back from the ROMs folder picker or the Games library: after the next scan the highlight is on that chip (or button).</summary>
    public void FocusEntry(string id) => _focusEntry = id;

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
        if (_switches?.TakeSwitchedSinceLook() == true && _library.Recent(RecentScan) is { } recent)
        {
            // A system was just switched on or off: what the last scan found is still right, and visibility is only a filter. No rescan.
            result = recent;
        }
        else
        {
            try
            {
                result = await _library.ScanAsync(token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            _library.Remember(result);
        }

        if (token.IsCancellationRequested)
        {
            return;
        }

        ArcadeNeedsUpdate = result.ArcadeNeedsUpdate;
        _scanState = result.State;
        _scanned = result.Games;
        _artToken = token;
        ApplyVisibility();
        BarIndex = Math.Clamp(BarIndex, 0, Bar.Count - 1);
        Scanning = false;
        InPrompt = ShowRomsAction;
        InLibraryButton = false;
        InSettingsButton = false;
        var last = _player.LastPath is { } p ? _all.ToList().FindIndex(g => g.Path == p) : -1;
        Refilter(last >= 0 ? _all[last].Path : null);
        if (_focusEntry is { } entry)
        {
            // Back from the ROMs folder picker or the Games library: the highlight is on the entry that opened it.
            _focusEntry = null;
            if (ShowBar)
            {
                InBar = true;
                InPrompt = false;
                BarIndex = Math.Max(0, Bar.ToList().FindIndex(b => b.Id == entry));
            }
            else
            {
                InPrompt = ShowRomsAction;
                InLibraryButton = entry == LibraryId && ShowLibraryButton;
                InSettingsButton = entry == SettingsId && ShowSettingsButton;
            }
        }

        if (_all.Count > 0)
        {
            _art?.Request(_all, token);
        }

        Changed?.Invoke();
    }

    /// <summary>How long a scan stays good for showing a system switched on or off without looking again.</summary>
    public static readonly TimeSpan RecentScan = TimeSpan.FromMinutes(2);

    // Everything the scan found is kept; what the grid, the chips, the search and the art see is only the games of systems that are on.
    private void ApplyVisibility()
    {
        var off = _switches?.OffIds();
        _all = off is null || off.Count == 0 ? _scanned : _scanned.Where(g => !off.Contains(g.SystemId)).ToList();
        // Games are there but every system is off: the page says so and keeps its buttons, so Settings can be reached.
        State = _scanned.Count > 0 && _all.Count == 0 ? LibraryState.Empty : _scanState;
        var present = _all.Select(g => g.SystemId).ToHashSet();
        var systems = _library.ChipSystems.Where(s => present.Contains(s.Id)).ToList();
        Bar = [new BarItem(SearchId, "Search", true), new BarItem(AllId, "All", false), .. systems.Select(s => new BarItem(s.Id, s.Name, false)), new BarItem(ControllerMapId, ControllerMapLabel, false), new BarItem(ViewId, "View", false), new BarItem(RomsId, RomsLabel, false), new BarItem(LibraryId, LibraryLabel, false), new BarItem(SettingsId, SettingsLabel, false)];
        if (SystemFilter is not null && systems.All(s => s.Id != SystemFilter))
        {
            SystemFilter = null;
        }
    }

    /// <summary>
    /// A system was switched on or off (or its tag changed): show the games of the systems that are on, from the scan already done.
    /// Never scans. Box art is asked for only the systems that are on, so a system switched on now gets its art now.
    /// </summary>
    public void RefreshVisibility()
    {
        if (Scanning)
        {
            return;
        }

        ApplyVisibility();
        BarIndex = Math.Clamp(BarIndex, 0, Bar.Count - 1);
        if (!ShowBar)
        {
            InBar = false;
        }

        InPrompt = !ShowBar && ShowRomsAction;
        Refilter();
        if (_all.Count > 0)
        {
            _art?.Request(_all, _artToken);
        }

        Changed?.Invoke();
    }

    private void OnArtFound(string key) => Changed?.Invoke();

    private void OnPathsMoved(IReadOnlyDictionary<string, string> moves) => _ = ScanAsync();

    private void OnPlayerChanged()
    {
        if (_player.DidNotStart)
        {
            Notice = DidNotStartText;
            _player.ClearNotice();
        }

        Changed?.Invoke();
    }

    // ---- filtering ----------------------------------------------------------------------

    /// <summary>Runs of spaces made one, the ends trimmed.</summary>
    public static string Normalize(string text) =>
        string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private string SystemName(string? id) => Bar.FirstOrDefault(b => b.Id == id)?.Label ?? string.Empty;

    private IEnumerable<string> Applied()
    {
        if (NormalizedSearch.Length > 0)
        {
            yield return "Search \"" + NormalizedSearch + "\"";
        }

        if (SystemFilter is not null)
        {
            yield return SystemName(SystemFilter);
        }
    }

    // Keeps the highlight on the same game if it is still shown, else the first.
    private void Refilter(string? keepPath = null)
    {
        keepPath ??= Games.Count > 0 && _grid.Index < Games.Count ? Games[_grid.Index].Path : null;
        var needle = NormalizedSearch;
        Games = _all
            .Where(g => (SystemFilter is null || g.SystemId == SystemFilter)
                && (needle.Length == 0 || Normalize(g.Title).Contains(needle, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var at = keepPath is null ? -1 : Games.ToList().FindIndex(g => g.Path == keepPath);
        _grid.Reset(Games.Count, Math.Max(0, at));
        if (Games.Count == 0 && ShowBar && !InBar)
        {
            InBar = true;
            BarIndex = 0;
        }
    }

    private void ClearFilters()
    {
        Search = string.Empty;
        SystemFilter = null;
        InBar = false;
        Refilter();
        _grid.Select(0);
    }

    // ---- input --------------------------------------------------------------------------

    public bool Handle(NavCommand command)
    {
        Notice = null;
        if (Playing)
        {
            // The keys are the game's.
            return true;
        }

        if (Keyboard is { } keyboard)
        {
            if (command == NavCommand.Back)
            {
                // Closes and keeps what was typed (the grid already shows it).
                Keyboard = null;
            }
            else
            {
                var outcome = keyboard.Apply(command);
                TakeText(keyboard);
                if (outcome == KeyboardOutcome.Done)
                {
                    Keyboard = null;
                }
            }

            Changed?.Invoke();
            return true;
        }

        if (command == NavCommand.Back)
        {
            // Mark's rule: a search or chip is cleared first (and the page stays); only then does Back go Home.
            if (!Filtered)
            {
                return false;
            }

            ClearFilters();
            Changed?.Invoke();
            return true;
        }

        var used = true;
        if (InPrompt && ShowRomsAction)
        {
            if (command == NavCommand.Select)
            {
                if (InSettingsButton)
                {
                    OpenSettingsRequested?.Invoke();
                }
                else if (InLibraryButton)
                {
                    OpenLibraryRequested?.Invoke();
                }
                else
                {
                    ChooseRomsRequested?.Invoke();
                }
            }
            else if (command == NavCommand.Down && ShowLibraryButton && !InLibraryButton && !InSettingsButton)
            {
                InLibraryButton = true;
            }
            else if (command == NavCommand.Down && ShowSettingsButton && InLibraryButton)
            {
                InLibraryButton = false;
                InSettingsButton = true;
            }
            else if (command == NavCommand.Up && InSettingsButton)
            {
                InSettingsButton = false;
                InLibraryButton = true;
            }
            else if (command == NavCommand.Up && InLibraryButton)
            {
                InLibraryButton = false;
            }
            else if (command == NavCommand.Down && ShowBar)
            {
                InPrompt = false;
                InBar = true;
            }
            else if (command is not (NavCommand.Up or NavCommand.Left or NavCommand.Right or NavCommand.Down))
            {
                used = false;
            }
        }
        else if (command == NavCommand.Select)
        {
            if (ShowAddFolder)
            {
                AddFolderRequested?.Invoke();
            }
            else if (InBar && ShowBar)
            {
                PressBar(BarIndex);
            }
            else if (!Scanning && Games.Count > 0)
            {
                Work = PlayAsync(Games[_grid.Index]);
            }
        }
        else if (InBar && ShowBar)
        {
            switch (command)
            {
                case NavCommand.Left:
                    BarIndex = Math.Max(0, BarIndex - 1);
                    break;
                case NavCommand.Right:
                    BarIndex = Math.Min(Bar.Count - 1, BarIndex + 1);
                    break;
                case NavCommand.Down:
                    InBar = Games.Count == 0;
                    break;
                case NavCommand.Up:
                    InPrompt = ShowRomsAction;
                    break;
                default:
                    used = false;
                    break;
            }
        }
        else if (command == NavCommand.Up && ShowBar && _grid.Index < _grid.Columns)
        {
            InBar = true;
            BarIndex = 0;
        }
        else if (IsList && command is (NavCommand.Left or NavCommand.Right))
        {
            // One column: sideways has nowhere to go. It is still ours, so it never leaks out to the launcher.
        }
        else if (!_grid.Move(command))
        {
            used = false;
        }

        Changed?.Invoke();
        return used;
    }

    private void PressBar(int index)
    {
        BarIndex = index;
        var item = Bar[index];
        if (item.IsSearch)
        {
            OpenKeyboard();
            return;
        }

        if (item.Id == ViewId)
        {
            ToggleView();
            return;
        }

        if (item.Id == RomsId)
        {
            ChooseRomsRequested?.Invoke();
            return;
        }

        if (item.Id == LibraryId)
        {
            OpenLibraryRequested?.Invoke();
            return;
        }

        if (item.Id == SettingsId)
        {
            OpenSettingsRequested?.Invoke();
            return;
        }

        if (item.Id == ControllerMapId)
        {
            ControllerMapRequested?.Invoke();
            return;
        }

        SystemFilter = item.Id == AllId ? null : item.Id;
        Refilter();
    }

    // The same games in the same order; only the shape changes, so the highlight stays on the same game.
    private void ToggleView()
    {
        View = IsList ? GamesView.Tiles : GamesView.List;
        var at = _grid.Index;
        _grid = new TileGrid(IsList ? 1 : Columns);
        _grid.Reset(Games.Count, at);
        _viewStore?.Save(View);
    }

    private void OpenKeyboard()
    {
        InPrompt = false;
        Keyboard = new KeyboardModel(SearchLabel, Search, numeric: false, secret: false, maxLength: MaxSearch);
    }

    // The grid follows the keyboard's text as it changes.
    private void TakeText(KeyboardModel keyboard)
    {
        if (keyboard.Text != Search)
        {
            Search = keyboard.Text;
            Refilter();
        }
    }

    /// <summary>A mouse click on a tile.</summary>
    public void Activate(int index)
    {
        if (!Playing && !Scanning && Keyboard is null && index >= 0 && index < Games.Count)
        {
            InBar = false;
            InPrompt = false;
            _grid.Select(index);
            Handle(NavCommand.Select);
        }
    }

    /// <summary>A mouse click on the Search tile or a chip.</summary>
    public void ActivateBar(int index)
    {
        if (!Playing && ShowBar && Keyboard is null && index >= 0 && index < Bar.Count)
        {
            Notice = null;
            InBar = true;
            InPrompt = false;
            PressBar(index);
            Changed?.Invoke();
        }
    }

    /// <summary>A mouse click on an on-screen keyboard key.</summary>
    public void ClickKey(int row, int column)
    {
        if (Keyboard is not { } keyboard)
        {
            return;
        }

        var outcome = keyboard.Click(row, column);
        TakeText(keyboard);
        if (outcome == KeyboardOutcome.Done)
        {
            Keyboard = null;
        }

        Changed?.Invoke();
    }

    /// <summary>A key from a physical keyboard: with the keyboard open it types into it; on the page it opens the search.</summary>
    public bool HandleText(string key)
    {
        if (Playing || !ShowBar)
        {
            return false;
        }

        if (Keyboard is null)
        {
            if (key.Length != 1 || key[0] < ' ' || key[0] > '~')
            {
                return false;
            }

            // The highlight stays where it was: Back or Done lands on the same game.
            OpenKeyboard();
        }

        var used = Keyboard!.TypeFromKeyboard(key);
        TakeText(Keyboard);
        Changed?.Invoke();
        return used;
    }

    private async Task PlayAsync(GameEntry game)
    {
        var outcome = await _player.LaunchAsync(game);
        Notice = outcome switch
        {
            LaunchOutcome.Offline => OfflineText,
            LaunchOutcome.Unavailable => DidNotStartText,
            LaunchOutcome.TidyBusy => TidyGate.BusyText,
            _ => null,
        };
        Changed?.Invoke();
    }

    public void Forget()
    {
        _scan?.Cancel();
        if (_tidy is not null)
        {
            _tidy.PathsMoved -= OnPathsMoved;
        }

        _player.Changed -= OnPlayerChanged;
        if (_art is not null)
        {
            _art.ArtFound -= OnArtFound;
        }
    }
}
