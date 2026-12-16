using Couchbox.Launcher.Folders;

namespace Couchbox.Launcher.Apps;

public enum LibraryState
{
    /// <summary>At least one game was found.</summary>
    Found,

    /// <summary>No Games folder has been added.</summary>
    NoFolder,

    /// <summary>Games folders exist but none of them answers.</summary>
    Offline,

    /// <summary>A Games folder answers but has no games in it.</summary>
    Empty,

    /// <summary>There is no usable ROMs folder pick and the box can't choose one itself: ask the person.</summary>
    ChooseRomsFolder,

    /// <summary>The ROMs folder that was picked is not there any more.</summary>
    RomsFolderMissing,
}

/// <param name="ArcadeNeedsUpdate">Arcade games are in the folder but the arcade core isn't on this box (Retro Games was installed before arcade): they are not listed.</param>
public sealed record LibraryResult(LibraryState State, List<GameEntry> Games, bool ArcadeNeedsUpdate = false);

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

/// <summary>Finds the games: every network folder set up as a Games folder, plus the local folder.</summary>
public sealed class GameLibrary
{
    private readonly IFolderClient _folders;
    private readonly FolderPaths _folderPaths;
    private readonly GamesPaths _paths;
    private readonly Func<IReadOnlyList<GameSystem>> _systems;
    private readonly ScanLimits _limits;
    private readonly Action<string> _log;
    private readonly Func<GameSystem?> _arcade;
    private readonly AppsPaths? _apps;

    /// <summary>How long one look at a share may take (the probe, the folder list).</summary>
    public TimeSpan LookTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public RomsFolderStore Roms { get; }

    public GameLibrary(IFolderClient folders, FolderPaths folderPaths, GamesPaths paths, Func<IReadOnlyList<GameSystem>> systems, ScanLimits? limits = null, Action<string>? log = null, Func<GameSystem?>? arcade = null, AppsPaths? apps = null)
    {
        _arcade = arcade ?? (() => null);
        _apps = apps;
        Roms = new RomsFolderStore(paths);
        _log = log ?? (line => Console.Error.WriteLine(line));
        _folders = folders;
        _folderPaths = folderPaths;
        _paths = paths;
        _systems = systems;
        _limits = limits ?? new ScanLimits();
    }

    private readonly Lock _recentLock = new();
    private LibraryResult? _recent;
    private DateTimeOffset _recentAt;

    /// <summary>Keeps the last full scan, so a system switched on or off can be shown without looking again.</summary>
    public void Remember(LibraryResult result)
    {
        lock (_recentLock)
        {
            _recent = result;
            _recentAt = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>The last scan if it is newer than <paramref name="maxAge"/>, else null.</summary>
    public LibraryResult? Recent(TimeSpan maxAge)
    {
        lock (_recentLock)
        {
            return _recent is not null && DateTimeOffset.UtcNow - _recentAt <= maxAge ? _recent : null;
        }
    }

    /// <summary>
    /// The systems Games plays, in catalog order (the order of the filter chips). A system whose emulator is not on the box yet (Nintendo 64 right after
    /// an update, until Retro Games has fetched its new emulator files) is not in it: no tile, no chip, no row that can't start.
    /// </summary>
    public IReadOnlyList<GameSystem> Systems => _systems().Where(CoreThere).ToList();

    private bool CoreThere(GameSystem system) =>
        _apps is null || File.Exists(Path.Combine(_apps.CoresDir, system.Core))
        || (system.FallbackCore is { } fallback && File.Exists(Path.Combine(_apps.CoresDir, fallback)));

    /// <summary>The Arcade "system" when the list in use has one; null otherwise (then zips are looked at as they always were).</summary>
    public GameSystem? Arcade => _arcade();

    /// <summary>The systems the filter chips can show: the cartridge systems in catalog order, then Arcade.</summary>
    public IReadOnlyList<GameSystem> ChipSystems => Arcade is { } a ? [.. Systems, a] : Systems;

    /// <summary>True when the arcade core is on this box. Without an install record to look at, it is taken as there.</summary>
    private bool ArcadeCoreThere(GameSystem arcade) => _apps is null || File.Exists(Path.Combine(_apps.CoresDir, arcade.Core));

    /// <summary>
    /// The Games shortcut in Network folders stores "ROMs" as what the folder is used for; "games" is
    /// accepted too, so a folder marked either way is found.
    /// </summary>
    public static bool IsGamesFolder(FolderItem item) =>
        string.Equals(item.UsedFor?.Trim(), "games", StringComparison.OrdinalIgnoreCase)
        || string.Equals(item.UsedFor?.Trim(), "roms", StringComparison.OrdinalIgnoreCase);

    /// <summary>The games of one folder scan; archives left out are only counted in the log (never named).</summary>
    private ArcadeScan? ArcadeScan() => Arcade is { } a ? new ArcadeScan(a) : null;

    private List<GameEntry> Counted(ScanResult scan)
    {
        if (scan.Skipped > 0)
        {
            _log($"couchbox-games: skipped {scan.Skipped} archives (no game inside {scan.SkippedNoGame}, several games inside {scan.SkippedSeveral}, could not read {scan.SkippedUnreadable})");
        }

        return scan.Games;
    }

    public static bool Reachable(FolderItem item) =>
        item.State is not (FolderState.Offline or FolderState.WrongPassword or FolderState.AccessDenied);

    /// <summary>
    /// Scans the ROMs folder inside a Games network folder, and the plain folder on the box. Nothing else in the Games
    /// folder is looked at. With no pick, a single folder named ROMs among the Games folders is picked and saved.
    /// </summary>
    public async Task<LibraryResult> ScanAsync(CancellationToken ct = default)
    {
        var systems = _systems();
        var items = (await _folders.ListAsync(ct) ?? []).Where(IsGamesFolder).ToList();
        var found = new List<GameEntry>();
        var state = LibraryState.Empty;
        var answered = false;

        if (items.Count > 0)
        {
            var pick = Roms.Load();
            var chosen = pick is null ? null : items.FirstOrDefault(i => i.Id == pick.FolderId);
            var unanswered = false;
            if (chosen is null)
            {
                (pick, unanswered) = await AutoPickAsync(items, ct);
                chosen = pick is null ? null : items.First(i => i.Id == pick.FolderId);
            }

            if (pick is null || chosen is null)
            {
                // A folder that is offline or didn't answer: say so rather than asking for a choice that can't be made now.
                state = items.Any(Reachable) && !unanswered ? LibraryState.ChooseRomsFolder : LibraryState.Offline;
            }
            else
            {
                var mount = _folderPaths.MountPoint(chosen.Id);
                if (!Reachable(chosen) || !await FolderProbe.AnswersAsync(mount, LookTimeout, ct))
                {
                    state = LibraryState.Offline;
                }
                else
                {
                    var (done, dir) = await RomsPath.LookAsync(() => ExistingDir(mount, pick.Path), LookTimeout, ct);
                    if (!done)
                    {
                        state = LibraryState.Offline;
                    }
                    else if (dir is null)
                    {
                        state = LibraryState.RomsFolderMissing;
                    }
                    else
                    {
                        answered = true;
                        found.AddRange(Counted(await GameScanner.ScanAsync(dir, systems, _limits, ct, ArcadeScan())));
                    }
                }
            }
        }

        if (Directory.Exists(_paths.LocalGamesDir))
        {
            found.AddRange(Counted(await GameScanner.ScanAsync(_paths.LocalGamesDir, systems, _limits, ct, ArcadeScan())));
        }

        // Arcade games need their core: Retro Games installed before arcade has only the NES and SNES ones.
        var needsUpdate = false;
        if (Arcade is { } arcade && !ArcadeCoreThere(arcade) && found.RemoveAll(g => g.SystemId == arcade.Id) > 0)
        {
            needsUpdate = true;
        }

        if (items.Count == 0)
        {
            return found.Count > 0
                ? new LibraryResult(LibraryState.Found, GameScanner.Sort(found), needsUpdate)
                : new LibraryResult(LibraryState.NoFolder, [], needsUpdate);
        }

        // The choose / missing prompt stays up even when the games on the box itself are shown below it.
        if (state is LibraryState.ChooseRomsFolder or LibraryState.RomsFolderMissing)
        {
            return new LibraryResult(state, GameScanner.Sort(found), needsUpdate);
        }

        if (found.Count > 0)
        {
            return new LibraryResult(LibraryState.Found, GameScanner.Sort(found), needsUpdate);
        }

        return new LibraryResult(answered ? LibraryState.Empty : state, [], needsUpdate);
    }

    private static string? ExistingDir(string mount, string relative)
    {
        var full = RomsPath.Resolve(mount, relative);
        return full is not null && Directory.Exists(full) ? full : null;
    }

    // Exactly one folder named ROMs directly inside the online Games folders: saved and used. Else null.
    // Unanswered is set when an online-looking folder did not answer: then "none" can't be told from "can't look".
    private async Task<(RomsPick? Pick, bool Unanswered)> AutoPickAsync(List<FolderItem> items, CancellationToken ct)
    {
        var candidates = new List<RomsPick>();
        var unanswered = false;
        foreach (var item in items)
        {
            if (!Reachable(item))
            {
                unanswered = true;
                continue;
            }

            var mount = _folderPaths.MountPoint(item.Id);
            if (!await FolderProbe.AnswersAsync(mount, LookTimeout, ct))
            {
                unanswered = true;
                continue;
            }

            var (done, names) = await RomsPath.LookAsync(() => RomsPath.SubfolderNames(mount), LookTimeout, ct);
            if (done && names is not null)
            {
                candidates.AddRange(names
                    .Where(n => string.Equals(n, "ROMs", StringComparison.OrdinalIgnoreCase))
                    .Select(n => new RomsPick(item.Id, n)));
            }
            else
            {
                unanswered = true;
            }
        }

        // A folder that did not answer might hold a second ROMs folder, so nothing is picked until all answer.
        if (candidates.Count != 1 || unanswered || !Roms.Save(candidates[0]))
        {
            return (null, unanswered);
        }

        _log("couchbox-games: ROMs folder chosen automatically");
        return (candidates[0], false);
    }
}
