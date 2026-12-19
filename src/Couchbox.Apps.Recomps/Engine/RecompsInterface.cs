using System.Text.Json;
using System.Text.Json.Nodes;

namespace Couchbox.Launcher.Apps;

/// <summary>What opening the Recomps tile does (Recomps settings, Interface mode).</summary>
public enum RecompsInterfaceMode
{
    /// <summary>Couchbox's own simplified TV grid (scan folder, box art, search, system filter). The default.</summary>
    Couchbox,

    /// <summary>RecompLauncher's own full-screen Big Picture screen, pointed at the recomps folder.</summary>
    RecompLauncher,
}

/// <summary>
/// The Interface mode, saved in Recomps' own config (interface.json) beside the folder pick. Never in Couchbox's own Settings. A missing or
/// unreadable file means <see cref="RecompsInterfaceMode.Couchbox"/>. It goes away with the app's config when Recomps is removed.
/// </summary>
public sealed class RecompsInterfaceStore(AppsPaths apps)
{
    public const string CouchboxValue = "couchbox";
    public const string RecompLauncherValue = "recomplauncher";

    public string File => Path.Combine(apps.RecompsConfigDir, "interface.json");

    public RecompsInterfaceMode Load()
    {
        try
        {
            var value = (JsonNode.Parse(System.IO.File.ReadAllText(File)) as JsonObject)?["interface"]?.GetValue<string>();
            return value == RecompLauncherValue ? RecompsInterfaceMode.RecompLauncher : RecompsInterfaceMode.Couchbox;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or NotSupportedException)
        {
            return RecompsInterfaceMode.Couchbox;
        }
    }

    /// <summary>Saves through a temp file and a rename. False when it could not be saved.</summary>
    public bool Save(RecompsInterfaceMode mode)
    {
        var temp = File + ".tmp";
        try
        {
            Directory.CreateDirectory(apps.RecompsConfigDir);
            var value = mode == RecompsInterfaceMode.RecompLauncher ? RecompLauncherValue : CouchboxValue;
            System.IO.File.WriteAllText(temp, new JsonObject { ["interface"] = value }.ToJsonString());
            System.IO.File.Move(temp, File, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try
            {
                System.IO.File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            return false;
        }
    }
}

/// <summary>
/// RecompLauncher view: starts RecompLauncher's own Big Picture screen (<c>AppRun --bigpicture</c>, no <c>--play</c>) through the shared game session,
/// so Home, Guide and Esc end it and bring Couchbox back. It has no watchdog on purpose: the watchdog is only for the Couchbox view's <c>--play</c>
/// start, where RecompLauncher's own screen must never show. Here that screen is the point.
/// The library file RecompLauncher reads is pointed at the recomps folder and lists the recomps found there.
/// </summary>
public sealed class RecompsBigPictureEngine(RecompsLibrary library) : IGameEngine
{
    public const string EngineId = "recomps-bigpicture";

    public string Id => EngineId;

    public bool SupportsLoadingCard => false;

    public bool Handles(GameEntry game) => game.Engine == EngineId;

    // Not a system the Games page lists.
    public bool IsInstalled(GameSystem system) => false;

    /// <summary>The one "game" that stands for RecompLauncher's own screen, for the recomps folder at <paramref name="recompsFolder"/>.</summary>
    public static GameEntry EntryFor(string recompsFolder) =>
        new("RecompLauncher", RecompGame.SystemId, "Recomp", recompsFolder, Path.Combine(recompsFolder, "RecompLauncher"), Engine: EngineId);

    public GameCommand? Prepare(GameLaunchRequest request)
    {
        var launcher = RecompsEngine.Program(request.Apps);
        if (launcher is null)
        {
            return null;
        }

        var env = RecompsEngine.ProgramEnvironment(request.Apps, request.Environment, out var data);
        var libraryFolder = Path.Combine(data, RecompsEngine.LibraryDirName);
        RecompsRegistry.RegisterLibrary(libraryFolder, request.Game.Core, (library.Recent?.Games ?? []).Select(g => (g.Id, g.Title, g.Folder, g.ProgramRelative)));
        request.Log("couchbox-games: RecompLauncher is opening its own screen");
        return new GameCommand(launcher, ["--bigpicture"], env, Watchdog: null);
    }
}
