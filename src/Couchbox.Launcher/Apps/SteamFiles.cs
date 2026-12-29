using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Network;

namespace Couchbox.Launcher.Apps;

/// <summary>The Steam app (Flathub com.valvesoftware.Steam, PC only): ids, folders and the command that starts it.</summary>
public static class SteamApp
{
    public const string Id = "steam";
    public const string AppId = "com.valvesoftware.Steam";

    /// <summary>
    /// Where Steam's games live. A folder of the data partition is bind-mounted here at boot (mnt-steam\x2dlibrary.mount): Valve's 64-bit game
    /// container needs a library outside /var, on a mount that allows running programs.
    /// </summary>
    public const string LibraryDir = "/mnt/steam-library";

    public const string LibraryLabel = "Couchbox games";

    /// <summary>A fixed id, so Steam recognises the folder as the same library every time.</summary>
    public const string LibraryContentId = "4242424242";

    /// <summary>Steam's own folder in its HOME (the player's, on the data partition).</summary>
    public static string HomeDir(AppsPaths apps) => apps.PieceDir(Id) + "/home";

    public static string DataRoot(AppsPaths apps) => Path.Combine(HomeDir(apps), ".var", "app", AppId);

    /// <summary>Steam's client folder: logs, config, steamrt64, the default library.</summary>
    public static string SteamRoot(AppsPaths apps) => Path.Combine(DataRoot(apps), ".local", "share", "Steam");

    public static string LibraryFoldersFile(AppsPaths apps) => Path.Combine(SteamRoot(apps), "config", "libraryfolders.vdf");

    public static string LoginUsersFile(AppsPaths apps) => Path.Combine(SteamRoot(apps), "config", "loginusers.vdf");

    public static string SteamApps(string libraryDir) => Path.Combine(libraryDir, "steamapps");

    /// <summary>The address of the launcher user's session bus: the Flathub wrapper looks for "dbus-launch" without it and stops.</summary>
    public static string SessionBus(string runtimeDir) => "unix:path=" + runtimeDir + "/bus";

    /// <summary>
    /// "flatpak run --installation=couchbox [pointer env] [software GL] com.valvesoftware.Steam -gamepadui": Steam's Big Picture, full screen.
    /// Run like Plex: as the launcher user, own HOME, DISPLAY of cage's Xwayland, blank pointer, caps dropped by setpriv (see <see cref="SteamPlayer"/>).
    /// </summary>
    public static string[] FlatpakArgs(bool softwareGraphics, string? gameAppId = null, bool background = false)
    {
        var args = new List<string> { "run", FlatpakCommands.Installation };
        args.AddRange(GameEnvironment.PointerArgs);
        if (softwareGraphics)
        {
            args.Add("--env=LIBGL_ALWAYS_SOFTWARE=1");
        }

        args.Add(AppId);
        if (background)
        {
            // Kept running hidden (0.6.70): no window, no Big Picture.
            args.Add("-silent");
        }
        else if (gameAppId is not null && IsGameId(gameAppId))
        {
            // A game tile (0.6.70): Steam starts without a window and is asked to run the game.
            args.Add("-silent");
            args.Add("steam://rungameid/" + gameAppId);
        }
        else
        {
            args.Add("-gamepadui");
        }

        return [.. args];
    }

    /// <summary>A Steam app id: digits only (it goes into a command line).</summary>
    public static bool IsGameId(string? id) => id is { Length: > 0 and <= 12 } && id.All(char.IsAsciiDigit);

    /// <summary>Asks a Steam that is already running to run a game (a second "flatpak run" hands the address to the first).</summary>
    public static string[] RunGameArgs(string gameAppId) => ["run", FlatpakCommands.Installation, AppId, "steam://rungameid/" + gameAppId];

    /// <summary>Asks a Steam that is already running (hidden, no window) to open Big Picture.</summary>
    public static string[] OpenUiArgs() => ["run", FlatpakCommands.Installation, AppId, "-gamepadui"];

    /// <summary>The same command with another Steam switch ("-shutdown"): asks a running Steam to quit.</summary>
    public static string[] ShutdownArgs() => ["run", FlatpakCommands.Installation, AppId, "-shutdown"];

    /// <summary>True when Steam has been signed in on this box: a login record with a most recent user (Valve's loginusers.vdf).</summary>
    public static bool IsSignedIn(AppsPaths apps)
    {
        try
        {
            var file = LoginUsersFile(apps);
            var info = new FileInfo(file);
            if (!info.Exists || info.Length > 256 * 1024)
            {
                return false;
            }

            return Regex.IsMatch(File.ReadAllText(file), "\"MostRecent\"\\s+\"1\"", RegexOptions.CultureInvariant);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The folder libraryfolder.vdf of the library itself, and the line in Steam's list of libraries. Written before Steam starts.</summary>
    public static void PreseedLibrary(AppsPaths apps, string? libraryDir = null, Action<string>? log = null)
    {
        libraryDir ??= LibraryDir;
        log ??= _ => { };
        try
        {
            var inner = Path.Combine(SteamApps(libraryDir), "libraryfolder.vdf");
            if (!File.Exists(inner))
            {
                Directory.CreateDirectory(SteamApps(libraryDir));
                AtomicFile.Write(inner, LibraryFolderVdf());
            }

            var list = LibraryFoldersFile(apps);
            if (!File.Exists(list))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(list)!);
                AtomicFile.Write(list, LibraryFoldersVdf(apps, libraryDir));
            }
            else if (File.ReadAllText(list) is { Length: < 256 * 1024 } text && !text.Contains($"\"path\"\t\t\"{libraryDir}\"", StringComparison.Ordinal) && !Regex.IsMatch(text, "\"path\"\\s+\"" + Regex.Escape(libraryDir) + "\""))
            {
                AtomicFile.Write(list, AddLibrary(text, libraryDir));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log($"couchbox-steam: could not set up the Steam library folder ({e.GetType().Name})");
        }
    }

    public static string LibraryFolderVdf() =>
        "\"libraryfolder\"\n{\n\t\"contentid\"\t\t\"" + LibraryContentId + "\"\n\t\"label\"\t\t\"" + LibraryLabel + "\"\n}\n";

    /// <summary>A fresh libraryfolders.vdf: Steam's own default library as 0, ours as 1.</summary>
    public static string LibraryFoldersVdf(AppsPaths apps, string libraryDir) =>
        "\"libraryfolders\"\n{\n"
        + "\t\"0\"\n\t{\n\t\t\"path\"\t\t\"" + SteamRoot(apps) + "\"\n\t\t\"label\"\t\t\"\"\n\t\t\"contentid\"\t\t\"0\"\n\t\t\"totalsize\"\t\t\"0\"\n\t\t\"apps\"\n\t\t{\n\t\t}\n\t}\n"
        + LibraryBlock(1, libraryDir)
        + "}\n";

    private static string LibraryBlock(int index, string libraryDir) =>
        "\t\"" + index.ToString(CultureInfo.InvariantCulture) + "\"\n\t{\n\t\t\"path\"\t\t\"" + libraryDir + "\"\n\t\t\"label\"\t\t\"" + LibraryLabel + "\"\n\t\t\"contentid\"\t\t\""
        + LibraryContentId + "\"\n\t\t\"totalsize\"\t\t\"0\"\n\t\t\"apps\"\n\t\t{\n\t\t}\n\t}\n";

    /// <summary>Steam's list without our library: ours is added as the next number, before the closing brace. Anything Steam wrote is kept.</summary>
    public static string AddLibrary(string text, string libraryDir)
    {
        var next = 0;
        foreach (Match m in Regex.Matches(text, "^\\t\"([0-9]{1,3})\"\\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant))
        {
            next = Math.Max(next, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + 1);
        }

        var close = text.LastIndexOf('}');
        if (close < 0)
        {
            return text;
        }

        return text[..close] + LibraryBlock(next, libraryDir) + text[close..];
    }
}

/// <summary>What Steam is downloading right now, from the library's steamapps/appmanifest_*.acf files (the rules proved in the S0 spike).</summary>
public sealed record SteamDownloadInfo(string AppId, string? Name, long Flags, bool Active, bool Validating, bool Paused, bool Queued, long BytesToDownload, long BytesDownloaded)
{
    public static readonly SteamDownloadInfo None = new("", null, 0, false, false, false, false, 0, 0);
}

public sealed record SteamDownloadState(bool Downloading, bool Paused, IReadOnlyList<SteamDownloadInfo> Apps)
{
    public static readonly SteamDownloadState Idle = new(false, false, []);
}

public static partial class SteamDownloads
{
    // StateFlags bits (SteamKit EAppState): 2 UpdateRequired, 256 UpdateRunning, 512 UpdatePaused, 1024 UpdateStarted, 131072 Validating,
    // 262144 AddingFiles, 524288 Preallocating, 1048576 Downloading, 2097152 Staging, 4194304 Committing.
    public const long UpdateRequired = 2;
    public const long UpdatePaused = 512;
    public const long Validating = 131072;

    /// <summary>A transfer, preallocation, staging or commit is in progress. Validating (131072) and a bare "update required" are not downloads.</summary>
    public const long ActiveBits = 256 | 1024 | 262144 | 524288 | 1048576 | 2097152 | 4194304;

    private const int MaxManifestBytes = 64 * 1024;
    private const int MaxManifests = 2000;

    [GeneratedRegex("\"([^\"]+)\"\\s+\"([^\"]*)\"", RegexOptions.CultureInvariant)]
    private static partial Regex Pair();

    /// <summary>The flags of one manifest's text, or null when they are not a number.</summary>
    public static SteamDownloadInfo? ParseManifest(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in Pair().Matches(text))
        {
            values.TryAdd(m.Groups[1].Value, m.Groups[2].Value);
        }

        if (!values.TryGetValue("StateFlags", out var flagText) || !long.TryParse(flagText, NumberStyles.None, CultureInfo.InvariantCulture, out var flags))
        {
            return null;
        }

        var paused = (flags & UpdatePaused) != 0;
        var active = (flags & ActiveBits) != 0 && !paused;
        values.TryGetValue("appid", out var appId);
        values.TryGetValue("name", out var name);
        return new SteamDownloadInfo(
            appId ?? string.Empty,
            name,
            flags,
            active,
            (flags & Validating) != 0,
            paused,
            !active && !paused && (flags & UpdateRequired) != 0,
            Number(values, "BytesToDownload"),
            Number(values, "BytesDownloaded"));
    }

    private static long Number(Dictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var text) && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    /// <summary>Reads every manifest of the library's steamapps folder. A missing folder or an unreadable file means no download. Never throws.</summary>
    public static SteamDownloadState Read(string steamApps)
    {
        try
        {
            if (!Directory.Exists(steamApps))
            {
                return SteamDownloadState.Idle;
            }

            var apps = new List<SteamDownloadInfo>();
            var downloading = false;
            var paused = false;
            foreach (var file in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf").Order(StringComparer.Ordinal).Take(MaxManifests))
            {
                try
                {
                    var info = new FileInfo(file);
                    if (info.Length > MaxManifestBytes)
                    {
                        continue;
                    }

                    if (ParseManifest(File.ReadAllText(file)) is not { } app)
                    {
                        continue;
                    }

                    downloading |= app.Active;
                    paused |= app.Paused;
                    if (app.Active || app.Validating || app.Paused || app.Queued)
                    {
                        apps.Add(app);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // One unreadable manifest says nothing; the others still count.
                }
            }

            return new SteamDownloadState(downloading, paused && !downloading, apps);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return SteamDownloadState.Idle;
        }
    }
}
