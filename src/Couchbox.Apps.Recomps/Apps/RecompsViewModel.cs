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
    public const string FolderChipId = "recomps-folder";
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

    public RecompsViewModel(RecompsLibrary library, GamePlayer player)
    {
        _library = library;
        _player = player;
        _player.Changed += OnPlayerChanged;
        if (_library.Catalog is { } catalog)
        {
            catalog.Learned += OnLearned;
        }
    }

    public event Action? Changed;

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

    public static string GroupName(string group) => group switch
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
        Bar = BuildBar();
        BarIndex = Math.Clamp(BarIndex, 0, Math.Max(0, Bar.Count - 1));
        Scanning = false;
        InPrompt = ShowFolderButton;
        InBar = false;
        var last = _player.LastPath is { } p ? _all.ToList().FindIndex(g => g.Program == p) : -1;
        Refilter(last >= 0 ? _all[last].Program : null);
        if (_focusFolder)
        {
            _focusFolder = false;
            if (ShowFolderButton)
            {
                InPrompt = true;
            }
            else if (ShowBar)
            {
                InBar = true;
                BarIndex = Bar.Count - 1;
            }
        }

        Changed?.Invoke();
        // Names and pictures come from RecompLauncher's own list; learned apart from the page, then the grid refreshes.
        _library.Catalog?.LearnInBackground(_all);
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

    private void OnPlayerChanged()
    {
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
