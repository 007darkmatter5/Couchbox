using System.Text.Json;
using System.Text.Json.Nodes;
using Couchbox.Launcher.Web;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// Plays a recomp by starting RecompLauncher (the program the Store put on this box) for that one game: <c>AppRun --bigpicture --play ID</c>.
/// RecompLauncher's first-run questions never appear: Couchbox writes the little library file RecompLauncher reads (the recomps folder, the game, and
/// "setup done") into the app's own folder before every start, and turns off RecompLauncher's own update checks, notifications and sharing.
/// The shared game session (Couchbox) hides the launcher, ends the program on Home, Guide or the leave-game buttons and brings Couchbox back.
/// </summary>
public sealed class RecompsEngine(AppsPaths apps) : IGameEngine
{
    public const string EmulatorId = "recomp-launcher";
    public const string LibraryDirName = "com.recomplauncher.app";

    public string Id => RecompGame.EngineId;

    public bool SupportsLoadingCard => false;

    public bool Handles(GameEntry game) => game.Engine == RecompGame.EngineId;

    public bool IsInstalled(GameSystem system) => system.Id == RecompGame.SystemId && Program(apps) is not null;

    /// <summary>RecompLauncher's start script on this box, or null when the Store has not put it there (or it is not a real file).</summary>
    public static string? Program(AppsPaths apps)
    {
        var file = Path.Combine(apps.EmulatorDir(EmulatorId), "AppRun");
        return File.Exists(file) ? file : null;
    }

    /// <summary>The environment RecompLauncher starts with (its own home, data, config and cache folders under the app's data folder; Wayland only). Makes the folders.</summary>
    public static Dictionary<string, string> ProgramEnvironment(AppsPaths apps, IReadOnlyDictionary<string, string> baseEnvironment, out string data)
    {
        var home = Path.Combine(apps.RecompsDataDir, "home");
        data = Path.Combine(apps.RecompsDataDir, "data");
        var config = Path.Combine(apps.RecompsDataDir, "config");
        var cache = Path.Combine(apps.RecompsDataDir, "cache");
        foreach (var dir in new[] { home, data, config, cache })
        {
            Directory.CreateDirectory(dir);
        }

        return new Dictionary<string, string>(baseEnvironment)
        {
            ["HOME"] = home,
            ["XDG_DATA_HOME"] = data,
            ["XDG_CONFIG_HOME"] = config,
            ["XDG_CACHE_HOME"] = cache,
            // Wayland (cage) only: no X server is running.
            ["GDK_BACKEND"] = "wayland",
            ["SDL_VIDEODRIVER"] = "wayland",
        };
    }

    public GameCommand? Prepare(GameLaunchRequest request)
    {
        var launcher = Program(request.Apps);
        if (launcher is null || request.Game.ArtName is not { Length: > 0 } id || !File.Exists(request.Game.Path))
        {
            return null;
        }

        var game = request.Game;
        // The id RecompLauncher knows the game by (the catalog's when matched); the run copy keeps the game's own id so 1.2's copy and saves carry on.
        var libraryId = game.InnerName is { Length: > 0 } li ? li : id;
        var env = ProgramEnvironment(request.Apps, request.Environment, out var data);

        // Where the game's program is, relative to its folder (the folder is carried in Core).
        // A native program on a network folder has no execute bit there: it is run from a copy on this box's disk (see RecompsRunCopy).
        // A refusal (the folder cannot be read, the disk is full) means the game does not start, and RecompLauncher is never started to show its own screen.
        var folder = game.Core;
        var program = game.Path;
        if (RecompsRunCopy.Problem(program) is { } problem)
        {
            request.Log("couchbox-games: a recomp cannot run on this box: " + problem);
            return null;
        }

        if (RecompsRunCopy.NeedsCopy(program))
        {
            var copy = Path.Combine(request.Apps.RecompsDataDir, "run", RecompsWatchdog.FolderName(id));
            program = RecompsRunCopy.Prepare(folder, program, copy);
            folder = copy;
            request.Log("couchbox-games: a recomp runs from a copy on this box (its folder has no execute bit)");
        }

        var relative = Path.GetRelativePath(folder, program).Replace(Path.DirectorySeparatorChar, '/');
        var libraryFolder = Path.Combine(data, LibraryDirName);
        RecompsRegistry.Register(libraryFolder, libraryId, game.Title, folder, relative, replaces: id, source: game.Core);
        var marker = RecompsWatchdog.MarkerFor(libraryFolder, libraryId);
        try
        {
            // A marker left by an earlier start must not make this one look started.
            File.Delete(marker);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        request.Log("couchbox-games: a recomp is starting");
        return new GameCommand(launcher, ["--bigpicture", "--play", libraryId], env, Watchdog: new RecompsWatchdog(marker));
    }
}

/// <summary>
/// The library file RecompLauncher reads (<c>library.json</c> in its data folder), kept by Couchbox for the one game about to start. Everything else
/// in the file (play time, settings the program wrote itself) is kept. Only keys Couchbox needs are set. Written through a temp file and a rename.
/// </summary>
public static class RecompsRegistry
{
    public const string Tag = "couchbox";

    /// <summary>One recomp for the library file: the id RecompLauncher knows it by, where it is run from (the staged copy on this box, or the share), and where it lies on the recomps folder.</summary>
    public readonly record struct Registration(string Id, string Name, string Folder, string ProgramRelative, string? Replaces = null, string? Source = null);

    /// <summary>
    /// Couchbox view: registers the one game about to start under <paramref name="id"/>. <paramref name="replaces"/> is the id an earlier Recomps
    /// (1.2: <c>own-...</c>) registered it under; that old Couchbox-tagged entry is dropped and its play time and settings move to the new one.
    /// <paramref name="source"/> is the game's own folder on the recomps folder. Other Couchbox games in the file are never touched; an entry that
    /// points into the recomps folder at a program with no execute bit (RecompLauncher could not start it) is dropped, whoever added it.
    /// </summary>
    public static void Register(string dataFolder, string id, string name, string gameFolder, string programRelative, string? replaces = null, string? source = null) =>
        Write(dataFolder, [new Registration(id, name, gameFolder, programRelative, replaces, source)], Directory.GetParent(gameFolder)?.FullName ?? gameFolder,
            source is null ? null : Directory.GetParent(source)?.FullName, pruneStale: false);

    /// <summary>
    /// RecompLauncher view: the library file points at <paramref name="libraryDir"/> and lists every recomp found in <paramref name="recompsFolder"/> (each
    /// where it runs from). Entries Couchbox registered earlier (tag "couchbox") that are no longer in the list (1.2's <c>own-...</c> ids, a recomp taken
    /// off the share) are removed, and so is every entry, whoever added it, that points into the recomps folder and is not in the list (RecompLauncher
    /// would start it straight off the share: Permission denied). Entries pointing anywhere else, added in RecompLauncher itself, are never removed.
    /// </summary>
    public static void RegisterLibrary(string dataFolder, string recompsFolder, string libraryDir, IEnumerable<Registration> games) =>
        Write(dataFolder, games, libraryDir, recompsFolder, pruneStale: true);

    /// <summary>Which folder RecompLauncher is told is the library: this box's staged copies when any game runs from one, else the recomps folder itself.</summary>
    public static string LibraryDirFor(string recompsFolder, string runFolder, IEnumerable<Registration> games) =>
        games.Any(g => Inside(runFolder, g.Folder)) ? runFolder : recompsFolder;

    private static void Write(string dataFolder, IEnumerable<Registration> games, string libraryDir, string? shareRoot, bool pruneStale)
    {
        Directory.CreateDirectory(dataFolder);
        var file = Path.Combine(dataFolder, "library.json");
        var root = ReadObject(file);
        var installed = root["installed"] as JsonObject ?? [];
        var list = games.ToList();
        var current = list.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var g in list)
        {
            var entry = installed[g.Id] as JsonObject;
            if (entry is null)
            {
                // Same game, new id: its play time and settings go with it. The entry RecompLauncher's own user made for the share's folder comes first
                // (that is where their settings are), then the one an earlier Couchbox registered (1.2's own-... id). The longest play time of them all is kept.
                var olds = installed.Select(kv => kv.Value as JsonObject)
                    .Where(o => o is not null && o["id"]?.ToString() != g.Id && ((g.Source is not null && SamePath(o["path"], g.Source)) || (g.Replaces is { Length: > 0 } && o["id"]?.ToString() == g.Replaces && (IsOurs(o) || PointsInto(o, shareRoot)))))
                    .Select(o => o!)
                    .OrderBy(o => IsOurs(o) ? 1 : 0)
                    .ToList();
                entry = olds.Count == 0 ? [] : (JsonObject)olds[0].DeepClone();
                var played = olds.Select(o => o["played_secs"] is JsonValue v && v.TryGetValue<long>(out var n) ? n : 0).DefaultIfEmpty(0).Max();
                if (olds.Count > 0 && played > 0)
                {
                    entry["played_secs"] = played;
                }
            }

            entry["id"] = g.Id;
            entry["name"] = g.Name;
            entry["tag"] = Tag;
            entry["path"] = g.Folder;
            entry["exe"] = g.ProgramRelative;
            installed[g.Id] = entry;
        }

        foreach (var key in installed.Select(kv => kv.Key).Where(k => !current.Contains(k)).ToList())
        {
            if (installed[key] is not JsonObject o)
            {
                continue;
            }

            var replaced = list.Any(g => g.Replaces == key);
            var onShare = PointsInto(o, shareRoot) && (pruneStale || !CanRun(o));
            if ((replaced && IsOurs(o)) || (pruneStale && IsOurs(o)) || onShare)
            {
                installed.Remove(key);
            }
        }

        root["installed"] = installed;
        var settings = root["settings"] as JsonObject ?? [];
        settings["library_dir"] = libraryDir;
        // Dead simple: no first-run questions, no update checks or notices, nothing shared, no account.
        settings["setup_done"] = true;
        settings["asked_location"] = true;
        settings["data_asked"] = true;
        settings["share_usage"] = false;
        settings["check_updates"] = false;
        settings["notify"] = false;
        settings["notify_owned"] = false;
        settings["discord"] = false;
        root["settings"] = settings;
        var temp = file + ".tmp";
        File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
        File.Move(temp, file, overwrite: true);
    }

    private static bool IsOurs(JsonObject entry) => entry["tag"] is JsonValue t && t.TryGetValue<string>(out var s) && s == Tag;

    private static string? PathOf(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    private static bool SamePath(JsonNode? a, string b) => PathOf(a) is { } p && Path.TrimEndingDirectorySeparator(p) == Path.TrimEndingDirectorySeparator(b);

    /// <summary>The path is the folder or lies inside it (whole folder names only).</summary>
    public static bool Inside(string folder, string path)
    {
        var f = Path.TrimEndingDirectorySeparator(folder);
        return path == f || path.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static bool PointsInto(JsonObject entry, string? shareRoot) => shareRoot is { Length: > 0 } && PathOf(entry["path"]) is { } p && Inside(shareRoot, p);

    /// <summary>The entry's program is there and has an execute bit.</summary>
    private static bool CanRun(JsonObject entry)
    {
        try
        {
            var file = Path.Combine(PathOf(entry["path"]) ?? "/nonexistent", PathOf(entry["exe"]) ?? "/nonexistent");
            return File.Exists(file) && File.GetUnixFileMode(file).HasFlag(UnixFileMode.UserExecute);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static JsonObject ReadObject(string file)
    {
        try
        {
            return File.Exists(file) && JsonNode.Parse(File.ReadAllText(file)) is JsonObject o ? o : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }
}

/// <summary>GET /recomps-art/KEY: a picture by the opaque key the page was given. The request never names a path; an unknown key is a 404.</summary>
public sealed class RecompsArtEndpoints : IAppEndpoints
{
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);

    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/recomps-art/{key}", (HttpContext ctx, RecompsCatalog catalog, string key) => ServeAsync(ctx, catalog, key, ReadTimeout));

    public static async Task ServeAsync(HttpContext ctx, RecompsCatalog catalog, string key, TimeSpan timeout)
    {
        if (!catalog.TryGet(key, out var file))
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var read = Task.Run(() =>
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length > RecompsCatalog.MaxArtBytes)
                {
                    return null;
                }

                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                return bytes;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        });
        var done = await Task.WhenAny(read, Task.Delay(timeout, ctx.RequestAborted));
        if (done != read)
        {
            ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        var data = await read;
        if (data is null || RecompsCatalog.ContentTypeOf(data) is not { } type)
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        ctx.Response.StatusCode = StatusCodes.Status200OK;
        ctx.Response.ContentType = type;
        ctx.Response.ContentLength = data.Length;
        ctx.Response.Headers.CacheControl = "private, max-age=3600";
        await ctx.Response.Body.WriteAsync(data, ctx.RequestAborted);
    }
}
