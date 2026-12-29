using Microsoft.AspNetCore.Builder;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;

namespace Couchbox.Apps.Steam;

/// <summary>
/// The Home tiles of Steam's games (0.6.70, Steam 1.1): one tile per fully installed game, at the end of Home, with Steam's own cover. The list is
/// refreshed at start, every 20 seconds, when a library folder's manifests change and when Steam exits, and a game that is installed or
/// uninstalled shows up or goes by itself. A game the person removed from Home stays hidden (in Steam's prefs) until it is shown again in Steam's settings.
/// </summary>
public sealed class SteamGameTiles : IHomeTileProvider, IDisposable
{
    public const string TilePrefix = "steam-game-";
    public static readonly TimeSpan DefaultEvery = TimeSpan.FromSeconds(20);

    private readonly AppsPaths _apps;
    private readonly SteamPrefs _prefs;
    private readonly string? _libraryDir;
    private readonly object _lock = new();
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Timer? _timer;
    private readonly Timer _debounce;
    private readonly SteamPlayer? _player;
    private IReadOnlyList<SteamGame>? _games;
    private string _signature = string.Empty;
    private bool _wasRunning;

    public SteamGameTiles(AppsPaths apps, SteamPrefs prefs, SteamPlayer? player = null, string? libraryDir = null, TimeSpan? every = null, bool watch = true)
    {
        _apps = apps;
        _prefs = prefs;
        _player = player;
        _libraryDir = libraryDir;
        _debounce = new Timer(_ => RefreshNow(), null, Timeout.Infinite, Timeout.Infinite);
        if (every is { } period)
        {
            _timer = new Timer(_ => RefreshNow(), null, period, period);
        }

        if (watch)
        {
            Watch();
        }

        if (player is not null)
        {
            _wasRunning = player.IsRunning;
            player.Changed += OnPlayerChanged;
        }
    }

    public event Action? Changed;

    /// <summary>The tile pressed last (for the screen that follows, and the highlight when it is over).</summary>
    public string? LastTileId { get; private set; }

    public static string TileId(string appId) => TilePrefix + appId;

    public static string? AppIdOf(string? tileId) =>
        tileId is not null && tileId.StartsWith(TilePrefix, StringComparison.Ordinal) && SteamApp.IsGameId(tileId[TilePrefix.Length..]) ? tileId[TilePrefix.Length..] : null;

    /// <summary>Every installed game, hidden ones included (Steam's settings lists them all).</summary>
    public IReadOnlyList<SteamGame> AllGames()
    {
        lock (_lock)
        {
            _games ??= SteamLibrary.Scan(_apps, _libraryDir);
            _signature = Signature(_games);
            return _games;
        }
    }

    public bool IsShown(string appId) => !_prefs.IsHidden(appId);

    // The games in the order they were first seen (a new game goes last); the first batch is alphabetical. Saved, so it survives restarts.
    // A game that is gone is forgotten, so one installed again lands at the end too.
    private IReadOnlyList<SteamGame> InSeenOrder(IReadOnlyList<SteamGame> games)
    {
        var saved = _prefs.GameOrder;
        var byId = games.ToDictionary(g => g.AppId, StringComparer.Ordinal);
        var ordered = saved.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
        ordered.AddRange(games.Where(g => !saved.Contains(g.AppId)));
        var ids = ordered.Select(g => g.AppId).ToList();
        if (!ids.SequenceEqual(saved))
        {
            _prefs.SetGameOrder(ids);
        }

        return ordered;
    }

    public IReadOnlyList<AppHomeTile> Tiles() =>
        InSeenOrder(AllGames()).Where(g => !_prefs.IsHidden(g.AppId))
            .Select(g => new AppHomeTile(TileId(g.AppId), g.Name, SteamApp.Id, g.ArtFile is null ? null : "/steam/art/" + g.AppId + "?v=" + Stamp(g.ArtFile), Removable: true))
            .ToList();

    private static long Stamp(string file)
    {
        try
        {
            return File.GetLastWriteTimeUtc(file).Ticks;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private string Signature(IReadOnlyList<SteamGame> games) =>
        string.Join("|", games.Select(g => g.AppId + ":" + g.Name + ":" + (g.ArtFile is null ? "" : Stamp(g.ArtFile).ToString()))) + "#" + string.Join(",", _prefs.HiddenGames.Order(StringComparer.Ordinal));

    /// <summary>Looks at the libraries again. Raises <see cref="Changed"/> only when the tiles are different.</summary>
    public void RefreshNow()
    {
        bool changed;
        lock (_lock)
        {
            var games = SteamLibrary.Scan(_apps, _libraryDir);
            var signature = Signature(games);
            changed = signature != _signature;
            _games = games;
            _signature = signature;
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private DateTime _openedAt;

    public void Opened(string tileId)
    {
        LastTileId = tileId;
        _openedAt = DateTime.UtcNow;
    }

    /// <summary>Takes the game's tile off Home. The game stays installed.</summary>
    public void Remove(string tileId)
    {
        if (AppIdOf(tileId) is { } appId)
        {
            _prefs.SetHidden(appId, true);
            RefreshNow();
        }
    }

    /// <summary>Shows or hides a game's tile (Steam's settings: "Show on Home").</summary>
    public void SetShown(string appId, bool shown)
    {
        if (SteamApp.IsGameId(appId))
        {
            _prefs.SetHidden(appId, !shown);
            RefreshNow();
        }
    }

    /// <summary>The game of the last pressed tile, when that is a game tile (and it is still installed).</summary>
    public SteamGame? PressedGame()
    {
        // A press that nobody took within ten seconds (a reloaded page) is forgotten, so the Steam tile never starts an old game.
        var id = DateTime.UtcNow - _openedAt < TimeSpan.FromSeconds(10) ? AppIdOf(LastTileId) : null;
        return id is null ? null : AllGames().FirstOrDefault(g => g.AppId == id);
    }

    /// <summary>The pressed game is taken once: a later visit to Steam's page is the Steam tile again.</summary>
    public SteamGame? TakePressedGame()
    {
        var game = PressedGame();
        _pressedTile = LastTileId;
        LastTileId = null;
        return game;
    }

    private string? _pressedTile;

    /// <summary>The tile to highlight when Steam is over (the one that was taken last).</summary>
    public string? TileToHighlight => _pressedTile;

    private void OnPlayerChanged()
    {
        var running = _player!.IsRunning;
        if (_wasRunning && !running)
        {
            // Steam exited: games may have been installed, updated or removed in it.
            _ = Task.Run(RefreshNow);
        }

        _wasRunning = running;
    }

    private void Watch()
    {
        foreach (var library in SteamLibrary.Libraries(_apps, _libraryDir))
        {
            var dir = SteamApp.SteamApps(library);
            try
            {
                if (!Directory.Exists(dir))
                {
                    continue;
                }

                var watcher = new FileSystemWatcher(dir, "appmanifest_*.acf")
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    EnableRaisingEvents = true,
                };
                FileSystemEventHandler handler = (_, _) => _debounce.Change(TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
                watcher.Created += handler;
                watcher.Deleted += handler;
                watcher.Changed += handler;
                watcher.Renamed += (_, _) => _debounce.Change(TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
                _watchers.Add(watcher);
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                // No watching here: the timer still looks.
            }
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _debounce.Dispose();
        foreach (var watcher in _watchers)
        {
            watcher.Dispose();
        }

        if (_player is not null)
        {
            _player.Changed -= OnPlayerChanged;
        }
    }
}

/// <summary>Serves Steam's own cover picture of an installed game to Home: /steam/art/{appid}. Only a real picture inside Steam's librarycache.</summary>
public sealed class SteamArtEndpoint(AppsPaths apps) : IAppEndpoints
{
    public void Map(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder app) =>
        app.MapGet("/steam/art/{appId}", (string appId) =>
        {
            var file = SteamApp.IsGameId(appId) ? SteamLibrary.FindArt(SteamLibrary.LibraryCacheDir(apps), appId) : null;
            if (file is null)
            {
                return Microsoft.AspNetCore.Http.Results.NotFound();
            }

            var type = file.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
            return Microsoft.AspNetCore.Http.Results.File(file, type);
        });
}
