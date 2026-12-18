namespace Couchbox.Launcher.Apps;

/// <summary>
/// Everything the shared game session (<see cref="GamePlayer"/>) knows about one game that is about to start. An engine turns it into a command.
/// The session has already checked the folder answers, taken the one-app-at-a-time gate and found the Wayland socket.
/// </summary>
/// <param name="Environment">The graphics and sound environment every full-screen program gets (<see cref="GameEnvironment.For"/>); an engine may add to it.</param>
/// <param name="LoadingCard">The Loading card files were written for this game (only asked for when the engine says <see cref="IGameEngine.SupportsLoadingCard"/>).</param>
/// <param name="SetprivPresent">setpriv is on this box: a flatpak start is wrapped by <see cref="GameLaunch.Command"/>.</param>
public sealed record GameLaunchRequest(
    GameEntry Game,
    GamesPaths Games,
    AppsPaths Apps,
    string? AudioDevice,
    bool Verbose,
    bool SoftwareGraphics,
    bool LoadingCard,
    PlayerOnePad? PlayerOne,
    IReadOnlyDictionary<string, string> Environment,
    bool SetprivPresent,
    Action<string> Log);

/// <summary>
/// The program that plays one game: what to start, with what arguments and environment. <paramref name="KillFlatpakApp"/> is the flatpak app id
/// that is stopped with <c>flatpak kill</c> if the program does not leave when asked (null for a program that is not a flatpak).
/// </summary>
/// <param name="Watchdog">Optional: watches the started program and says when it never really started or is over, for a program that would otherwise show its own screen (RecompLauncher's library).</param>
public sealed record GameCommand(string File, IReadOnlyList<string> Args, IReadOnlyDictionary<string, string> Environment, string? KillFlatpakApp = null, IGameWatchdog? Watchdog = null);

/// <summary>What a watchdog found out about a program the shared session started.</summary>
public enum WatchResult
{
    /// <summary>Nothing to do: the program runs on, or ended by itself.</summary>
    Fine,

    /// <summary>The game never started: end the program now and tell the person the game did not start.</summary>
    NeverStarted,

    /// <summary>The game is over but the program is still up: end it now, quietly.</summary>
    Over,
}

/// <summary>Runs beside a started program until it ends or the watch has an answer. Never throws.</summary>
public interface IGameWatchdog
{
    Task<WatchResult> RunAsync(IRunningGame process, CancellationToken ct);
}

/// <summary>
/// A way of running games, brought by an app (shared app API 3). Retro Games brings RetroArch; an app can bring another runner (a standalone
/// emulator as a flatpak or a program of its own). The shared session starts the command full screen, hides the launcher, catches Guide, Home
/// and the leave-game combination and ends the program; the engine only writes its configuration and says what to start.
/// </summary>
public interface IGameEngine
{
    string Id { get; }

    /// <summary>True when this engine plays this game (by its system).</summary>
    bool Handles(GameEntry game);

    /// <summary>True when the engine's program is on this box for this game's system: the Games page lists the system only then.</summary>
    bool IsInstalled(GameSystem system);

    /// <summary>True for an engine that can show the Loading card (the RetroArch overlay); others start without it.</summary>
    bool SupportsLoadingCard { get; }

    /// <summary>
    /// Writes whatever the program needs before it starts (settings, controller profiles) and returns the command. Null when it cannot run
    /// right now (its files are not there). Throws <see cref="IOException"/> when its configuration cannot be written: the game does not start.
    /// </summary>
    GameCommand? Prepare(GameLaunchRequest request);
}

/// <summary>Something that lists systems for the Games page (the Retro Games library). Retro Games has no systems when it is not installed.</summary>
public interface IGameSystemSource
{
    /// <summary>The systems the filter chips can show, in order: cartridge systems then Arcade.</summary>
    IReadOnlyList<GameSystem> ChipSystems { get; }
}

/// <summary>Per-system hardware rating rows an app brings (the Systems page): the same rows that were in the image's systems.json.</summary>
public interface ISystemNeedsSource
{
    /// <summary>The rows as JSON: {"systems":{"nes":{...}}}. Merged over the image's file by system id.</summary>
    string? NeedsJson { get; }
}

/// <summary>Web addresses an app serves on the launcher's own page (Retro Games: the box art of the Games page).</summary>
public interface IAppEndpoints
{
    void Map(IEndpointRouteBuilder app);
}

/// <summary>The picture of a game that is already on the box (box art), for the Loading card. Never fetched here.</summary>
public interface IGameLoadingArt
{
    string? LocalArtFile(GameEntry game);
}
