using System.Diagnostics;
using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Network;
using Couchbox.Launcher.Updates;

namespace Couchbox.Launcher.Apps;

public enum PlexOutcome
{
    Started,

    /// <summary>A game runs, Plex already runs, or the Store helper is installing, updating or removing Plex.</summary>
    Busy,

    /// <summary>Plex is not installed, or it could not be started.</summary>
    Unavailable,
}

/// <summary>
/// Runs Plex (the Plex HTPC flatpak) as the launcher user, one at a time. While it runs the launcher ignores every key and pad press
/// (they are Plex's). Guide, Home, F12 or the two held leave buttons make Plex show its own "Are you ready to exit Plex?" question
/// (by typing Ctrl+Shift+F12 into it); Back and Esc stay Back inside Plex. When Plex is over, whatever it left behind is swept away
/// with "flatpak kill", and input stays ignored for a moment so the press that ended it is not also a Back.
/// A forced stop is always "flatpak kill", never a signal to the process tree: a plain TERM leaves Plex's web engine running and its
/// last picture frozen on the screen.
/// </summary>
public sealed class PlexPlayer : IDisposable
{
    public const string DidNotOpenText = "Plex didn't open. Try again.";

    /// <summary>The card behind Plex while it starts, and the one that shows when Plex is over and the launcher is tidying up (0.6.44).</summary>
    public const string OpeningText = "Opening Plex…";

    public const string ClosingText = "Closing Plex…";
    public const string BusyText = "Plex can't open while something else is installing or running. Try again in a little while.";

    public static readonly TimeSpan IgnoreAfter = GamePlayer.IgnoreAfter;
    public static readonly TimeSpan FailedWithin = GamePlayer.FailedWithin;

    /// <summary>Further leave presses this soon after one are ignored (one press can arrive from two places, or bounce).</summary>
    public static readonly TimeSpan DefaultDebounce = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan KillWait = TimeSpan.FromSeconds(8);

    private readonly IGameRunner _runner;
    private readonly IGameInput _input;
    private readonly IKeyInjector _injector;
    private readonly GamesPaths _games;
    private readonly AppsPaths _apps;
    private readonly RunGate? _gate;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly TimeSpan _keepAlive;
    private readonly TimeSpan _debounce;
    private readonly Func<string, bool> _fileExists;
    private readonly LeaveGameStore? _leave;
    private readonly SoundPaths _sound;
    private readonly Func<CancellationToken, Task<bool>>? _appsBusy;
    private readonly Func<IEnumerable<string>> _x11Sockets;
    private readonly Func<string, Task> _kill;
    private readonly PlexVaapi? _vaapi;
    private readonly object _lock = new();
    private IRunningGame? _running;
    private IDisposable? _watch;
    private Timer? _stamp;
    private bool _claimed;
    private bool _exitRequested;
    private string _display = ":0";
    private DateTimeOffset _ignoreUntil;
    private DateTimeOffset _noTriggerUntil;

    public PlexPlayer(
        IGameRunner runner,
        IGameInput input,
        IKeyInjector injector,
        GamesPaths? games = null,
        AppsPaths? apps = null,
        RunGate? gate = null,
        TimeProvider? time = null,
        Action<string>? log = null,
        TimeSpan? keepAlive = null,
        TimeSpan? debounce = null,
        Func<string, bool>? fileExists = null,
        LeaveGameStore? leave = null,
        SoundPaths? sound = null,
        Func<CancellationToken, Task<bool>>? appsBusy = null,
        Func<IEnumerable<string>>? x11Sockets = null,
        Func<string, Task>? kill = null,
        PlexVaapi? vaapi = null)
    {
        _vaapi = vaapi;
        _runner = runner;
        _input = input;
        _injector = injector;
        _games = games ?? GamesPaths.Default;
        _apps = apps ?? AppsPaths.Default;
        _gate = gate;
        _time = time ?? TimeProvider.System;
        _log = log ?? (line => Console.Error.WriteLine(line));
        _keepAlive = keepAlive ?? TimeSpan.FromMinutes(1);
        _debounce = debounce ?? DefaultDebounce;
        _fileExists = fileExists ?? File.Exists;
        _leave = leave;
        _sound = sound ?? SoundPaths.Default;
        _appsBusy = appsBusy;
        _x11Sockets = x11Sockets ?? DefaultSockets;
        _kill = kill ?? KillAsync;
    }

    public event Action? Changed;

    /// <summary>True from the moment a launch is accepted until Plex is over and swept away.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _claimed;
            }
        }
    }

    /// <summary>
    /// True from the moment Plex's process is over (Back, Home or Guide, Plex quitting itself, a crash, a stop) until the launcher has swept
    /// up and gone Home. The card behind Plex then says "Closing Plex…", never "Opening Plex…".
    /// </summary>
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

    /// <summary>How long after the start the card may still say "Opening Plex…" (Plex's window covers it long before this).</summary>
    public static readonly TimeSpan OpeningWindow = TimeSpan.FromSeconds(20);

    /// <summary>
    /// The text of the card behind Plex now: "Opening Plex…" while it starts, "Closing Plex…" once its process is over, and nothing in between.
    /// When Plex's window goes away (its own Exit, Plex quitting itself) its process lingers for a second or more; the card must never say
    /// "Opening" then, so after the opening window it is blank until the process ends.
    /// </summary>
    public string CardText
    {
        get
        {
            lock (_lock)
            {
                if (_closing)
                {
                    return ClosingText;
                }

                return _startedAt is { } at && _time.GetUtcNow() - at >= OpeningWindow ? string.Empty : OpeningText;
            }
        }
    }

    private bool _closing;
    private DateTimeOffset? _startedAt;

    /// <summary>True after Plex stopped almost at once (and nobody asked it to leave). The page says so, then clears it.</summary>
    public bool DidNotOpen { get; private set; }

    /// <summary>The last leave-key injection (tests await it).</summary>
    public Task LastInjection { get; private set; } = Task.CompletedTask;

    /// <summary>The launcher ignores its keys and pad while Plex runs and for a moment after.</summary>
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

    public async Task<PlexOutcome> LaunchAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            // Claimed now, so two presses in a row can't start two Plexes, and never while a game runs.
            if (_claimed || (_gate is not null && !_gate.TryEnter(RunGate.Plex)))
            {
                return PlexOutcome.Busy;
            }

            _claimed = true;
            _closing = false;
            _startedAt = _time.GetUtcNow();
            DidNotOpen = false;
        }

        try
        {
            if (!InstalledStore.IsInstalled(_apps, AppsCore.PlexId))
            {
                Release();
                return PlexOutcome.Unavailable;
            }

            if (_appsBusy is not null && await _appsBusy(ct))
            {
                Release();
                return PlexOutcome.Busy;
            }

            var runtime = GameEnvironment.RuntimeDir(_games);
            var display = PlexApp.PickDisplay(Safe(_x11Sockets));
            PlexFiles.Write(_apps, AppSound.Device(AppsCore.PlexId, _sound), _log, _sound);

            var software = GameEnvironment.IsSoftwareGraphics(_games);
            var environment = new Dictionary<string, string>
            {
                ["HOME"] = _apps.PlexHomeDir,
                ["XDG_RUNTIME_DIR"] = runtime,
                ["DISPLAY"] = display,
            };
            if (software)
            {
                environment["LIBGL_ALWAYS_SOFTWARE"] = "1";
            }

            var setpriv = _fileExists(GameLaunch.SetprivBinary);
            // Intel chips the stock driver is too old for (PC images): see PlexVaapi. Anything but a clear "yes" leaves Plex as it was.
            var bundledVaapi = _vaapi is not null && await _vaapi.ChooseAsync(environment, setpriv, ct);
            var (file, args) = GameLaunch.Command(GamePlayer.FlatpakBinary, PlexApp.FlatpakArgs(software, _apps, bundledVaapi), setpriv);
            var started = _time.GetUtcNow();
            var process = _runner.Start(file, args, environment);
            if (process is null)
            {
                Release();
                return PlexOutcome.Unavailable;
            }

            lock (_lock)
            {
                _running = process;
                _exitRequested = false;
                _display = display;
                _noTriggerUntil = DateTimeOffset.MinValue;
            }

            _log("couchbox-plex: Plex started");
            InputActivity.Touch();
            _stamp = new Timer(_ => InputActivity.Touch(), null, _keepAlive, _keepAlive);
            // Read now, so a change in Settings applies to the next start. Guide, Home and F12 only: Back and Esc stay Plex's.
            _watch = _input.Watch(OnLeaveKey, _leave?.Load() ?? LeaveGameSetting.Default, LeaveKeys.Plex);
            _ = WaitAsync(process, started);
            Changed?.Invoke();
            return PlexOutcome.Started;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-plex: could not start Plex: {e.GetType().Name}");
            Release();
            return PlexOutcome.Unavailable;
        }
        catch (OperationCanceledException)
        {
            Release();
            throw;
        }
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

    // A leave key (or the held buttons): Plex shows its own exit question. Runs on the input thread: it only decides, and sends on another.
    private void OnLeaveKey()
    {
        string display;
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            if (_running is null || now < _noTriggerUntil)
            {
                return;
            }

            _noTriggerUntil = now + _debounce;
            _exitRequested = true;
            // Someone is leaving Plex, so its window is up: the card must not say "Opening" any more, even in the first seconds.
            _startedAt = DateTimeOffset.MinValue;
            display = _display;
        }

        // The page shows the card text only when it is told something changed.
        Changed?.Invoke();
        LastInjection = Task.Run(() =>
        {
            try
            {
                if (!_injector.TryChord(display, PlexApp.ExitChord))
                {
                    _log("couchbox-plex: could not ask Plex to show its exit question");
                }
            }
            catch (Exception e)
            {
                _log($"couchbox-plex: could not ask Plex to show its exit question: {e.GetType().Name}");
            }
        });
    }

    /// <summary>Ends Plex now with "flatpak kill" (a sign-out, a removal or an update needs it gone). Does nothing when it is not running.</summary>
    public async Task StopAsync()
    {
        IRunningGame? process;
        lock (_lock)
        {
            process = _running;
            if (process is null)
            {
                return;
            }

            _exitRequested = true;
        }

        await SweepAsync();
        await Task.WhenAny(process.Exited, Task.Delay(KillWait));
    }

    private async Task WaitAsync(IRunningGame process, DateTimeOffset started)
    {
        var code = await process.Exited;
        // The window is gone: say so at once, the clean-up below takes a moment.
        lock (_lock)
        {
            _closing = true;
        }

        Changed?.Invoke();
        // Whatever the exit left running (the web engine, the sandbox) goes now; a no-op when it is all gone.
        await SweepAsync();
        _watch?.Dispose();
        _watch = null;
        _stamp?.Dispose();
        _stamp = null;
        var quick = _time.GetUtcNow() - started < FailedWithin;
        lock (_lock)
        {
            DidNotOpen = quick && code != 0 && !_exitRequested;
            _running = null;
            _exitRequested = false;
            _claimed = false;
            _closing = false;
            _startedAt = null;
            _ignoreUntil = _time.GetUtcNow() + IgnoreAfter;
            _gate?.Exit(RunGate.Plex);
        }

        _log($"couchbox-plex: Plex ended, exit={code}");
        Changed?.Invoke();
    }

    private async Task SweepAsync()
    {
        try
        {
            await _kill(PlexApp.AppId).WaitAsync(KillWait);
        }
        catch (Exception e)
        {
            _log($"couchbox-plex: flatpak kill did not finish: {e.GetType().Name}");
        }
    }

    // "flatpak kill tv.plex.PlexHTPC" as the launcher user. It does not need the sandbox; it finds the instance by the runtime folder.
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
        lock (_lock)
        {
            _claimed = false;
            _gate?.Exit(RunGate.Plex);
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
        if (running)
        {
            // The launcher is closing: Plex goes with it, by "flatpak kill" (never a signal to its processes).
            try
            {
                _kill(PlexApp.AppId).Wait(KillWait);
            }
            catch (Exception)
            {
                // Nothing more to do while shutting down.
            }
        }
    }
}
