using System.Diagnostics;
using System.Runtime.InteropServices;
using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Network;
using Couchbox.Launcher.Updates;

namespace Couchbox.Launcher.Apps;

/// <summary>One running game process.</summary>
public interface IRunningGame
{
    /// <summary>Completes with the exit code when the game is over, however it ended.</summary>
    Task<int> Exited { get; }

    /// <summary>The last few KB the process wrote to stderr, only when the runner was asked to keep them (the sound test). Never for games.</summary>
    string ErrorText => string.Empty;

    /// <summary>Asks the whole process tree to stop (TERM), waits a moment, then makes sure.</summary>
    Task TerminateAsync();

    /// <summary>
    /// Writes one line (a newline is added) to the process's stdin. True when it was taken; false when this process takes no
    /// commands, its pipe is closed or too full, or it is over. Never throws and never waits on the process.
    /// </summary>
    bool TryWriteLine(string line) => false;
}

public interface IGameRunner
{
    /// <summary>Null if it could not be started.</summary>
    IRunningGame? Start(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> environment);

    /// <summary>
    /// The same, naming the flatpak app that is stopped with <c>flatpak kill</c> if the program does not leave when asked (null: none).
    /// A runner that does not know it ignores it.
    /// </summary>
    IRunningGame? Start(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> environment, string? killFlatpakApp) =>
        Start(file, args, environment);
}

public enum LaunchOutcome
{
    Started,
    Offline,
    Unavailable,
    Busy,

    /// <summary>Tidy-up is moving files in the Games folders: no game starts until it is done.</summary>
    TidyBusy,

    /// <summary>The game's system is switched off in Retro Games, Systems: it never starts.</summary>
    SystemOff,
}

/// <summary>
/// Plays one game at a time. While one runs the launcher ignores every key and pad press (they are the game's),
/// and Guide, Home or F12 ends it (Esc and Back stay inside the app). When it is over, input stays ignored for a moment so the press
/// that ended it is not also a Back.
/// </summary>
public sealed class GamePlayer : IDisposable
{
    public static readonly TimeSpan IgnoreAfter = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan FailedWithin = TimeSpan.FromSeconds(5);

    private readonly IGameRunner _runner;
    private readonly IGameInput _input;
    private readonly GamesPaths _games;
    private readonly AppsPaths _apps;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly TimeSpan _keepAlive;
    private readonly Func<string, bool> _fileExists;
    private readonly LeaveGameStore? _leave;
    private readonly TidyGate? _tidy;
    private readonly Func<bool> _diagnosticsOn;
    private readonly LastPad? _lastPad;
    private readonly SoundPaths _sound;
    private readonly Func<GameEntry, string?>? _art;
    private readonly object _lock = new();
    private readonly RunGate? _gate;
    private IRunningGame? _running;
    private IDisposable? _watch;
    private CancellationTokenSource? _loadingStop;
    private Timer? _stamp;
    private bool _endRequested;
    private bool _neverStarted;
    private CancellationTokenSource? _watchdogStop;
    private DateTimeOffset _ignoreUntil;
    private readonly Func<string, bool>? _systemOn;
    private readonly Func<IReadOnlyList<IGameEngine>> _engines;

    public GamePlayer(
        IGameRunner runner,
        IGameInput input,
        GamesPaths? games = null,
        AppsPaths? apps = null,
        TimeProvider? time = null,
        Action<string>? log = null,
        TimeSpan? keepAlive = null,
        Func<string, bool>? fileExists = null,
        LeaveGameStore? leave = null,
        SoundPaths? sound = null,
        TidyGate? tidy = null,
        Func<bool>? diagnosticsOn = null,
        Func<GameEntry, string?>? art = null,
        LastPad? lastPad = null,
        RunGate? gate = null,
        Func<string, bool>? systemOn = null,
        Func<IReadOnlyList<IGameEngine>>? engines = null)
    {
        _systemOn = systemOn;
        _engines = engines ?? (() => []);
        _lastPad = lastPad;
        _gate = gate;
        _art = art;
        _diagnosticsOn = diagnosticsOn ?? (() => false);
        _tidy = tidy;
        _leave = leave;
        _sound = sound ?? SoundPaths.Default;
        _fileExists = fileExists ?? File.Exists;
        _runner = runner;
        _input = input;
        _games = games ?? GamesPaths.Default;
        _apps = apps ?? AppsPaths.Default;
        _time = time ?? TimeProvider.System;
        _log = log ?? (line => Console.Error.WriteLine(line));
        _keepAlive = keepAlive ?? TimeSpan.FromMinutes(1);
    }

    public event Action? Changed;

    public GameEntry? Current { get; private set; }

    public bool IsPlaying => Current is not null;

    public const string ClosingText = "Closing Retro Games…";

    /// <summary>True from the moment the game's process is over until the launcher is back on the grid (0.6.44): the card says "Closing Retro Games…".</summary>
    public bool Closing { get; private set; }

    /// <summary>The game that was played last. The grid puts the highlight back on it.</summary>
    public string? LastPath { get; private set; }

    /// <summary>True after a game that stopped almost at once. The page says so, then clears it.</summary>
    public bool DidNotStart { get; private set; }

    /// <summary>The launcher ignores its keys and pad while a game runs and for a moment after.</summary>
    public bool IgnoreInput
    {
        get
        {
            lock (_lock)
            {
                return Current is not null || _time.GetUtcNow() < _ignoreUntil;
            }
        }
    }

    public void ClearNotice() => DidNotStart = false;

    /// <summary>
    /// A tidy-up moved games: the last-played highlight follows its game to the new place. Old full path to new, in memory only.
    /// </summary>
    public void Remap(IReadOnlyDictionary<string, string> moves)
    {
        lock (_lock)
        {
            if (LastPath is { } last && moves.TryGetValue(last, out var now))
            {
                LastPath = now;
            }
        }
    }

    public async Task<LaunchOutcome> LaunchAsync(GameEntry game, CancellationToken ct = default)
    {
        // A system that is switched off is invisible and never starts, however the game was reached.
        if (_systemOn is not null && !_systemOn(game.SystemId))
        {
            return LaunchOutcome.SystemOff;
        }

        lock (_lock)
        {
            if (Current is not null)
            {
                return LaunchOutcome.Busy;
            }

            // One app at a time: never while Plex runs.
            if (_gate is not null && !_gate.TryEnter(RunGate.Game))
            {
                return LaunchOutcome.Busy;
            }

            // Claimed now, so two presses in a row can't start two games. Never while tidy-up is moving files.
            if (_tidy is not null ? !_tidy.TryClaimGame(() => Current = game) : false)
            {
                _gate?.Exit(RunGate.Game);
                return LaunchOutcome.TidyBusy;
            }

            if (_tidy is null)
            {
                Current = game;
            }
        }

        DidNotStart = false;
        Closing = false;
        try
        {
            // The folder has to answer before anything starts; a NAS that is off must not freeze the screen.
            if (!await FolderProbe.AnswersAsync(game.Folder, TimeSpan.FromSeconds(3), ct))
            {
                Release();
                return LaunchOutcome.Offline;
            }

            // The engine that plays this game's system: Retro Games brings RetroArch, and an app can bring a runner of its own (shared app API 3).
            var engine = _engines().FirstOrDefault(e => e.Handles(game));
            var runtime = GameEnvironment.RuntimeDir(_games);
            if (engine is null || !File.Exists(Path.Combine(runtime, GameEnvironment.WaylandDisplay)))
            {
                Release();
                return LaunchOutcome.Unavailable;
            }

            // An explicit ALSA device: inside the sandbox "default" is PulseAudio, which this box does not run.
            var audio = AppSound.Device(AppsCore.GamesId, _sound);
            // 0.6.65 (PC image): RetroArch shares the box's dmix with Steam, Plex and the chime instead of taking the card for itself.
            if (engine.Id == SharedSound.RetroArchEngineId)
            {
                audio = SharedSound.ForRetroArch(audio, _sound, _log);
            }

            _log(audio is null ? "couchbox-games: no sound output chosen" : $"couchbox-games: game sound goes to {audio}");
            // The Loading card (a RetroArch overlay): any failure here just means no card, never a failed launch.
            var loading = engine.SupportsLoadingCard && await PrepareLoadingCardAsync(game);
            // 0.6.40: the controller that started the game is player 1 (RetroArch otherwise gives port 1 to whichever pad the kernel lists first).
            var playerOne = _lastPad?.PlayerOne;
            _log(playerOne is null
                ? (_lastPad?.Id is null ? "couchbox-games: no controller pressed yet; RetroArch picks player 1" : "couchbox-games: the last controller could not be identified; RetroArch picks player 1")
                : $"couchbox-games: player 1 is the controller that started the game ({playerOne.Describe})");
            var request = new GameLaunchRequest(
                game, _games, _apps, audio, _diagnosticsOn(), IsSoftwareGraphics(), loading, playerOne,
                GameEnvironment.For(runtime), _fileExists(GameLaunch.SetprivBinary), _log);
            var command = engine.Prepare(request);
            if (command is null)
            {
                CleanUpLoadingCard();
                Release();
                return LaunchOutcome.Unavailable;
            }

            var started = _time.GetUtcNow();
            var process = _runner.Start(command.File, command.Args, command.Environment, command.KillFlatpakApp);
            if (process is null)
            {
                CleanUpLoadingCard();
                Release();
                return LaunchOutcome.Unavailable;
            }

            var watching = loading ? StartLoadingWatch(process) : Task.CompletedTask;
            lock (_lock)
            {
                _running = process;
                _endRequested = false;
                _neverStarted = false;
                LastPath = game.Path;
            }

            if (command.Watchdog is { } watchdog)
            {
                StartWatchdog(watchdog, process);
            }

            _log("couchbox-games: a game started");
            InputActivity.Touch();
            _stamp = new Timer(_ => InputActivity.Touch(), null, _keepAlive, _keepAlive);
            // Read now, so a change in Settings applies to the next game.
            _watch = _input.Watch(() => _ = EndAsync(), _leave?.Load() ?? LeaveGameSetting.Default);
            _ = WaitAsync(process, started, watching);
            Changed?.Invoke();
            return LaunchOutcome.Started;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-games: could not start a game: {e.GetType().Name}");
            CleanUpLoadingCard();
            Release();
            return LaunchOutcome.Unavailable;
        }
    }

    // The engine's watchdog (RecompLauncher): when the game never started, the program is ended at once so its own screen is not left up.
    private void StartWatchdog(IGameWatchdog watchdog, IRunningGame process)
    {
        var stop = new CancellationTokenSource();
        _watchdogStop = stop;
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await watchdog.RunAsync(process, stop.Token);
                if (result == WatchResult.Fine || stop.IsCancellationRequested)
                {
                    return;
                }

                if (result == WatchResult.NeverStarted)
                {
                    _log("couchbox-games: the game never started; ending its program");
                    lock (_lock)
                    {
                        _neverStarted = true;
                    }
                }

                await EndAsync();
            }
            catch (Exception e)
            {
                _log($"couchbox-games: game watch failed ({e.GetType().Name})");
            }
        });
    }

    /// <summary>Ends the game now (also what the Guide button does).</summary>
    public async Task EndAsync()
    {
        IRunningGame? process;
        lock (_lock)
        {
            process = _running;
            if (process is null || _endRequested)
            {
                return;
            }

            _endRequested = true;
        }

        await process.TerminateAsync();
    }

    private async Task<bool> PrepareLoadingCardAsync(GameEntry game)
    {
        try
        {
            string? art = null;
            try
            {
                art = _art?.Invoke(game);
            }
            catch (Exception)
            {
                // No picture: the card is made without one.
            }

            return await LoadingCardFiles.PrepareAsync(_games, _apps, game.Title, art);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // Watches for the first picture and takes the card away; ends with the game. Never throws.
    private Task StartLoadingWatch(IRunningGame process)
    {
        var stop = new CancellationTokenSource();
        _loadingStop = stop;
        _log("couchbox-games: loading card shown");
        var watcher = new LoadingCardWatcher(process, LoadingCardFiles.ShotsDir(_apps), _time, _log);
        return Task.Run(async () =>
        {
            try
            {
                await watcher.RunAsync(stop.Token);
            }
            catch (Exception e)
            {
                _log($"couchbox-games: loading card check failed ({e.GetType().Name})");
            }
            finally
            {
                // The loading phase is over: nothing of the screenshots stays.
                LoadingCardFiles.ClearShots(_apps);
            }
        });
    }

    private void CleanUpLoadingCard()
    {
        LoadingCardFiles.ClearShots(_apps);
        LoadingCardFiles.Clear(_games);
    }

    private async Task WaitAsync(IRunningGame process, DateTimeOffset started, Task watching)
    {
        var code = await process.Exited;
        try
        {
            _watchdogStop?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        Closing = true;
        Changed?.Invoke();
        // The watcher ends with the game; wait for it so it can't touch the files of the next game.
        await watching;
        CleanUpLoadingCard();
        _loadingStop?.Dispose();
        _loadingStop = null;
        _watch?.Dispose();
        _watch = null;
        _stamp?.Dispose();
        _stamp = null;
        var quick = _time.GetUtcNow() - started < FailedWithin;
        lock (_lock)
        {
            DidNotStart = _neverStarted || (quick && code != 0 && !_endRequested);
            _neverStarted = false;
            _running = null;
            _endRequested = false;
            Current = null;
            Closing = false;
            _ignoreUntil = _time.GetUtcNow() + IgnoreAfter;
            _gate?.Exit(RunGate.Game);
        }

        _log($"couchbox-games: the game ended, exit={code}");
        Changed?.Invoke();
    }

    private void Release()
    {
        lock (_lock)
        {
            Current = null;
            _gate?.Exit(RunGate.Game);
        }
    }

    private bool IsSoftwareGraphics() => GameEnvironment.IsSoftwareGraphics(_games);

    public const string FlatpakBinary = "/usr/bin/flatpak";

    public void Dispose()
    {
        _watch?.Dispose();
        _stamp?.Dispose();
        try
        {
            _loadingStop?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}

/// <summary>
/// Starts the game with flatpak, and ends it by stopping every process under it. With <c>stdinCommands</c> the process's stdin
/// stays open for <see cref="IRunningGame.TryWriteLine"/> (RetroArch's stdin commands, for the Loading card); otherwise it is closed
/// at once, as it always was (the sound test).
/// </summary>
public sealed class FlatpakGameRunner(bool keepErrors = false, Action<string>? log = null, bool stdinCommands = false) : IGameRunner
{
    /// <summary>The most stderr kept (the sound test's one-line reason).</summary>
    public const int MaxErrorChars = 4096;

    public IRunningGame? Start(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> environment) =>
        Start(file, args, environment, GameApps.RetroArch);

    public IRunningGame? Start(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> environment, string? killFlatpakApp)
    {
        // Whatever the emulator prints names the game file; it only reaches the journal, filtered and with paths cut,
        // while Diagnostic mode is on. GamePlayer decides once per launch: it adds --verbose only then, and this runner
        // logs only when it sees that argument. Otherwise the output is read and thrown away.
        var logging = log is not null && args.Contains("--verbose");
        var info = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        foreach (var pair in environment)
        {
            info.Environment[pair.Key] = pair.Value;
        }

        try
        {
            var process = Process.Start(info);
            if (process is null)
            {
                return null;
            }

            var errors = new System.Text.StringBuilder();
            var forwarded = 0;
            void Forward(string? line)
            {
                if (!logging || line is null || GameLog.Keep(line) is not { } kept || Interlocked.Increment(ref forwarded) > GameLog.MaxLines)
                {
                    return;
                }

                log!("couchbox-games: retroarch: " + kept);
            }

            process.OutputDataReceived += (_, e) => Forward(e.Data);
            process.ErrorDataReceived += (_, e) =>
            {
                Forward(e.Data);
                if (keepErrors && e.Data is not null)
                {
                    lock (errors)
                    {
                        if (errors.Length < MaxErrorChars)
                        {
                            errors.Append(e.Data).Append('\n');
                        }
                    }
                }
            };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            return new RunningProcess(process, errors, stdinCommands, killFlatpakApp);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private sealed class RunningProcess : IRunningGame
    {
        private readonly Process _process;
        private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly System.Text.StringBuilder _errors;
        private readonly string? _killApp;

        // Lines for the process's stdin. One dedicated thread writes them, so a full or closed pipe can only ever
        // block that thread, never the caller: TryWriteLine only queues (at most MaxQueued lines) and returns.
        private const int MaxQueued = 16;
        private readonly System.Collections.Concurrent.BlockingCollection<string>? _commands;
        private volatile bool _inputBroken;

        public RunningProcess(Process process, System.Text.StringBuilder errors, bool stdinCommands = false, string? killApp = null)
        {
            _killApp = killApp;
            _process = process;
            _errors = errors;
            if (stdinCommands)
            {
                _commands = new System.Collections.Concurrent.BlockingCollection<string>(MaxQueued);
                new Thread(WriteCommands) { IsBackground = true, Name = "couchbox-game-stdin" }.Start();
            }
            else
            {
                process.StandardInput.Close();
            }

            process.EnableRaisingEvents = true;
            process.Exited += (_, _) =>
            {
                _exited.TrySetResult(SafeExitCode());
                CloseInput();
            };
            if (process.HasExited)
            {
                _exited.TrySetResult(SafeExitCode());
                CloseInput();
            }
        }

        public Task<int> Exited => _exited.Task;

        public bool TryWriteLine(string line)
        {
            if (_commands is null || _inputBroken || _exited.Task.IsCompleted)
            {
                return false;
            }

            try
            {
                return _commands.TryAdd(line);
            }
            catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
            {
                return false;
            }
        }

        private void CloseInput()
        {
            try
            {
                _commands?.CompleteAdding();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private void WriteCommands()
        {
            try
            {
                foreach (var line in _commands!.GetConsumingEnumerable())
                {
                    _process.StandardInput.Write(line + "\n");
                    _process.StandardInput.Flush();
                }
            }
            catch (Exception)
            {
                // The pipe is closed (the game is over or does not read): nothing more is accepted.
                _inputBroken = true;
            }
        }

        public string ErrorText
        {
            get
            {
                lock (_errors)
                {
                    return _errors.ToString();
                }
            }
        }

        private int SafeExitCode()
        {
            try
            {
                return _process.ExitCode;
            }
            catch (InvalidOperationException)
            {
                return -1;
            }
        }

        public async Task TerminateAsync()
        {
            // flatpak run, bwrap and the emulator: ask them all to stop.
            var tree = ProcessTree.Descendants(ProcessTree.ReadParents(), _process.Id);
            foreach (var pid in tree)
            {
                kill(pid, 15);
            }

            if (await Task.WhenAny(_exited.Task, Task.Delay(TimeSpan.FromSeconds(3))) == _exited.Task)
            {
                return;
            }

            if (_killApp is not null)
            {
                try
                {
                    using var killer = Process.Start(new ProcessStartInfo(GamePlayer.FlatpakBinary) { ArgumentList = { "kill", _killApp }, UseShellExecute = false });
                    killer?.WaitForExit(3000);
                }
                catch (System.ComponentModel.Win32Exception)
                {
                }
            }

            if (await Task.WhenAny(_exited.Task, Task.Delay(TimeSpan.FromSeconds(1))) == _exited.Task)
            {
                return;
            }

            foreach (var pid in ProcessTree.Descendants(ProcessTree.ReadParents(), _process.Id))
            {
                kill(pid, 9);
            }
        }

        [DllImport("libc", SetLastError = true)]
        private static extern int kill(int pid, int signal);
    }
}

/// <summary>Which emulator log lines may reach the journal, and in what form.</summary>
public static partial class GameLog
{
    /// <summary>At most this many lines per game, so a chatty core cannot flood the journal.</summary>
    public const int MaxLines = 200;

    private static readonly string[] Tags = ["[ALSA]", "[Audio]", "[GL]", "[EGL]", "[Video]", "[Wayland]", "[Vulkan]", "[udev]", "[Autoconf]"];

    /// <summary>The line with paths and quoted names cut out, or null when it should not be logged.</summary>
    public static string? Keep(string line)
    {
        var wanted = line.StartsWith("[WARN]", StringComparison.Ordinal) || line.StartsWith("[ERROR]", StringComparison.Ordinal)
            || Tags.Any(t => line.Contains(t, StringComparison.Ordinal));
        if (!wanted)
        {
            return null;
        }

        var text = Quoted().Replace(line, m => m.Groups["device"].Success ? m.Value : "\"…\"");
        text = PathLike().Replace(text, "…");
        return text.Length > 300 ? text[..300] : text;
    }

    // Quoted values (file names, playlist paths), except ALSA device names, which are what we need to see.
    // The device alternative comes first and is matched whole, so a kept name's closing quote can't pair with the next opening one.
    [System.Text.RegularExpressions.GeneratedRegex("\"(?<device>(?:plug)?hw:[^\"]*|sysdefault:[^\"]*)\"|\"[^\"]*\"")]
    private static partial System.Text.RegularExpressions.Regex Quoted();

    [System.Text.RegularExpressions.GeneratedRegex(@"/[^\s""']+")]
    private static partial System.Text.RegularExpressions.Regex PathLike();
}

/// <summary>The processes under one process, from /proc.</summary>
public static class ProcessTree
{
    /// <summary>The root and everything below it, children before their parents are not guaranteed.</summary>
    public static List<int> Descendants(IReadOnlyDictionary<int, int> parentOf, int root)
    {
        var result = new List<int> { root };
        for (var i = 0; i < result.Count; i++)
        {
            foreach (var (pid, parent) in parentOf)
            {
                if (parent == result[i] && !result.Contains(pid))
                {
                    result.Add(pid);
                }
            }
        }

        return result;
    }

    /// <summary>Process id to parent process id, for everything running.</summary>
    public static Dictionary<int, int> ReadParents(string proc = "/proc")
    {
        var map = new Dictionary<int, int>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(proc))
            {
                if (!int.TryParse(Path.GetFileName(dir), out var pid))
                {
                    continue;
                }

                try
                {
                    var parent = ParentOf(File.ReadAllText(Path.Combine(dir, "stat")));
                    if (parent is { } p)
                    {
                        map[pid] = p;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return map;
    }

    /// <summary>The parent id in one /proc/&lt;pid&gt;/stat line. The command name sits in brackets and may hold spaces.</summary>
    public static int? ParentOf(string stat)
    {
        var close = stat.LastIndexOf(')');
        if (close < 0)
        {
            return null;
        }

        var fields = stat[(close + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return fields.Length > 1 && int.TryParse(fields[1], out var parent) ? parent : null;
    }
}
