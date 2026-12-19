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
        RecompsRegistry.Register(libraryFolder, id, game.Title, folder, relative);
        var marker = RecompsWatchdog.MarkerFor(libraryFolder, id);
        try
        {
            // A marker left by an earlier start must not make this one look started.
            File.Delete(marker);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        request.Log("couchbox-games: a recomp is starting");
        return new GameCommand(launcher, ["--bigpicture", "--play", id], env, Watchdog: new RecompsWatchdog(marker));
    }
}

/// <summary>
/// The library file RecompLauncher reads (<c>library.json</c> in its data folder), kept by Couchbox for the one game about to start. Everything else
/// in the file (play time, settings the program wrote itself) is kept. Only keys Couchbox needs are set. Written through a temp file and a rename.
/// </summary>
public static class RecompsRegistry
{
    public const string Tag = "couchbox";

    public static void Register(string dataFolder, string id, string name, string gameFolder, string programRelative) =>
        Write(dataFolder, [(id, name, gameFolder, programRelative)], Directory.GetParent(gameFolder)?.FullName ?? gameFolder);

    /// <summary>RecompLauncher view: the library file points at the recomps folder and lists every recomp found there (each where it is).</summary>
    public static void RegisterLibrary(string dataFolder, string recompsFolder, IEnumerable<(string Id, string Name, string Folder, string ProgramRelative)> games) =>
        Write(dataFolder, games, recompsFolder);

    private static void Write(string dataFolder, IEnumerable<(string Id, string Name, string Folder, string ProgramRelative)> games, string libraryDir)
    {
        Directory.CreateDirectory(dataFolder);
        var file = Path.Combine(dataFolder, "library.json");
        var root = ReadObject(file);
        var installed = root["installed"] as JsonObject ?? [];
        foreach (var (id, name, gameFolder, programRelative) in games)
        {
            var entry = installed[id] as JsonObject ?? [];
            entry["id"] = id;
            entry["name"] = name;
            entry["tag"] = Tag;
            entry["path"] = gameFolder;
            entry["exe"] = programRelative;
            installed[id] = entry;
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
