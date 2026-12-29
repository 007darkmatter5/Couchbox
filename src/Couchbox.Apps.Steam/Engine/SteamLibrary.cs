using System.Globalization;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Apps;

namespace Couchbox.Apps.Steam;

/// <summary>One fully installed Steam game: its id, name, the library folder it is in and Steam's own cover picture when there is one.</summary>
public sealed record SteamGame(string AppId, string Name, string Library, string? ArtFile);

/// <summary>
/// Reads the installed games from Steam's own files (0.6.70, Steam 1.1): <c>libraryfolders.vdf</c> lists the library folders, each folder's
/// <c>steamapps/appmanifest_*.acf</c> says what is installed (StateFlags with the "fully installed" bit), and Steam's <c>appcache/librarycache</c> holds
/// the cover pictures. Nothing is invented: no cover means a plain titled tile. Never throws.
/// </summary>
public static partial class SteamLibrary
{
    /// <summary>StateFlags bit 4: fully installed (SteamKit EAppState). A game being updated keeps it; a half-downloaded or uninstalled one does not have it.</summary>
    public const long FullyInstalled = 4;

    private const int MaxManifestBytes = 64 * 1024;
    private const int MaxManifests = 2000;
    private const int MaxFolders = 16;
    private const long MaxArtBytes = 4 * 1024 * 1024;

    // Steam's tools and runtimes that sit in the library like games but are not games.
    private static readonly HashSet<string> NotGames = new(StringComparer.Ordinal)
    {
        "228980",   // Steamworks Common Redistributables
        "1070560",  // Steam Linux Runtime 1.0 (scout)
        "1391110",  // Steam Linux Runtime 2.0 (soldier)
        "1628350",  // Steam Linux Runtime 3.0 (sniper)
        "4183110",  // Steam Linux Runtime 4.0
        "1493710",  // Proton Experimental
        "2180100",  // Proton Hotfix
        "1161040",  // Proton BattlEye Runtime
        "1826330",  // Proton EasyAntiCheat Runtime
        "250820",   // SteamVR
        "1007",     // Steam Client / Steamworks SDK redistributable
    };

    private static readonly string[] NotGamePrefixes =
    [
        "Proton ", "Proton-", "Steam Linux Runtime", "Steamworks Common Redistributables", "Steamworks Shared", "Steam Controller Configs", "SteamVR", "Steam Client",
    ];

    private static readonly string[] NotGameParts =
    [
        "Dedicated Server", "Soundtrack", "Original Score", " OST", " SDK", "Authoring Tools", "Redistributable", "Wallpaper Engine Workshop",
    ];

    [GeneratedRegex("\"([^\"]+)\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.CultureInvariant)]
    private static partial Regex Pair();

    /// <summary>True for Proton, the Steam Linux Runtimes, redistributables, soundtracks, tools and dedicated servers. Demos are games.</summary>
    public static bool IsTool(string appId, string name)
    {
        if (NotGames.Contains(appId))
        {
            return true;
        }

        foreach (var prefix in NotGamePrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (var part in NotGameParts)
        {
            if (name.Contains(part, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The library folders: Steam's list (libraryfolders.vdf), plus Couchbox's own library and Steam's default one. Real, absolute, no duplicates.</summary>
    public static IReadOnlyList<string> Libraries(AppsPaths apps, string? libraryDir = null)
    {
        var found = new List<string>();
        void Add(string? path)
        {
            if (path is { Length: > 0 and < 1024 } && Path.IsPathRooted(path) && !path.Split('/', '\\').Contains("..") && !found.Contains(path.TrimEnd('/')) && found.Count < MaxFolders)
            {
                found.Add(path.Length > 1 ? path.TrimEnd('/') : path);
            }
        }

        try
        {
            var list = SteamApp.LibraryFoldersFile(apps);
            var info = new FileInfo(list);
            if (info.Exists && info.Length <= 256 * 1024)
            {
                foreach (Match m in Pair().Matches(File.ReadAllText(list)))
                {
                    if (m.Groups[1].Value == "path")
                    {
                        Add(Unescape(m.Groups[2].Value));
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        Add(libraryDir ?? SteamApp.LibraryDir);
        Add(SteamApp.SteamRoot(apps));
        return found;
    }

    private static string Unescape(string text) => text.Replace("\\\\", "\\", StringComparison.Ordinal);

    /// <summary>Every fully installed game of every library folder, by name. One bad file or folder is skipped.</summary>
    public static IReadOnlyList<SteamGame> Scan(AppsPaths apps, string? libraryDir = null)
    {
        var games = new Dictionary<string, SteamGame>(StringComparer.Ordinal);
        var cache = LibraryCacheDir(apps);
        foreach (var library in Libraries(apps, libraryDir))
        {
            var steamApps = SteamApp.SteamApps(library);
            try
            {
                if (!Directory.Exists(steamApps))
                {
                    continue;
                }

                foreach (var file in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf").Order(StringComparer.Ordinal).Take(MaxManifests))
                {
                    if (ReadGame(file, steamApps, library, cache) is { } game)
                    {
                        games.TryAdd(game.AppId, game);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A folder that is gone (a drive not plugged in) has no games to show.
            }
        }

        return games.Values.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.AppId, StringComparer.Ordinal).ToList();
    }

    private static SteamGame? ReadGame(string file, string steamApps, string library, string cache)
    {
        try
        {
            var info = new FileInfo(file);
            if (info.Length > MaxManifestBytes)
            {
                return null;
            }

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in Pair().Matches(File.ReadAllText(file)))
            {
                values.TryAdd(m.Groups[1].Value, m.Groups[2].Value);
            }

            if (!values.TryGetValue("appid", out var appId) || !SteamApp.IsGameId(appId)
                || !values.TryGetValue("StateFlags", out var flagText) || !long.TryParse(flagText, NumberStyles.None, CultureInfo.InvariantCulture, out var flags)
                || (flags & FullyInstalled) == 0
                || !values.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name) || name.Length > 120
                || Path.GetFileName(file) != "appmanifest_" + appId + ".acf"
                || IsTool(appId, name))
            {
                return null;
            }

            // Steam removes the game's folder before its manifest: a manifest without its folder is an uninstall in progress.
            if (values.TryGetValue("installdir", out var installDir) && installDir is { Length: > 0 } && !installDir.Contains('/') && !installDir.Contains('\\') && installDir != ".."
                && !Directory.Exists(Path.Combine(steamApps, "common", installDir)))
            {
                return null;
            }

            return new SteamGame(appId, Unescape(name).Trim(), library, FindArt(cache, appId));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static string LibraryCacheDir(AppsPaths apps) => Path.Combine(SteamApp.SteamRoot(apps), "appcache", "librarycache");

    private static readonly string[] CoverNames = ["library_600x900.jpg", "library_600x900.png", "library_capsule.jpg", "library_capsule.png"];

    /// <summary>
    /// Steam's own library cover (the 600x900 capsule) from its cache: the newer layout (librarycache/ID/[hash/]library_600x900.jpg) or the older one
    /// (librarycache/ID_library_600x900.jpg). Null when there is none; nothing else is used.
    /// </summary>
    public static string? FindArt(string cache, string appId)
    {
        if (!SteamApp.IsGameId(appId))
        {
            return null;
        }

        try
        {
            var dir = Path.Combine(cache, appId);
            if (Directory.Exists(dir))
            {
                foreach (var name in CoverNames)
                {
                    if (Usable(Path.Combine(dir, name)) is { } direct)
                    {
                        return direct;
                    }
                }

                foreach (var sub in Directory.EnumerateDirectories(dir).Order(StringComparer.Ordinal).Take(8))
                {
                    foreach (var name in CoverNames)
                    {
                        if (Usable(Path.Combine(sub, name)) is { } nested)
                        {
                            return nested;
                        }
                    }
                }
            }

            foreach (var name in CoverNames)
            {
                if (Usable(Path.Combine(cache, appId + "_" + name)) is { } flat)
                {
                    return flat;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    // A real picture file (not a link), not empty and not huge.
    private static string? Usable(string path)
    {
        var info = new FileInfo(path);
        return info.Exists && info.Length is > 0 and <= MaxArtBytes && info.LinkTarget is null ? path : null;
    }
}
