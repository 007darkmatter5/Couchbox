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
}

public sealed record LibraryResult(LibraryState State, List<GameEntry> Games);

/// <summary>Where the Games folder of this box is. Tests point these at a temp directory.</summary>
public sealed record GamesPaths
{
    /// <summary>The plain folder on the box itself: put game files here.</summary>
    public string LocalGamesDir { get; init; } = "/var/lib/couchbox/games";

    /// <summary>The launcher user's copy of the settings and the control file for the running game (RAM).</summary>
    public string RunDir { get; init; } = "/run/couchbox/games";

    /// <summary>Box art Couchbox saved on the box (when the share can't take it): art/SYSTEM/NAME.png. Never removed with the cores.</summary>
    public string ArtDir { get; init; } = "/var/lib/couchbox/apps/games/art";

    public string ConfigFile => Path.Combine(RunDir, "retroarch.cfg");

    public string InputDir { get; init; } = "/dev/input";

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

    public GameLibrary(IFolderClient folders, FolderPaths folderPaths, GamesPaths paths, Func<IReadOnlyList<GameSystem>> systems, ScanLimits? limits = null, Action<string>? log = null)
    {
        _log = log ?? (line => Console.Error.WriteLine(line));
        _folders = folders;
        _folderPaths = folderPaths;
        _paths = paths;
        _systems = systems;
        _limits = limits ?? new ScanLimits();
    }

    /// <summary>The systems Games plays, in catalog order (the order of the filter chips).</summary>
    public IReadOnlyList<GameSystem> Systems => _systems();

    /// <summary>
    /// The Games shortcut in Network folders stores "ROMs" as what the folder is used for; "games" is
    /// accepted too, so a folder marked either way is found.
    /// </summary>
    public static bool IsGamesFolder(FolderItem item) =>
        string.Equals(item.UsedFor?.Trim(), "games", StringComparison.OrdinalIgnoreCase)
        || string.Equals(item.UsedFor?.Trim(), "roms", StringComparison.OrdinalIgnoreCase);

    /// <summary>The games of one folder scan; archives left out are only counted in the log (never named).</summary>
    private List<GameEntry> Counted(ScanResult scan)
    {
        if (scan.Skipped > 0)
        {
            _log($"couchbox-games: skipped {scan.Skipped} archives (no game inside {scan.SkippedNoGame}, several games inside {scan.SkippedSeveral}, could not read {scan.SkippedUnreadable})");
        }

        return scan.Games;
    }

    public async Task<LibraryResult> ScanAsync(CancellationToken ct = default)
    {
        var systems = _systems();
        var items = (await _folders.ListAsync(ct) ?? []).Where(IsGamesFolder).ToList();
        var found = new List<GameEntry>();
        var online = 0;

        foreach (var item in items)
        {
            if (item.State is FolderState.Offline or FolderState.WrongPassword or FolderState.AccessDenied)
            {
                continue;
            }

            var root = _folderPaths.MountPoint(item.Id);
            if (!await FolderProbe.AnswersAsync(root, TimeSpan.FromSeconds(5), ct))
            {
                continue;
            }

            online++;
            found.AddRange(Counted(await GameScanner.ScanAsync(root, systems, _limits, ct)));
        }

        if (Directory.Exists(_paths.LocalGamesDir))
        {
            found.AddRange(Counted(await GameScanner.ScanAsync(_paths.LocalGamesDir, systems, _limits, ct)));
        }

        if (found.Count > 0)
        {
            return new LibraryResult(LibraryState.Found, GameScanner.Sort(found));
        }

        if (items.Count == 0)
        {
            return new LibraryResult(LibraryState.NoFolder, []);
        }

        return new LibraryResult(online == 0 ? LibraryState.Offline : LibraryState.Empty, []);
    }
}
