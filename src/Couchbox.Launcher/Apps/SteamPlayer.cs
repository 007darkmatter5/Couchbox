using System.Diagnostics;
using System.Runtime.InteropServices;
using Couchbox.Launcher.Network;
using Couchbox.Launcher.Updates;

namespace Couchbox.Launcher.Apps;

public enum SteamOutcome
{
    Started,

    /// <summary>Steam was hidden in the background and its window is back on screen.</summary>
    Shown,

    /// <summary>A game, Plex or Steam's own install, update or removal is running.</summary>
    Busy,

    /// <summary>Steam is not installed, or it could not be started.</summary>
    Unavailable,
}

/// <summary>Hides and shows Steam's window on cage's Xwayland (plain Xlib: XUnmapWindow and XMapWindow), without ending Steam.</summary>
public interface ISteamWindows
{
    /// <summary>Unmaps every viewable top-level window of Steam. The number hidden (0: none found, nothing changed). Never throws.</summary>
    int Hide(string display);

    /// <summary>Maps the windows <see cref="Hide"/> hid and are still there. The number shown. Never throws.</summary>
    int Show(string display);
}

/// <summary>
/// Runs Steam (the Flathub com.valvesoftware.Steam flatpak, Big Picture) as the launcher user, one app at a time, like Plex. While it is in
/// front the launcher ignores every key and pad press. Guide stays Steam's (its side menu); Steam's own Power, Exit Steam ends it; the Home
/// page key, F12 and the held leave buttons make the launcher take Steam away. Then:
/// a download is running (the library's steamapps/appmanifest_*.acf say so) -> Steam's window is unmapped (XUnmapWindow) and Steam keeps
/// running in the background; every 30 seconds the downloads are looked at again and Steam is stopped when they are done (-shutdown, ten
/// seconds, then flatpak kill). No download -> Steam is stopped at once the same way. Choosing the Steam tile while it is hidden maps the window again
/// (XMapWindow) instead of starting a second Steam. A hidden Steam gives the one-app gate back, so Plex and Retro Games can start meanwhile.
/// </summary>
public sealed class SteamPlayer : IDisposable
{
    public const string DidNotOpenText = "Steam didn't open. Try again.";
    public const string OpeningText = "Opening Steam…";
    public const string ClosingText = "Closing Steam…";
    public const string BusyText = "Steam can't open while something else is installing or running. Try again in a little while.";

    public static readonly TimeSpan IgnoreAfter = GamePlayer.IgnoreAfter;
    public static readonly TimeSpan FailedWithin = GamePlayer.FailedWithin;
    public static readonly TimeSpan DefaultDebounce = TimeSpan.FromSeconds(1);

    /// <summary>How often a hidden Steam's downloads are looked at.</summary>
    public static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(30);

    /// <summary>How long "-shutdown" is given before the forced stop.</summary>
    public static readonly TimeSpan ShutdownWait = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan OpeningWindow = TimeSpan.FromSeconds(20);

    /// <summary>How often a Steam that is meant to stay hidden (kept running by choice) is looked at for a window it showed anyway (a sign-in window).</summary>
    public static readonly TimeSpan SentinelPeriod = TimeSpan.FromSeconds(3);

    /// <summary>How long Steam is given to start a game before its window is shown (so a login or an error can be seen).</summary>
    public static readonly TimeSpan GameStartWait = TimeSpan.FromSeconds(90);

    private static readonly TimeSpan KillWait = TimeSpan.FromSeconds(8);

    private readonly IGameRunner _runner;
    private readonly IGameInput _input;
    private readonly ISteamWindows _windows;
    private readonly IFocusRestorer _focus;
    private readonly Func<bool> _signedIn;
    private readonly GamesPaths _games;
    private readonly AppsPaths _apps;
    private readonly RunGate? _gate;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly TimeSpan _keepAlive;
    private readonly TimeSpan _debounce;
    private readonly TimeSpan _pollEvery;
    private readonly TimeSpan _shutdownWait;
    private readonly Func<string, bool> _fileExists;
    private readonly LeaveGameStore? _leave;
    private readonly Func<CancellationToken, Task<bool>>? _appsBusy;
    private readonly Func<IEnumerable<string>> _x11Sockets;
    private readonly Func<string, Task> _kill;
    private readonly Func<SteamDownloadState> _downloads;
    private readonly string _libraryDir;
    private readonly SteamPrefs? _prefs;
    private readonly Func<string, bool> _gameRunning;
    private readonly Func<string, Task> _killGame;
    private readonly TimeSpan _gameTick;
    private readonly TimeSpan _gameStartWait;
    private readonly object _lock = new();
    private string? _game;
    private string? _gameName;
    private bool _gameSeen;
    private int _gameMissing;
    private bool _silent;
    private DateTimeOffset _gameStartedAt;
    private ITimer? _gameWatch;
    private ITimer? _sentinel;
    private readonly TimeSpan _sentinelEvery;
    private IRunningGame? _running;
    private IDisposable? _watch;
    private Timer? _stamp;
    private ITimer? _poll;
    private bool _claimed;
    private bool _hidden;
    private bool _leaving;
    private bool _stopping;
    private bool _exitRequested;
    private bool _closing;
    private string _display = ":0";
    private string _runtime = "/run/user/0";
    private IReadOnlyDictionary<string, string> _environment = new Dictionary<string, string>();
    private DateTimeOffset? _startedAt;
    private DateTimeOffset _ignoreUntil;
    private DateTimeOffset _noTriggerUntil;

    public SteamPlayer(
        IGameRunner runner,
        IGameInput input,
        ISteamWindows windows,
        GamesPaths? games = null,
        AppsPaths? apps = null,
        RunGate? gate = null,
        TimeProvider? time = null,
        Action<string>? log = null,
        TimeSpan? keepAlive = null,
        TimeSpan? debounce = null,
        TimeSpan? pollEvery = null,
        TimeSpan? shutdownWait = null,
        Func<string, bool>? fileExists = null,
        LeaveGameStore? leave = null,
        Func<CancellationToken, Task<bool>>? appsBusy = null,
        Func<IEnumerable<string>>? x11Sockets = null,
        Func<string, Task>? kill = null,
        Func<SteamDownloadState>? downloads = null,
        string? libraryDir = null,
        IFocusRestorer? focus = null,
        Func<bool>? signedIn = null,
        SteamPrefs? prefs = null,
        Func<string, bool>? gameRunning = null,
        Func<string, Task>? killGame = null,
        TimeSpan? gameTick = null,
        TimeSpan? gameStartWait = null,
        TimeSpan? sentinelEvery = null)
    {
        _sentinelEvery = sentinelEvery ?? SentinelPeriod;
        _prefs = prefs;
        _gameRunning = gameRunning ?? SteamGameProcesses.IsRunning;
        _killGame = killGame ?? SteamGameProcesses.KillAsync;
        _gameTick = gameTick ?? TimeSpan.FromSeconds(2);
        _gameStartWait = gameStartWait ?? GameStartWait;
        _focus = focus ?? new NoFocusRestore();
        _signedIn = signedIn ?? (() => SteamApp.IsSignedIn(apps ?? AppsPaths.Default));
        _runner = runner;
        _input = input;
        _windows = windows;
        _games = games ?? GamesPaths.Default;
        _apps = apps ?? AppsPaths.Default;
        _gate = gate;
        _time = time ?? TimeProvider.System;
        _log = log ?? (line => Console.Error.WriteLine(line));
        _keepAlive = keepAlive ?? TimeSpan.FromMinutes(1);
        _debounce = debounce ?? DefaultDebounce;
        _pollEvery = pollEvery ?? PollEvery;
        _shutdownWait = shutdownWait ?? ShutdownWait;
        _fileExists = fileExists ?? File.Exists;
        _leave = leave;
        _appsBusy = appsBusy;
        _x11Sockets = x11Sockets ?? DefaultSockets;
        _kill = kill ?? KillAsync;
        _libraryDir = libraryDir ?? SteamApp.LibraryDir;
        _downloads = downloads ?? (() => SteamDownloads.Read(SteamApp.SteamApps(_libraryDir)));
    }

    public event Action? Changed;

    /// <summary>True while Steam's process is alive (in front, hidden or being stopped).</summary>
    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _running is not null || _claimed;
            }
        }
    }

    /// <summary>Steam is running with its window hidden, finishing a download.</summary>
    public bool IsHidden
    {
        get
        {
            lock (_lock)
            {
                return _hidden && _running is not null;
            }
        }
    }

    /// <summary>Steam is on screen (or starting): the launcher page behind it waits for it to end.</summary>
    public bool IsInFront
    {
        get
        {
            lock (_lock)
            {
                return _claimed;
            }
        }
    }

    public bool Closing
    {
        get
        {
            lock (_lock)
            {
                return _closing;
            }
        }
    }

    public string CardText
    {
        get
        {
            lock (_lock)
            {
                if (_closing || _leaving)
                {
                    return ClosingText;
                }

                var opening = _gameName is { Length: > 0 } name ? "Opening " + name + "…" : OpeningText;
                if (_game is not null && _startedAt is not null && _startedAt != DateTimeOffset.MinValue)
                {
                    // A game's card stays until the game's own window is up (nothing of Steam's is on screen meanwhile).
                    return _gameSeen ? string.Empty : opening;
                }

                // Steam's own window covers the card after a while.
                return _startedAt is { } at && _time.GetUtcNow() - at >= OpeningWindow ? string.Empty : opening;
            }
        }
    }

    public bool DidNotOpen { get; private set; }

    /// <summary>The launcher ignores its keys and pad while Steam is in front and for a moment after. Never while it is hidden.</summary>
    public bool IgnoreInput
    {
        get
        {
            lock (_lock)
            {
                return _claimed || _time.GetUtcNow() < _ignoreUntil;
            }
        }
    }

    /// <summary>The last leave decision (tests await it).</summary>
    public Task LastLeave { get; private set; } = Task.CompletedTask;

    public void ClearNotice() => DidNotOpen = false;

    private static IEnumerable<string> DefaultSockets()
    {
        try
        {
            return Directory.Exists("/tmp/.X11-unix") ? Directory.EnumerateFileSystemEntries("/tmp/.X11-unix").Select(Path.GetFileName).OfType<string>().ToList() : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The game being played or started (a Steam app id), or null.</summary>
    public string? CurrentGame
    {
        get
        {
            lock (_lock)
            {
                return _game;
            }
        }
    }

    /// <summary>
    /// Opens Steam: Big Picture, or (a game tile, <paramref name="gameAppId"/>) Steam without a window asked to run that game. When the game quits the
    /// launcher takes the screen back.
    /// </summary>
    public async Task<SteamOutcome> LaunchAsync(CancellationToken ct = default, string? gameAppId = null, string? gameName = null)
    {
        if (gameAppId is not null && !SteamApp.IsGameId(gameAppId))
        {
            return SteamOutcome.Unavailable;
        }

        var wasHidden = false;
        lock (_lock)
        {
            if (_hidden && _running is not null && !_stopping)
            {
                // Hidden in the background: bring the same Steam back, never a second one.
                if (_claimed || (_gate is not null && !_gate.TryEnter(RunGate.Steam)))
                {
                    return SteamOutcome.Busy;
                }

                _claimed = true;
                _hidden = false;
                wasHidden = true;
                _poll?.Dispose();
                _poll = null;
                _sentinel?.Dispose();
                _sentinel = null;
                _startedAt = gameAppId is null ? DateTimeOffset.MinValue : _time.GetUtcNow();
                _leaving = false;
                _closing = false;
                DidNotOpen = false;
                SetGame(gameAppId, gameName);
            }
            else if (_claimed || _running is not null || (_gate is not null && !_gate.TryEnter(RunGate.Steam)))
            {
                return SteamOutcome.Busy;
            }
            else
            {
                _claimed = true;
                _closing = false;
                _leaving = false;
                _startedAt = _time.GetUtcNow();
                DidNotOpen = false;
                SetGame(gameAppId, gameName);
                goto Fresh;
            }
        }

        // The remap, outside the lock. A game tile leaves Steam's window hidden and only asks it to run the game.
        if (gameAppId is not null)
        {
            _log($"couchbox-steam: game {gameAppId} requested from the Steam that is running in the background");
            AskRunning(SteamApp.RunGameArgs(gameAppId));
        }
        else
        {
            var shown = _windows.Show(_display);
            _log($"couchbox-steam: Steam's window is back on screen ({shown})");
            if (shown == 0 && _silent)
            {
                // A Steam kept running without a window has none to map: it is asked to open Big Picture.
                AskRunning(SteamApp.OpenUiArgs());
            }
        }

        lock (_lock)
        {
            _noTriggerUntil = _time.GetUtcNow() + _debounce;
        }

        BeginFront();
        if (gameAppId is not null)
        {
            BeginGameWatch();
        }

        Changed?.Invoke();
        return SteamOutcome.Shown;

    Fresh:
        try
        {
            if (!InstalledStore.IsInstalled(_apps, SteamApp.Id))
            {
                Release();
                return SteamOutcome.Unavailable;
            }

            if (_appsBusy is not null && await _appsBusy(ct))
            {
                Release();
                return SteamOutcome.Busy;
            }

            _runtime = GameEnvironment.RuntimeDir(_games);
            var display = PlexApp.PickDisplay(Safe(_x11Sockets));
            var home = SteamApp.HomeDir(_apps);
            Directory.CreateDirectory(home);
            SteamApp.PreseedLibrary(_apps, _libraryDir, _log);
            var software = GameEnvironment.IsSoftwareGraphics(_games);
            var environment = new Dictionary<string, string>
            {
                ["HOME"] = home,
                ["XDG_RUNTIME_DIR"] = _runtime,
                ["DISPLAY"] = display,
                ["DBUS_SESSION_BUS_ADDRESS"] = SteamApp.SessionBus(_runtime),
            };
            if (software)
            {
                environment["LIBGL_ALWAYS_SOFTWARE"] = "1";
            }

            var setpriv = _fileExists(GameLaunch.SetprivBinary);
            var (file, args) = GameLaunch.Command(GamePlayer.FlatpakBinary, SteamApp.FlatpakArgs(software, gameAppId), setpriv);
            var started = _time.GetUtcNow();
            var process = _runner.Start(file, args, environment);
            if (process is null)
            {
                Release();
                return SteamOutcome.Unavailable;
            }

            lock (_lock)
            {
                _running = process;
                _exitRequested = false;
                _display = display;
                _environment = environment;
                _noTriggerUntil = DateTimeOffset.MinValue;
                _stopping = false;
            }

            _log(gameAppId is null ? "couchbox-steam: Steam started" : $"couchbox-steam: Steam started without a window to run game {gameAppId} (steam://rungameid/{gameAppId})");
            lock (_lock)
            {
                _silent = gameAppId is not null;
            }

            BeginFront();
            if (gameAppId is not null)
            {
                BeginGameWatch();
            }

            _ = WaitAsync(process, started);
            Changed?.Invoke();
            return SteamOutcome.Started;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-steam: could not start Steam: {e.GetType().Name}");
            Release();
            return SteamOutcome.Unavailable;
        }
        catch (OperationCanceledException)
        {
            Release();
            throw;
        }
    }

    // Steam is in front: watch for the leave keys, and keep the box awake while someone plays.
    private void BeginFront()
    {
        InputActivity.Touch();
        _stamp?.Dispose();
        _stamp = new Timer(_ => InputActivity.Touch(), null, _keepAlive, _keepAlive);
        _watch?.Dispose();
        // Read now, so a change in Settings applies to the next time. Home and F12 only: Guide, Back and Esc stay Steam's.
        _watch = _input.Watch(OnLeaveKey, _leave?.Load() ?? LeaveGameSetting.Default, LeaveKeys.Steam);
    }

    private static IEnumerable<string> Safe(Func<IEnumerable<string>> source)
    {
        try
        {
            return source().ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    // A leave key or the held buttons. Runs on the input thread: it only decides, and works on another.
    private void OnLeaveKey()
    {
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            if (_running is null || !_claimed || _leaving || now < _noTriggerUntil)
            {
                return;
            }

            _noTriggerUntil = now + _debounce;
            _leaving = true;
            _startedAt = DateTimeOffset.MinValue;
        }

        Changed?.Invoke();
        LastLeave = Task.Run(LeaveAsync);
    }

    /// <summary>Takes Steam away from the screen: hidden while a download runs, stopped when nothing downloads.</summary>
    public async Task LeaveAsync()
    {
        try
        {
            var state = _downloads();
            var keep = KeepRunning();
            string? game;
            bool silent;
            lock (_lock)
            {
                game = _game;
                silent = _silent;
                _game = null;
                _gameName = null;
            }

            StopGameWatch();
            if (game is not null && (state.Downloading || keep))
            {
                // Only the game ends; Steam stays (the game's window is gone before Steam's are hidden).
                await SafeKillGameAsync(game);
            }

            // Kept running (the person's choice) or finishing a download: hidden, never stopped here. A Steam started without a window has none to hide.
            if (keep || (state.Downloading && (_windows.Hide(_display) > 0 || silent)))
            {
                if (keep)
                {
                    _ = _windows.Hide(_display);
                }

                lock (_lock)
                {
                    if (_running is null)
                    {
                        return;
                    }

                    _hidden = true;
                    _leaving = false;
                    _claimed = false;
                    _startedAt = null;
                    _ignoreUntil = _time.GetUtcNow() + IgnoreAfter;
                    _gate?.Exit(RunGate.Steam);
                    _poll?.Dispose();
                    _poll = keep ? null : _time.CreateTimer(_ => _ = PollAsync(), null, _pollEvery, _pollEvery);
                    if (keep || silent)
                    {
                        StartSentinelLocked();
                    }
                }

                _watch?.Dispose();
                _watch = null;
                _stamp?.Dispose();
                _stamp = null;
                _log(keep ? "couchbox-steam: Steam is kept running in the background (the person's choice)" : "couchbox-steam: a download is running; Steam keeps going in the background");
                Changed?.Invoke();
                // cage leaves the keyboard on the hidden window; a window shown for a blink gives it back to the launcher (never a click: see IFocusRestorer).
                if (!_focus.Restore())
                {
                    _log("couchbox-steam: could not give the keyboard back to the launcher");
                }

                return;
            }

            _log("couchbox-steam: leaving Steam, nothing is downloading");
            await StopAsync();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-steam: leaving Steam failed ({e.GetType().Name})");
            await StopAsync();
        }
    }

    /// <summary>One look at a hidden Steam's downloads. When they are done Steam is stopped.</summary>
    public async Task PollAsync()
    {
        lock (_lock)
        {
            if (!_hidden || _running is null || _stopping)
            {
                return;
            }
        }

        if (_downloads().Downloading || KeepRunning())
        {
            return;
        }

        _log("couchbox-steam: the download is done; stopping Steam");
        await StopAsync();
    }

    /// <summary>Stops Steam: "-shutdown", up to ten seconds for it to go, then "flatpak kill". Does nothing when it is not running.</summary>
    public async Task StopAsync()
    {
        IRunningGame? process;
        Dictionary<string, string> environment;
        lock (_lock)
        {
            process = _running;
            if (process is null || _stopping)
            {
                return;
            }

            _stopping = true;
            _exitRequested = true;
            environment = new Dictionary<string, string>(_environment);
        }

        _poll?.Dispose();
        _poll = null;
        StopSentinel();
        Changed?.Invoke();
        // A Steam nobody has signed in to ignores "-shutdown" (the 0.6.65 VM test and the S0 spike both saw it keep running), so it is stopped at once.
        // A signed-in Steam is asked first and given ten seconds to save and go.
        if (!SafeSignedIn())
        {
            _log("couchbox-steam: Steam is not signed in; stopping it at once");
            await SweepAsync();
        }
        else
        {
            try
            {
                var setpriv = _fileExists(GameLaunch.SetprivBinary);
                var (file, args) = GameLaunch.Command(GamePlayer.FlatpakBinary, SteamApp.ShutdownArgs(), setpriv);
                var asked = _runner.Start(file, args, environment);
                if (asked is not null)
                {
                    _ = asked.Exited.ContinueWith(_ => { }, TaskScheduler.Default);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _log($"couchbox-steam: could not ask Steam to quit ({e.GetType().Name})");
            }

            var gone = await Task.WhenAny(process.Exited, Task.Delay(_shutdownWait, _time));
            if (gone != process.Exited)
            {
                _log("couchbox-steam: Steam did not quit by itself; stopping it");
                await SweepAsync();
            }
        }

        await Task.WhenAny(process.Exited, Task.Delay(KillWait, _time));
    }

    private bool KeepRunning()
    {
        try
        {
            return _prefs?.KeepRunning ?? false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // Under the lock.
    private void SetGame(string? id, string? name)
    {
        _game = id;
        _gameName = id is null ? null : name;
        _gameSeen = false;
        _gameMissing = 0;
        _gameStartedAt = _time.GetUtcNow();
    }

    private void BeginGameWatch()
    {
        _gameWatch?.Dispose();
        _gameWatch = _time.CreateTimer(_ => _ = GameTickAsync(), null, _gameTick, _gameTick);
    }

    // Under the lock.
    private void StartSentinelLocked()
    {
        _sentinel?.Dispose();
        _sentinel = _time.CreateTimer(_ => SentinelTick(), null, _sentinelEvery, _sentinelEvery);
    }

    private void StopSentinel()
    {
        ITimer? timer;
        lock (_lock)
        {
            timer = _sentinel;
            _sentinel = null;
        }

        timer?.Dispose();
    }

    /// <summary>
    /// One look at a Steam that should be hidden: a window it showed anyway (its sign-in window when the sign-in has lapsed, an update dialog) is hidden
    /// again and the keyboard is given back to the launcher, so the remote never goes dead behind a window nobody can see past.
    /// </summary>
    public void SentinelTick()
    {
        string display;
        lock (_lock)
        {
            if (!_hidden || _running is null || _claimed || _stopping)
            {
                return;
            }

            display = _display;
        }

        var hidden = _windows.Hide(display);
        if (hidden > 0)
        {
            _log($"couchbox-steam: a hidden Steam showed a window ({hidden}); hidden again");
            if (!_focus.Restore())
            {
                _log("couchbox-steam: could not give the keyboard back to the launcher");
            }
        }
    }

    private void StopGameWatch()
    {
        _gameWatch?.Dispose();
        _gameWatch = null;
    }

    private async Task SafeKillGameAsync(string game)
    {
        try
        {
            await _killGame(game).WaitAsync(KillWait);
        }
        catch (Exception e)
        {
            _log($"couchbox-steam: ending game {game} did not finish: {e.GetType().Name}");
        }
    }

    // A second "flatpak run" hands its address or switch to the Steam that is already running. Fire and forget.
    private void AskRunning(string[] flatpakArgs)
    {
        try
        {
            Dictionary<string, string> environment;
            lock (_lock)
            {
                environment = new Dictionary<string, string>(_environment);
            }

            if (environment.Count == 0)
            {
                environment = new Dictionary<string, string>
                {
                    ["HOME"] = SteamApp.HomeDir(_apps),
                    ["XDG_RUNTIME_DIR"] = GameEnvironment.RuntimeDir(_games),
                    ["DBUS_SESSION_BUS_ADDRESS"] = SteamApp.SessionBus(GameEnvironment.RuntimeDir(_games)),
                    ["DISPLAY"] = _display,
                };
            }

            var setpriv = _fileExists(GameLaunch.SetprivBinary);
            var (file, args) = GameLaunch.Command(GamePlayer.FlatpakBinary, flatpakArgs, setpriv);
            var asked = _runner.Start(file, args, environment);
            if (asked is not null)
            {
                _ = asked.Exited.ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-steam: could not pass a request to the running Steam ({e.GetType().Name})");
        }
    }

    /// <summary>One look at the game that was asked for: when it has run and is gone, the screen goes back to Home; when it never starts, Steam's window is shown.</summary>
    public async Task GameTickAsync()
    {
        string? game;
        lock (_lock)
        {
            game = _claimed && !_leaving && !_stopping ? _game : null;
        }

        if (game is null)
        {
            return;
        }

        bool running;
        try
        {
            running = _gameRunning(game);
        }
        catch (Exception)
        {
            running = false;
        }

        bool ended = false, gaveUp = false;
        lock (_lock)
        {
            if (_game != game)
            {
                return;
            }

            if (running)
            {
                _gameSeen = true;
                _gameMissing = 0;
                return;
            }

            if (_gameSeen)
            {
                _gameMissing++;
                ended = _gameMissing >= 2;
            }
            else
            {
                gaveUp = _time.GetUtcNow() - _gameStartedAt >= _gameStartWait;
            }

            if (ended)
            {
                _leaving = true;
                _startedAt = DateTimeOffset.MinValue;
            }
            else if (gaveUp)
            {
                _game = null;
                _gameName = null;
                _startedAt = DateTimeOffset.MinValue;
            }
        }

        if (ended)
        {
            _log($"couchbox-steam: game {game} ended");
            Changed?.Invoke();
            await LeaveAsync();
        }
        else if (gaveUp)
        {
            StopGameWatch();
            var shown = _windows.Show(_display);
            if (shown == 0)
            {
                AskRunning(SteamApp.OpenUiArgs());
            }

            _log($"couchbox-steam: game {game} did not start; Steam's window is shown");
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// "Keep Steam running for faster game launches" (0.6.70): starts Steam without a window and leaves it running hidden. Does nothing when Steam
    /// is already running, not installed, not signed in or something else is installing it. Never throws.
    /// </summary>
    public async Task<bool> StartBackgroundAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_claimed || _running is not null || (_gate is not null && !_gate.TryEnter(RunGate.Steam)))
            {
                return false;
            }

            _claimed = true;
        }

        try
        {
            if (!InstalledStore.IsInstalled(_apps, SteamApp.Id) || !SafeSignedIn() || (_appsBusy is not null && await _appsBusy(ct)))
            {
                return false;
            }

            _runtime = GameEnvironment.RuntimeDir(_games);
            var display = PlexApp.PickDisplay(Safe(_x11Sockets));
            var home = SteamApp.HomeDir(_apps);
            Directory.CreateDirectory(home);
            SteamApp.PreseedLibrary(_apps, _libraryDir, _log);
            var software = GameEnvironment.IsSoftwareGraphics(_games);
            var environment = new Dictionary<string, string>
            {
                ["HOME"] = home,
                ["XDG_RUNTIME_DIR"] = _runtime,
                ["DISPLAY"] = display,
                ["DBUS_SESSION_BUS_ADDRESS"] = SteamApp.SessionBus(_runtime),
            };
            if (software)
            {
                environment["LIBGL_ALWAYS_SOFTWARE"] = "1";
            }

            var setpriv = _fileExists(GameLaunch.SetprivBinary);
            var (file, args) = GameLaunch.Command(GamePlayer.FlatpakBinary, SteamApp.FlatpakArgs(software, background: true), setpriv);
            var started = _time.GetUtcNow();
            var process = _runner.Start(file, args, environment);
            if (process is null)
            {
                return false;
            }

            lock (_lock)
            {
                _running = process;
                _exitRequested = false;
                _display = display;
                _environment = environment;
                _stopping = false;
                _silent = true;
                _hidden = true;
                StartSentinelLocked();
            }

            _log("couchbox-steam: Steam started in the background (kept running by choice)");
            _ = WaitAsync(process, started);
            Changed?.Invoke();
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-steam: could not start Steam in the background: {e.GetType().Name}");
            return false;
        }
        finally
        {
            lock (_lock)
            {
                _claimed = false;
                _gate?.Exit(RunGate.Steam);
            }
        }
    }

    /// <summary>The choice was changed in Steam's settings: on starts Steam hidden, off lets a hidden Steam go (after a download, if one runs).</summary>
    public async Task ApplyKeepRunningAsync(bool on)
    {
        if (on)
        {
            _ = await StartBackgroundAsync();
            return;
        }

        if (!IsHidden)
        {
            return;
        }

        if (_downloads().Downloading)
        {
            lock (_lock)
            {
                _poll ??= _time.CreateTimer(_ => _ = PollAsync(), null, _pollEvery, _pollEvery);
            }

            return;
        }

        await StopAsync();
    }

    private bool SafeSignedIn()
    {
        try
        {
            return _signedIn();
        }
        catch (Exception)
        {
            return true;
        }
    }

    private async Task WaitAsync(IRunningGame process, DateTimeOffset started)
    {
        var code = await process.Exited;
        lock (_lock)
        {
            _closing = true;
        }

        Changed?.Invoke();
        // Whatever Steam left running (its helpers, the sandbox) goes now; a no-op when it is all gone.
        await SweepAsync();
        _watch?.Dispose();
        _watch = null;
        _stamp?.Dispose();
        _stamp = null;
        _poll?.Dispose();
        _poll = null;
        var quick = _time.GetUtcNow() - started < FailedWithin;
        lock (_lock)
        {
            DidNotOpen = quick && code != 0 && !_exitRequested;
            _running = null;
            _exitRequested = false;
            _claimed = false;
            _hidden = false;
            _leaving = false;
            _stopping = false;
            _closing = false;
            _startedAt = null;
            _game = null;
            _gameName = null;
            _silent = false;
            _ignoreUntil = _time.GetUtcNow() + IgnoreAfter;
            _gate?.Exit(RunGate.Steam);
        }

        StopGameWatch();
        StopSentinel();
        _log($"couchbox-steam: Steam ended, exit={code}");
        Changed?.Invoke();
    }

    private async Task SweepAsync()
    {
        try
        {
            await _kill(SteamApp.AppId).WaitAsync(KillWait);
        }
        catch (Exception e)
        {
            _log($"couchbox-steam: flatpak kill did not finish: {e.GetType().Name}");
        }
    }

    private async Task KillAsync(string appId)
    {
        var info = new ProcessStartInfo(GamePlayer.FlatpakBinary)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        info.ArgumentList.Add("kill");
        info.ArgumentList.Add(appId);
        info.Environment["XDG_RUNTIME_DIR"] = GameEnvironment.RuntimeDir(_games);
        try
        {
            using var killer = Process.Start(info);
            if (killer is null)
            {
                return;
            }

            _ = killer.StandardOutput.ReadToEndAsync();
            _ = killer.StandardError.ReadToEndAsync();
            using var limit = new CancellationTokenSource(KillWait);
            await killer.WaitForExitAsync(limit.Token);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or OperationCanceledException or InvalidOperationException)
        {
        }
    }

    private void Release()
    {
        StopGameWatch();
        lock (_lock)
        {
            _claimed = false;
            _startedAt = null;
            _game = null;
            _gameName = null;
            _gate?.Exit(RunGate.Steam);
        }
    }

    public void Dispose()
    {
        bool running;
        lock (_lock)
        {
            running = _running is not null;
        }

        _watch?.Dispose();
        _stamp?.Dispose();
        _poll?.Dispose();
        _gameWatch?.Dispose();
        _sentinel?.Dispose();
        if (running)
        {
            try
            {
                _kill(SteamApp.AppId).Wait(KillWait);
            }
            catch (Exception)
            {
                // Nothing more to do while shutting down.
            }
        }
    }
}

/// <summary>Hides and shows Steam's windows through libX11 (the same library the Plex key injector uses). Never throws.</summary>
public sealed class X11SteamWindows : ISteamWindows
{
    private const string X11 = "libX11.so.6";
    private const int IsViewable = 2;

    private readonly Action<string> _log;
    private readonly object _lock = new();
    private readonly List<nuint> _hidden = [];

    public X11SteamWindows(Action<string>? log = null) => _log = log ?? (_ => { });

    // An Xlib error (a window that is gone) would end the whole process by default; this ignores it.
    private delegate int ErrorHandler(IntPtr display, IntPtr errorEvent);

    private static readonly ErrorHandler Ignore = (_, _) => 0;

    public int Hide(string display) => Work(display, hide: true);

    public int Show(string display) => Work(display, hide: false);

    private int Work(string name, bool hide)
    {
        var dpy = IntPtr.Zero;
        try
        {
            dpy = XOpenDisplay(name);
            if (dpy == IntPtr.Zero)
            {
                _log("couchbox-steam: could not reach the display to hide or show Steam");
                return 0;
            }

            _ = XSetErrorHandler(Marshal.GetFunctionPointerForDelegate(Ignore));
            var count = 0;
            lock (_lock)
            {
                if (hide)
                {
                    // Windows hidden earlier are kept in the list (a later look finds only new ones), so Show brings every one back.
                    foreach (var window in SteamWindows(dpy))
                    {
                        _ = XUnmapWindow(dpy, window);
                        if (!_hidden.Contains(window))
                        {
                            _hidden.Add(window);
                        }

                        count++;
                    }
                }
                else
                {
                    foreach (var window in _hidden)
                    {
                        _ = XMapWindow(dpy, window);
                        count++;
                    }

                    _hidden.Clear();
                }
            }

            _ = XSync(dpy, 0);
            return count;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            _log($"couchbox-steam: the X libraries are not there ({e.GetType().Name})");
            return 0;
        }
        catch (Exception e)
        {
            _log($"couchbox-steam: hiding or showing Steam failed ({e.GetType().Name})");
            return 0;
        }
        finally
        {
            if (dpy != IntPtr.Zero)
            {
                try
                {
                    _ = XCloseDisplay(dpy);
                }
                catch (Exception)
                {
                    // Nothing more to do.
                }
            }
        }
    }

    // Viewable top-level windows that are not override-redirect and whose class says Steam (steamwebhelper/steam, Steam).
    private static List<nuint> SteamWindows(IntPtr dpy)
    {
        var found = new List<nuint>();
        var root = XDefaultRootWindow(dpy);
        if (XQueryTree(dpy, root, out _, out _, out var children, out var count) == 0 || children == IntPtr.Zero)
        {
            return found;
        }

        try
        {
            for (var i = 0; i < count; i++)
            {
                var window = (nuint)Marshal.ReadIntPtr(children, i * IntPtr.Size);
                var attributes = new XWindowAttributes();
                if (XGetWindowAttributes(dpy, window, ref attributes) == 0 || attributes.MapState != IsViewable || attributes.OverrideRedirect != 0)
                {
                    continue;
                }

                var hint = new XClassHint();
                if (XGetClassHint(dpy, window, ref hint) == 0)
                {
                    continue;
                }

                var name = Marshal.PtrToStringUTF8(hint.ResName) ?? string.Empty;
                var cls = Marshal.PtrToStringUTF8(hint.ResClass) ?? string.Empty;
                if (hint.ResName != IntPtr.Zero)
                {
                    _ = XFree(hint.ResName);
                }

                if (hint.ResClass != IntPtr.Zero)
                {
                    _ = XFree(hint.ResClass);
                }

                if (name.Contains("steam", StringComparison.OrdinalIgnoreCase) || cls.Contains("steam", StringComparison.OrdinalIgnoreCase))
                {
                    found.Add(window);
                }
            }
        }
        finally
        {
            _ = XFree(children);
        }

        return found;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XWindowAttributes
    {
        public int X, Y, Width, Height, BorderWidth, Depth;
        public IntPtr Visual;
        public nuint Root;
        public int Class, BitGravity, WinGravity, BackingStore;
        public nuint BackingPlanes, BackingPixel;
        public int SaveUnder;
        public nuint Colormap;
        public int MapInstalled, MapState;
        public nint AllEventMasks, YourEventMask, DoNotPropagateMask;
        public int OverrideRedirect;
        public IntPtr Screen;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XClassHint
    {
        public IntPtr ResName;
        public IntPtr ResClass;
    }

    [DllImport(X11)]
    private static extern IntPtr XOpenDisplay([MarshalAs(UnmanagedType.LPUTF8Str)] string? name);

    [DllImport(X11)]
    private static extern int XCloseDisplay(IntPtr display);

    [DllImport(X11)]
    private static extern nuint XDefaultRootWindow(IntPtr display);

    [DllImport(X11)]
    private static extern int XQueryTree(IntPtr display, nuint window, out nuint root, out nuint parent, out IntPtr children, out uint count);

    [DllImport(X11)]
    private static extern int XGetWindowAttributes(IntPtr display, nuint window, ref XWindowAttributes attributes);

    [DllImport(X11)]
    private static extern int XGetClassHint(IntPtr display, nuint window, ref XClassHint hint);

    [DllImport(X11)]
    private static extern int XUnmapWindow(IntPtr display, nuint window);

    [DllImport(X11)]
    private static extern int XMapWindow(IntPtr display, nuint window);

    [DllImport(X11)]
    private static extern int XSync(IntPtr display, int discard);

    [DllImport(X11)]
    private static extern int XFree(IntPtr data);

    [DllImport(X11)]
    private static extern IntPtr XSetErrorHandler(IntPtr handler);
}

/// <summary>Finds and ends the process of a running Steam game: Steam starts every game as "reaper SteamLaunch AppId=NNN -- ...".</summary>
public static class SteamGameProcesses
{
    /// <summary>The process ids whose command line is Steam's launch of this app id.</summary>
    public static IReadOnlyList<int> Find(string appId, string procRoot = "/proc")
    {
        var found = new List<int>();
        if (!SteamApp.IsGameId(appId))
        {
            return found;
        }

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(procRoot))
            {
                if (!int.TryParse(Path.GetFileName(dir), out var pid))
                {
                    continue;
                }

                try
                {
                    var parts = File.ReadAllText(Path.Combine(dir, "cmdline")).Split('\0');
                    if (parts.Contains("SteamLaunch") && parts.Contains("AppId=" + appId))
                    {
                        found.Add(pid);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // A process that is gone, or not ours.
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return found;
    }

    public static bool IsRunning(string appId) => Find(appId).Count > 0;

    /// <summary>Ends the game (and what it started). Steam itself is not touched.</summary>
    public static async Task KillAsync(string appId)
    {
        foreach (var pid in Find(appId))
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                process.Kill(entireProcessTree: true);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }

        for (var i = 0; i < 25 && IsRunning(appId); i++)
        {
            await Task.Delay(200);
        }
    }
}
