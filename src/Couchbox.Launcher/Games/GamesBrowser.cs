using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Games;

/// <summary>
/// The Games grid: search, system chips, recent, favorites, and one detail page.
/// Y marks a favorite. Play asks the host to start RetroArch.
/// </summary>
public sealed class GamesBrowser
{
    public const int Columns = 5;

    private static readonly string[] KeyRows = ["qwertyuiop", "asdfghjkl", "zxcvbnm"];

    private IReadOnlyList<GameTile> _games = [];
    private string _query = "";
    private string _system = "all";
    private bool _keyboard;
    private int _keyIndex;
    private string? _detailId;
    private string _focus = "search";
    private string _returnFocus = "search";
    private string? _shelf;
    private bool _offline;

    public string Query => _query;

    public string SystemId => _system;

    public bool KeyboardOpen => _keyboard;

    public bool ShowingDetail => _detailId is not null;

    public string FocusId => _keyboard
        ? KeyTargets()[Math.Clamp(_keyIndex, 0, KeyTargets().Count - 1)].Id
        : ShowingDetail ? _detailFocus : _focus;

    public string? Notice { get; private set; }

    private string _detailFocus = "play";

    public string ShelfLine => _shelf ?? (_games.Count == 0 ? "No games yet" : "shelf online");

    public bool Offline => _offline;

    public void SetShelf(string line)
    {
        _shelf = line;
        _offline = line.Contains("offline", StringComparison.OrdinalIgnoreCase);
    }

    public GameTile? Detail => _games.FirstOrDefault(game => game.Id == _detailId);

    public void Focus(string id)
    {
        if (_keyboard)
        {
            var keys = KeyTargets();
            for (var i = 0; i < keys.Count; i++)
            {
                if (keys[i].Id == id)
                {
                    _keyIndex = i;
                    return;
                }
            }
        }

        _focus = id;
    }

    public void Load(IReadOnlyList<GameTile> games)
    {
        _games = games;
        if (_system != "all" && Systems().All(system => system.Id != _system))
        {
            _system = "all";
        }

        if (_detailId is not null && Detail is null)
        {
            _detailId = null;
        }

        if (!_keyboard && !ShowingDetail && Targets().All(target => target.Id != _focus))
        {
            _focus = "search";
        }
    }

    public IReadOnlyList<GameSystemChip> Systems()
    {
        return _games
            .GroupBy(game => game.SystemId, StringComparer.OrdinalIgnoreCase)
            .Select(group => new GameSystemChip(group.Key, group.First().SystemName))
            .OrderBy(chip => chip.Id.Equals("unsorted", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(chip => chip.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<GameTile> Recent() =>
        Visible(_games)
            .Where(game => !string.IsNullOrEmpty(game.LastPlayed))
            .OrderByDescending(game => game.LastPlayed, StringComparer.Ordinal)
            .Take(8)
            .ToList();

    public IReadOnlyList<GameTile> Favorites() =>
        Visible(_games).Where(game => game.Favorite).OrderBy(game => game.Title, StringComparer.OrdinalIgnoreCase).ToList();

    public IReadOnlyList<GameTile> Grid() =>
        Visible(_games).OrderBy(game => game.Title, StringComparer.OrdinalIgnoreCase).ToList();

    public IReadOnlyList<FocusTarget> Targets()
    {
        if (_keyboard)
        {
            return KeyTargets();
        }

        if (ShowingDetail)
        {
            if (Detail is not { Playable: true })
            {
                return [];
            }

            var detail = new List<FocusTarget> { new("play", "Play", 0, 0) };
            if (Detail.CanResume)
            {
                detail.Add(new FocusTarget("fresh", "Start from the beginning", 1, 0));
            }

            return detail;
        }

        var list = new List<FocusTarget>();
        var column = 0;
        if (_offline)
        {
            list.Add(new FocusTarget("shelf-retry", "Try again", 0, column++));
        }

        list.Add(new FocusTarget("search", "Search", 0, column++));
        list.Add(new FocusTarget("sys:all", "All", 0, column++));
        foreach (var system in Systems())
        {
            list.Add(new FocusTarget("sys:" + system.Id, system.Name, 0, column++));
        }

        var row = 1;
        void AddRow(string prefix, IReadOnlyList<GameTile> tiles)
        {
            if (tiles.Count == 0)
            {
                return;
            }

            for (var i = 0; i < tiles.Count; i++)
            {
                list.Add(new FocusTarget($"{prefix}:{tiles[i].Id}", tiles[i].Title, row, i));
            }

            row++;
        }

        AddRow("recent", Recent());
        AddRow("fav", Favorites());
        var grid = Grid();
        for (var i = 0; i < grid.Count; i++)
        {
            list.Add(new FocusTarget("game:" + grid[i].Id, grid[i].Title, row + (i / Columns), i % Columns));
        }

        return list;
    }

    public void Apply(NavCommand command)
    {
        if (_keyboard)
        {
            ApplyKey(command);
            return;
        }

        if (command is NavCommand.Left or NavCommand.Right or NavCommand.Up or NavCommand.Down)
        {
            var targets = Targets();
            if (targets.Count == 0)
            {
                return;
            }

            var index = IndexOf(targets, FocusId);
            var next = targets[LauncherNavigation.Move(targets, index, command)].Id;
            if (ShowingDetail)
            {
                _detailFocus = next;
            }
            else
            {
                _focus = next;
            }

            return;
        }

        if (command == NavCommand.Favorite)
        {
            var game = CurrentGame();
            if (game is not null)
            {
                Toggle(game.Id);
            }

            return;
        }

        if (command != NavCommand.Select)
        {
            return;
        }

        var id = FocusId;
        if (id == "shelf-retry")
        {
            _retry = true;
            return;
        }

        if (id == "search")
        {
            _keyboard = true;
            _keyIndex = 0;
            return;
        }

        if (id.StartsWith("sys:", StringComparison.Ordinal))
        {
            _system = id["sys:".Length..];
            _focus = id;
            return;
        }

        if (id == "play")
        {
            var playing = Detail;
            if (playing is { Playable: true })
            {
                _play = (playing.Id, playing.CanResume);
            }

            return;
        }

        if (id == "fresh")
        {
            if (Detail is { Playable: true } playing)
            {
                _play = (playing.Id, false);
            }

            return;
        }

        var selected = GameFromFocus(id);
        if (selected is not null)
        {
            _returnFocus = id;
            _detailId = selected.Id;
            _detailFocus = selected.Playable ? "play" : "blocked";
            Notice = null;
        }
    }

    public void ShowNotice(string? text) => Notice = text;

    public bool TakeRetry()
    {
        var retry = _retry;
        _retry = false;
        return retry;
    }

    private bool _retry;

    public (string Id, bool Resume)? TakePlay()
    {
        var play = _play;
        _play = null;
        return play;
    }

    private (string Id, bool Resume)? _play;

    /// <summary>True when Back stayed inside Games (keyboard or detail).</summary>
    public bool HandleBack()
    {
        if (_keyboard)
        {
            if (_query.Length > 0)
            {
                _query = _query[..^1];
            }
            else
            {
                _keyboard = false;
            }

            return true;
        }

        if (_detailId is not null)
        {
            _detailId = null;
            _focus = Targets().Any(target => target.Id == _returnFocus) ? _returnFocus : "search";
            return true;
        }

        return false;
    }

    public void CloseTransient()
    {
        _keyboard = false;
        _detailId = null;
    }

    public (string Id, bool Favorite)? TakeFavoriteChange()
    {
        var change = _favoriteChange;
        _favoriteChange = null;
        return change;
    }

    private (string Id, bool Favorite)? _favoriteChange;

    private void Toggle(string id)
    {
        _games = _games.Select(game => game.Id == id ? game with { Favorite = !game.Favorite } : game).ToList();
        var game = _games.First(item => item.Id == id);
        _favoriteChange = (id, game.Favorite);
    }

    private void ApplyKey(NavCommand command)
    {
        var keys = KeyTargets();
        if (command is NavCommand.Left or NavCommand.Right or NavCommand.Up or NavCommand.Down)
        {
            _keyIndex = LauncherNavigation.Move(keys, Math.Clamp(_keyIndex, 0, keys.Count - 1), command);
            return;
        }

        if (command != NavCommand.Select)
        {
            return;
        }

        var id = keys[Math.Clamp(_keyIndex, 0, keys.Count - 1)].Id["key:".Length..];
        if (id == "done")
        {
            _keyboard = false;
            _focus = "search";
            return;
        }

        if (id == "delete")
        {
            if (_query.Length > 0)
            {
                _query = _query[..^1];
            }

            return;
        }

        if (id == "space")
        {
            if (_query.Length > 0 && !_query.EndsWith(' ') && _query.Length < 24)
            {
                _query += " ";
            }

            return;
        }

        if (_query.Length < 24)
        {
            _query += id;
        }
    }

    private List<FocusTarget> KeyTargets()
    {
        var list = new List<FocusTarget>();
        for (var row = 0; row < KeyRows.Length; row++)
        {
            var letters = KeyRows[row];
            for (var column = 0; column < letters.Length; column++)
            {
                var letter = letters[column].ToString();
                list.Add(new FocusTarget("key:" + letter, letter, row, column));
            }
        }

        list.Add(new FocusTarget("key:space", "space", 3, 0));
        list.Add(new FocusTarget("key:delete", "delete", 3, 1));
        list.Add(new FocusTarget("key:done", "done", 3, 2));
        return list;
    }

    private IEnumerable<GameTile> Visible(IReadOnlyList<GameTile> games)
    {
        foreach (var game in games)
        {
            if (_system != "all" && !game.SystemId.Equals(_system, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (_query.Length > 0 && !game.Title.Contains(_query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            yield return game;
        }
    }

    private GameTile? CurrentGame() => ShowingDetail ? Detail : GameFromFocus(FocusId);

    private GameTile? GameFromFocus(string id)
    {
        var split = id.IndexOf(':');
        if (split < 0)
        {
            return null;
        }

        var prefix = id[..split];
        if (prefix is not ("game" or "recent" or "fav"))
        {
            return null;
        }

        var gameId = id[(split + 1)..];
        return _games.FirstOrDefault(game => game.Id == gameId);
    }

    private static int IndexOf(IReadOnlyList<FocusTarget> targets, string id)
    {
        for (var i = 0; i < targets.Count; i++)
        {
            if (targets[i].Id == id)
            {
                return i;
            }
        }

        return 0;
    }
}

public sealed record GameSystemChip(string Id, string Name);
