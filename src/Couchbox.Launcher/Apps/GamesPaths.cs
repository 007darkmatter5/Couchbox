namespace Couchbox.Launcher.Apps;

/// <summary>Where the Games folder of this box is. Tests point these at a temp directory.</summary>
public sealed record GamesPaths
{
    /// <summary>The plain folder on the box itself: put game files here.</summary>
    public string LocalGamesDir { get; init; } = "/var/lib/couchbox/games";

    /// <summary>The launcher user's copy of the settings and the control file for the running game (RAM).</summary>
    public string RunDir { get; init; } = "/run/couchbox/games";

    /// <summary>Box art Couchbox saved on the box (when the share can't take it): art/SYSTEM/NAME.png. Never removed with the cores.</summary>
    public string ArtDir { get; init; } = "/var/lib/couchbox/apps/games/art";

    /// <summary>The Games app's own settings. Removed with the app (the saves and art stay).</summary>
    public string ConfigDir { get; init; } = "/var/lib/couchbox/apps/games/config";

    public string RomsFile => Path.Combine(ConfigDir, "roms.json");

    /// <summary>Tidy-up's own settings (style, prefer compressed copies). Removed with the app, like roms.json.</summary>
    public string TidyFile => Path.Combine(ConfigDir, "tidy.json");

    /// <summary>The undo logs (runs/) and the games a person named (identified.json). Kept across updates, like saves and art.</summary>
    public string TidyDir { get; init; } = "/var/lib/couchbox/apps/games/tidy";

    public string RunsDir => Path.Combine(TidyDir, "runs");

    public string IdentifiedFile => Path.Combine(TidyDir, "identified.json");

    /// <summary>How a game is left with the pad alone (hold two buttons); see <see cref="LeaveGameStore"/>.</summary>
    public string LeaveFile => Path.Combine(ConfigDir, "leave-game.json");

    /// <summary>Tiles or list on the Games page; see <see cref="GamesViewStore"/>.</summary>
    public string ViewFile => Path.Combine(ConfigDir, "games-view.json");

    /// <summary>Which controller button each console button reads from (Retro Games, Controls); see <see cref="ControllerMapStore"/>.</summary>
    public string ControllerMapFile => Path.Combine(ConfigDir, "controller-map.json");

    /// <summary>Which systems the person switched on or off by hand (Retro Games, Systems); see <see cref="Couchbox.Launcher.Hardware.SystemSwitchStore"/>.</summary>
    public string SystemsFile => Path.Combine(ConfigDir, "systems.json");

    /// <summary>The Nintendo 64 games that use the Mupen64Plus-Next core (see <see cref="N64GameList"/>): the one in the image, and one in the config folder that adds to it.</summary>
    public string N64ImageGamesFile { get; init; } = "/usr/share/couchbox/n64-games.json";

    public string N64GamesFile => Path.Combine(ConfigDir, "n64-games.json");

    public string ConfigFile =>Path.Combine(RunDir, "retroarch.cfg");

    public string InputDir { get; init; } = "/dev/input";

    /// <summary>The kernel's list of input devices (world-readable): where the Controller map finds the controllers.</summary>
    public string ProcInputDevices { get; init; } = "/proc/bus/input/devices";

    /// <summary>Where the Wayland socket is (/run/user/&lt;uid&gt;). Null means: ask the environment, then the user id.</summary>
    public string? RuntimeDir { get; init; }

    /// <summary>The graphics choice the kiosk wrote at boot ("renderer=software ...").</summary>
    public string GraphicsFile { get; init; } = "/run/couchbox/graphics";

    public static GamesPaths Default { get; } = new();
}
