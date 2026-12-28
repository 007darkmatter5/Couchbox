using System.Globalization;
using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Apps;

/// <summary>One chip of the bar above the grid: the Search tile, a filter (All, or a console), or the Folder button.</summary>
public sealed record RecompBarItem(string Id, string Label, bool IsSearch = false);

/// <summary>
/// The Recomps grid (same shape as Retro Games' grid): a bar with Search, a filter and Folder, then the box art tiles. It looks at the recomps folder
/// apart from the page (the screen never waits for a share), asks the library to learn names and pictures in the background, and starts a pick through
/// the shared game session. Back clears a search or filter first, then goes Home. Paths and names are never logged.
/// </summary>
public sealed class RecompsViewModel : INavPage, IReadyToLeavePage
{
    public const string ChooseFolderTitle = "Choose your recomps folder";
    public const string ChooseFolderLine = "Pick the folder inside your Games folder that holds your recomps. It is separate from your ROMs folder.";
    public const string ChooseFolderButton = "Choose recomps folder";
    public const string FolderMissingTitle = "Couldn't find your recomps folder.";
    public const string OfflineText = "Can't reach your recomps folder. Check that the network folder is on, then open Recomps again.";
    public const string EmptyText = "No recomps found in your recomps folder yet. Put each recomp in its own folder there (Linux versions), then open Recomps again.";
    public const string ScanningText = "Looking for your recomps…";
    public const string DidNotStartText = "That recomp didn't start. Try again, or check it runs on Linux.";
    public const string BusyText = "Something else is playing. Close it first.";
    public const string SearchLabel = "Search your recomps";
    public const string BackHintText = "Press Back to see all your recomps.";
    public const string OpeningText = "Opening RecompLauncher…";
    public const string OpeningHint = "To use Couchbox's own grid instead, press Select for Settings.";
    public const string SettingsButtonText = "Settings";
    public const string BigPictureFailedText = "RecompLauncher didn't open. Try again from Home.";
    public const string SwitchedBackText = "Switched to Couchbox view. After the next Couchbox update, use Store → Recomps → Settings to change it.";

    /// <summary>How long the "Opening RecompLauncher…" card waits before RecompLauncher starts, so the Settings button (the way back to Couchbox view) can be reached.</summary>
    public static readonly TimeSpan OpeningDelay = TimeSpan.FromSeconds(3);

    public const string FolderChipId = "recomps-folder";

    /// <summary>The Settings chip, after Folder: Recomps settings (behind the PIN), the same place Retro Games has it.</summary>
    public const string SettingsChipId = "recomps-settings";
    public const string AllId = "all";
    public const string SearchId = "search";
    private const int Columns = 4;
    private const int MaxSearch = 40;

    private readonly RecompsLibrary _library;
    private readonly GamePlayer _player;
    private readonly TileGrid _grid = new(Columns);
    private IReadOnlyList<RecompGame> _all = [];
    private RecompsScanState _state = RecompsScanState.Found;
    private CancellationTokenSource? _scan;
    private bool _focusFolder;
    private bool _focusSettings;
    private readonly RecompsInterfaceStore? _interface;
    private readonly RecompsInterfaceMode _mode;
    private readonly TimeSpan _openingDelay;
    private bool _bpTried;
    private bool _bpStarted;
    private bool _bpFallback;
    private bool _bpLeft;

    public RecompsViewModel(RecompsLibrary library, GamePlayer player, RecompsInterfaceStore? interfaceStore = null, TimeSpan? openingDelay = null)
    {
        _library = library;
        _player = player;
        _interface = interfaceStore;
        _mode = interfaceStore?.Load() ?? RecompsInterfaceMode.Couchbox;
        _openingDelay = openingDelay ?? OpeningDelay;
        _player.Changed += OnPlayerChanged;
        if (_library.Catalog is { } catalog)
        {
            catalog.Learned += OnLearned;
        }
    }

    public event Action? Changed;

    /// <summary>RecompLauncher view ended (RecompLauncher closed, by itself or by Home or Guide): go Home. Raised once; nothing starts RecompLauncher again.</summary>
    public event Action? LeaveRequested;

    /// <summary>The Settings button of the "Opening RecompLauncher…" card: open Recomps settings (behind the PIN).</summary>
    public event Action? SettingsRequested;

    /// <summary>The Settings chip of the grid's bar was pressed: open Recomps settings (behind the PIN); Back returns here, to the grid.</summary>
    public event Action? BarSettingsRequested;

    /// <summary>The Interface mode this page opened with. Read once when the page opens.</summary>
    public RecompsInterfaceMode Mode => _mode;

    /// <summary>The "Opening RecompLauncher…" card shows: RecompLauncher view, and RecompLauncher has not started (or been given up on) yet.</summary>
    public bool Opening => _mode == RecompsInterfaceMode.RecompLauncher && !_bpFallback && !_bpStarted;

    /// <summary>True once RecompLauncher's own screen was started by this page.</summary>
    public bool BigPictureStarted => _bpStarted;

    /// <summary>The launcher this page runs in knows the Recomps settings screen (Couchbox 0.6.56 and later).</summary>
    public static bool LauncherHasSettingsScreen => Enum.IsDefined(typeof(LauncherScreen), nameof(LauncherScreen.RecompsSettings));

    /// <summary>The Folder chip or the prompt's button was pressed: open the recomps folder picker (it asks for the PIN like Settings).</summary>
    public event Action? OpenFolderRequested;

    public bool Scanning { get; private set; } = true;

    public IReadOnlyList<RecompGame> Games { get; private set; } = [];

    public int Index => _grid.Index;

    public string? Notice { get; private set; }

    public bool Playing => _player.IsPlaying;

    public string? PlayingTitle => _player.Current?.Title;

    public bool Closing => _player.Closing;

    public string Search { get; private set; } = string.Empty;

    /// <summary>The group the chip filters on, or null for All.</summary>
    public string? GroupFilter { get; private set; }

    public KeyboardModel? Keyboard { get; private set; }

    public bool InBar { get; private set; }

    public int BarIndex { get; private set; }

    public IReadOnlyList<RecompBarItem> Bar { get; private set; } = [];

    public bool ShowBar => !Scanning && _all.Count > 0;

    public bool Filtered => NormalizedSearch.Length > 0 || GroupFilter is not null;

    public string NormalizedSearch => Normalize(Search);

    public string SearchTileText => NormalizedSearch.Length == 0 ? "Search" : "Search: " + NormalizedSearch;

    /// <summary>The Home key leaves at once (Back would first close the keyboard or clear the search); not while a game runs.</summary>
    public bool ReadyToLeave => !Playing;

    public Task Work { get; private set; } = Task.CompletedTask;

    /// <summary>True when the first launch (or a lost folder) needs the prompt with its button.</summary>
    public bool ShowFolderPrompt => !Scanning && _state is RecompsScanState.ChooseFolder or RecompsScanState.FolderMissing;

    public string PromptTitle => _state == RecompsScanState.FolderMissing ? FolderMissingTitle : ChooseFolderTitle;

    /// <summary>The message for a page with no recomps to show, or null.</summary>
    public string? EmptyMessage => Scanning || _all.Count > 0 ? null : _state switch
    {
        RecompsScanState.Offline => OfflineText,
        RecompsScanState.Empty => EmptyText,
        _ => null,
    };

    /// <summary>The button below the text (prompt, offline or empty page): the highlight is on it until the person moves to the bar or grid.</summary>
    public bool InPrompt { get; private set; }

    public bool ShowFolderButton => !Scanning && _all.Count == 0 && (ShowFolderPrompt || _state is RecompsScanState.Empty or RecompsScanState.Offline);

    public string FolderButtonText => ShowFolderPrompt ? ChooseFolderButton : "Recomps folder";

    public string? FilterLine
    {
        get
        {
            if (!ShowBar || !Filtered || Games.Count == 0)
            {
                return null;
            }

            var count = Games.Count == 1 ? "1 recomp" : Games.Count.ToString(CultureInfo.InvariantCulture) + " recomps";
            var parts = new List<string>();
            if (NormalizedSearch.Length > 0)
            {
                parts.Add("Search \"" + NormalizedSearch + "\"");
            }

            if (GroupFilter is not null)
            {
                parts.Add(GroupName(GroupFilter));
            }

            return string.Join(" · ", parts.Append(count));
        }
    }

    public string? NoMatchLine => !ShowBar || !Filtered || Games.Count > 0
        ? null
        : NormalizedSearch.Length == 0 ? "No " + GroupName(GroupFilter!) + " recomps." : "No recomps match \"" + NormalizedSearch + "\".";

    /// <summary>The picture for a recomp, or null while none is known (the tile draws a title card).</summary>
    public string? ArtUrl(RecompGame game)
    {
        var catalog = _library.Catalog;
        return catalog?.LocalArt(game) is { } file ? "/recomps-art/" + catalog.KeyFor(game, file) : null;
    }

    public static string GroupName(string group) => (RecompsScanner.SystemKey(group) ?? group) switch
    {
        "n64" => "Nintendo 64",
        "gc" => "GameCube",
        "wii" => "Wii",
        "wiiu" => "Wii U",
        "switch" => "Switch",
        "switch2" => "Switch 2",
        "3ds" => "3DS",
        "ds" => "DS",
        "gba" => "Game Boy Advance",
        "gb" or "gbc" => "Game Boy",
        "psvita" => "PS Vita",
        "sms" => "Master System",
        "gg" => "Game Gear",
        "sega32x" => "32X",
        "segacd" => "Sega CD",
        "pce" => "PC Engine",
        "tg16" => "TurboGrafx-16",
        "ngp" => "Neo Geo Pocket",
        "neogeo" => "Neo Geo",
        "virtualboy" => "Virtual Boy",
        "wonderswan" => "WonderSwan",
        "dos" => "DOS",
        "nes" => "NES",
        "snes" => "SNES",
        "genesis" => "Genesis",
        "dc" => "Dreamcast",
        "saturn" => "Saturn",
        "ps1" => "PlayStation",
        "ps2" => "PlayStation 2",
        "ps3" => "PlayStation 3",
        "psp" => "PSP",
        "xbox" => "Xbox",
        "x360" => "Xbox 360",
        "pc" => "PC",
        RecompGame.OtherGroup => "Other",
        var other => other.ToUpperInvariant(),
    };

    public static string Normalize(string text) => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Back from the folder picker: the highlight is on the Folder chip (or button) once the look is done.</summary>
    public void FocusFolder() => _focusFolder = true;

    /// <summary>Back from Recomps settings: the highlight is on the Settings chip once the look is done.</summary>
    public void FocusSettings() => _focusSettings = true;

    public void CancelScan()
    {
        _scan?.Cancel();
    }

    /// <summary>Looks again. Runs apart from the page.</summary>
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
        RecompsScanResult result;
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

        _state = result.State;
        _all = result.Games;
        if (_mode == RecompsInterfaceMode.RecompLauncher && !_bpTried)
        {
            _bpTried = true;
            if (result.State is RecompsScanState.Found or RecompsScanState.Empty)
            {
                await OpenBigPictureAsync(token);
                if (!_bpFallback)
                {
                    // RecompLauncher started (or the page was left): nothing more to show here.
                    return;
                }
            }
            else
            {
                // No usable recomps folder yet: the normal page asks for it. Choosing it and coming back opens RecompLauncher.
                _bpFallback = true;
            }
        }

        Bar = BuildBar();
        BarIndex = Math.Clamp(BarIndex, 0, Math.Max(0, Bar.Count - 1));
        Scanning = false;
        InPrompt = ShowFolderButton;
        InBar = false;
        var last = _player.LastPath is { } p ? _all.ToList().FindIndex(g => g.Program == p) : -1;
        Refilter(last >= 0 ? _all[last].Program : null);
        if (_focusSettings)
        {
            _focusSettings = false;
            if (ShowBar)
            {
                InBar = true;
                BarIndex = Math.Max(0, BarIndexOf(SettingsChipId));
            }
        }
        else if (_focusFolder)
        {
            _focusFolder = false;
            if (ShowFolderButton)
            {
                InPrompt = true;
            }
            else if (ShowBar)
            {
                InBar = true;
                BarIndex = Math.Max(0, BarIndexOf(FolderChipId));
            }
        }

        Changed?.Invoke();
        // Names and pictures come from RecompLauncher's own list; learned apart from the page, then the grid refreshes.
        _library.Catalog?.LearnInBackground(_all);
    }

    private int BarIndexOf(string id)
    {
        for (var i = 0; i < Bar.Count; i++)
        {
            if (Bar[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    private List<RecompBarItem> BuildBar()
    {
        var bar = new List<RecompBarItem> { new(SearchId, "Search", IsSearch: true) };
        var groups = _all.Select(g => g.Group).Distinct().OrderBy(g => g == RecompGame.OtherGroup ? 1 : 0).ThenBy(GroupName, StringComparer.OrdinalIgnoreCase).ToList();
        if (groups.Count > 1)
        {
            bar.Add(new RecompBarItem(AllId, "All"));
            bar.AddRange(groups.Select(g => new RecompBarItem(g, GroupName(g))));
        }

        bar.Add(new RecompBarItem(FolderChipId, "Folder"));
        bar.Add(new RecompBarItem(SettingsChipId, SettingsButtonText));
        return bar;
    }

    // The scan result is the same; the names and pictures changed: show them (and a console chip once the catalog told the console).
    private void OnLearned()
    {
        if (Scanning || Playing)
        {
            return;
        }

        var learned = _all.Select(g => _library.Catalog!.Identify(g)).ToList();
        _all = learned;
        var keep = Games.Count > 0 && _grid.Index < Games.Count ? Games[_grid.Index].Program : null;
        Bar = BuildBar();
        if (GroupFilter is not null && Bar.All(b => b.Id != GroupFilter))
        {
            GroupFilter = null;
        }

        BarIndex = Math.Clamp(BarIndex, 0, Math.Max(0, Bar.Count - 1));
        Refilter(keep);
        Changed?.Invoke();
    }

    // RecompLauncher view: wait a moment (the Settings button is the way back to Couchbox view), then start RecompLauncher's own screen once.
    // It has no watchdog (that is only for the Couchbox view's --play start). When RecompLauncher is over, however it ended, the page goes Home.
    private async Task OpenBigPictureAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(_openingDelay, token);
            var (state, path) = await _library.Folder.ResolveAsync(token);
            if (state != RecompsFolderState.Ok || path is null)
            {
                _bpFallback = true;
                return;
            }

            var outcome = await _player.LaunchAsync(RecompsBigPictureEngine.EntryFor(path), token);
            if (token.IsCancellationRequested && outcome != LaunchOutcome.Started)
            {
                return;
            }

            if (outcome == LaunchOutcome.Started)
            {
                _bpStarted = true;
                if (token.IsCancellationRequested)
                {
                    // The page was left while RecompLauncher was starting: it must not stay up behind Couchbox.
                    await _player.EndAsync();
                }

                if (!_player.IsPlaying)
                {
                    Leave();
                }

                Changed?.Invoke();
                return;
            }

            Notice = outcome switch
            {
                LaunchOutcome.Busy => BusyText,
                LaunchOutcome.Offline => OfflineText,
                _ => BigPictureFailedText,
            };
            _bpFallback = true;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Leave()
    {
        if (_bpLeft)
        {
            return;
        }

        _bpLeft = true;
        LeaveRequested?.Invoke();
    }

    /// <summary>The Settings button on the "Opening RecompLauncher…" card. Stops RecompLauncher from starting, then opens Recomps settings.</summary>
    public void OpenSettings()
    {
        if (!Opening)
        {
            return;
        }

        _scan?.Cancel();
        if (LauncherHasSettingsScreen)
        {
            SettingsRequested?.Invoke();
            return;
        }

        // An older Couchbox (0.6.55) has no settings screen: go straight back to Couchbox view so there is always a way out.
        if (_interface?.Save(RecompsInterfaceMode.Couchbox) == true)
        {
            _bpFallback = true;
            Notice = SwitchedBackText;
            _bpTried = true;
            _ = ScanAsync();
        }
    }

    private void OnPlayerChanged()
    {
        if (_bpStarted && !_player.IsPlaying)
        {
            Leave();
        }

        if (_player.DidNotStart)
        {
            Notice = DidNotStartText;
            _player.ClearNotice();
        }

        Changed?.Invoke();
    }

    private void Refilter(string? keepProgram = null)
    {
        keepProgram ??= Games.Count > 0 && _grid.Index < Games.Count ? Games[_grid.Index].Program : null;
        var needle = NormalizedSearch;
        Games = _all
            .Where(g => (GroupFilter is null || g.Group == GroupFilter)
                && (needle.Length == 0 || Normalize(g.Title).Contains(needle, StringComparison.OrdinalIgnoreCase)
                    || Normalize(g.FolderName).Contains(needle, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var at = keepProgram is null ? -1 : Games.ToList().FindIndex(g => g.Program == keepProgram);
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
        GroupFilter = null;
        InBar = false;
        Refilter();
        _grid.Select(0);
    }

    // ---- input --------------------------------------------------------------------------

    public bool Handle(NavCommand command)
    {
        if (Playing)
        {
            // The keys are the game's.
            Notice = null;
            return true;
        }

        if (Opening)
        {
            // The "Opening RecompLauncher…" card: Select is its Settings button; Back, Home and Menu are the launcher's (they leave before RecompLauncher starts).
            if (command == NavCommand.Select)
            {
                OpenSettings();
                return true;
            }

            return false;
        }

        Notice = null;

        if (Keyboard is { } keyboard)
        {
            if (command == NavCommand.Back)
            {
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
            // A search or filter is cleared first (and the page stays); only then does Back go Home.
            if (!Filtered)
            {
                return false;
            }

            ClearFilters();
            Changed?.Invoke();
            return true;
        }

        var used = true;
        if (InPrompt && ShowFolderButton)
        {
            if (command == NavCommand.Select)
            {
                OpenFolderRequested?.Invoke();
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
            if (InBar && ShowBar)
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
                    InPrompt = ShowFolderButton;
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

        if (item.Id == FolderChipId)
        {
            OpenFolderRequested?.Invoke();
            return;
        }

        if (item.Id == SettingsChipId)
        {
            if (LauncherHasSettingsScreen)
            {
                BarSettingsRequested?.Invoke();
            }

            return;
        }

        GroupFilter = item.Id == AllId ? null : item.Id;
        Refilter();
    }

    private void OpenKeyboard()
    {
        InPrompt = false;
        Keyboard = new KeyboardModel(SearchLabel, Search, numeric: false, secret: false, maxLength: MaxSearch);
    }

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

    /// <summary>A mouse click on the prompt's button.</summary>
    public void ActivateFolderButton()
    {
        if (!Playing && ShowFolderButton && Keyboard is null)
        {
            OpenFolderRequested?.Invoke();
        }
    }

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

    /// <summary>A key from a physical keyboard: it opens the search and types into it.</summary>
    public bool HandleText(string key)
    {
        if (Playing || !ShowBar)
        {
            return false;
        }

        if (Keyboard is null)
        {
            OpenKeyboard();
            InBar = true;
        }

        var used = Keyboard!.TypeFromKeyboard(key);
        TakeText(Keyboard);
        Changed?.Invoke();
        return used;
    }

    private async Task PlayAsync(RecompGame game)
    {
        var outcome = await _player.LaunchAsync(game.ToEntry());
        Notice = outcome switch
        {
            LaunchOutcome.Offline => OfflineText,
            LaunchOutcome.Unavailable => DidNotStartText,
            LaunchOutcome.Busy => BusyText,
            _ => null,
        };
        Changed?.Invoke();
    }

    public void Forget()
    {
        _scan?.Cancel();
        _player.Changed -= OnPlayerChanged;
        if (_library.Catalog is { } catalog)
        {
            catalog.Learned -= OnLearned;
        }
    }
}
