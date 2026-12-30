using System.Security.Cryptography;
using System.Text.Json;
using Couchbox.Launcher.Apps;

namespace Couchbox.Apps.Emberhold;

/// <summary>
/// Starts Emberhold for the shared game session: <c>Emberhold.x86_64 --fullscreen</c> on cage's Wayland socket (Godot's Wayland driver, OpenGL "gl_compatibility").
/// A piece is unpacked without any execute bit, so the first start (and the first after an update) copies the program from the piece to
/// <c>APPS/emberhold/run/</c> and makes the copy executable, the same way Recomps runs a program from a network folder. The copy is checked
/// against the checksum in the piece's app.json and made again if it differs. Saves and settings go to <c>APPS/emberhold/data/</c>
/// (HOME and the XDG folders point there). That folder lasts through updates and reboots, and goes with the app on a Store Remove, as the
/// Store's own question says ("Its saved settings on this box are deleted too").
/// </summary>
public sealed class EmberholdEngine(AppsPaths apps, string? pieceFolder) : IGameEngine
{
    public const string EngineId = "emberhold";
    public const string BinaryName = "Emberhold.x86_64";
    public const string MarkerName = BinaryName + ".sha256";
    public const string FullscreenArg = "--fullscreen";
    public const string SystemId = "emberhold";

    public string Id => EngineId;

    public bool SupportsLoadingCard => false;

    public bool Handles(GameEntry game) => game.Engine == EngineId;

    // Not a Retro Games system: the Games page never lists it.
    public bool IsInstalled(GameSystem system) => false;

    /// <summary>The folder of the piece this code was loaded from (where Emberhold.x86_64 lies), or null when it cannot be told.</summary>
    public static string? PieceFolder() => Path.GetDirectoryName(typeof(EmberholdEngine).Assembly.Location) is { Length: > 0 } dir ? dir : null;

    /// <summary>The app's own folder, which the Store makes when the app is installed and the launcher user can write.</summary>
    public static string AppDir(AppsPaths apps) => apps.PieceDir(EmberholdApp.AppId);

    /// <summary>Where the executable copy is made. Goes with the app on Remove.</summary>
    public static string RunDir(AppsPaths apps) => Path.Combine(AppDir(apps), "run");

    /// <summary>Everything Emberhold writes (saves, settings, caches). Not the "keep" folder: Remove deletes it, as the Store's question promises.</summary>
    public static string DataRoot(AppsPaths apps) => Path.Combine(AppDir(apps), "data");

    /// <summary>XDG_DATA_HOME: where Godot puts the game's saves.</summary>
    public static string DataDir(AppsPaths apps) => Path.Combine(DataRoot(apps), "share");

    /// <summary>The one "game" that stands for Emberhold. Its folder (the app's own) is there as soon as the app is installed.</summary>
    public static GameEntry Entry(AppsPaths apps) =>
        new("Emberhold", SystemId, "Emberhold", AppDir(apps), Path.Combine(AppDir(apps), BinaryName), Engine: EngineId);

    /// <summary>The environment Emberhold starts with: its own home, data, config and cache folders under data/ (made here); Wayland only.</summary>
    public static Dictionary<string, string> ProgramEnvironment(AppsPaths apps, IReadOnlyDictionary<string, string> baseEnvironment, bool softwareGraphics)
    {
        var root = DataRoot(apps);
        var home = Path.Combine(root, "home");
        var data = DataDir(apps);
        var config = Path.Combine(root, "config");
        var cache = Path.Combine(root, "cache");
        foreach (var dir in new[] { home, data, config, cache })
        {
            Directory.CreateDirectory(dir);
        }

        var env = new Dictionary<string, string>(baseEnvironment)
        {
            ["HOME"] = home,
            ["XDG_DATA_HOME"] = data,
            ["XDG_CONFIG_HOME"] = config,
            ["XDG_CACHE_HOME"] = cache,
            // Wayland (cage) only: no X server is wanted for a Godot game.
            ["SDL_VIDEODRIVER"] = "wayland",
            ["XCURSOR_THEME"] = "couchbox-blank",
        };
        if (softwareGraphics)
        {
            env["LIBGL_ALWAYS_SOFTWARE"] = "1";
        }

        return env;
    }

    /// <summary>The checksum the piece's app.json lists for the program, or null.</summary>
    public static string? ListedSha256(string pieceFolder)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(pieceFolder, "app.json")));
            foreach (var file in doc.RootElement.GetProperty("files").EnumerateArray())
            {
                if (file.GetProperty("name").GetString() == BinaryName && file.GetProperty("sha256").GetString() is { Length: 64 } sha)
                {
                    return sha.ToLowerInvariant();
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
        }

        return null;
    }

    /// <summary>Why this file cannot run on this box (null when it looks fine): missing, or not a 64-bit x86 Linux program.</summary>
    public static string? Problem(string program)
    {
        try
        {
            using var stream = new FileStream(program, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var head = new byte[20];
            if (stream.Read(head) < 20 || head[0] != 0x7F || head[1] != (byte)'E' || head[2] != (byte)'L' || head[3] != (byte)'F')
            {
                return "not a Linux program";
            }

            // 64-bit (2), little-endian (1), machine x86-64 (62)
            return head[4] == 2 && head[5] == 1 && BitConverter.ToUInt16(head, 18) == 62 ? null : "not a 64-bit program for this PC";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "the program is missing";
        }
    }

    /// <summary>
    /// Makes sure an executable copy of the piece's program is in the run folder and returns its path. Copies through a temp file and a rename,
    /// so a power cut never leaves half a program that looks done. Throws <see cref="IOException"/> when it cannot (disk full, folder not writable).
    /// </summary>
    public static string PrepareCopy(AppsPaths apps, string pieceFolder)
    {
        var source = Path.Combine(pieceFolder, BinaryName);
        var listed = ListedSha256(pieceFolder) ?? throw new IOException("the piece does not list the program");
        var runDir = RunDir(apps);
        Directory.CreateDirectory(runDir);
        var target = Path.Combine(runDir, BinaryName);
        var marker = Path.Combine(runDir, MarkerName);
        var executable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        if (File.Exists(target) && File.Exists(marker) && File.ReadAllText(marker).Trim() == listed
            && new FileInfo(target).Length == new FileInfo(source).Length)
        {
            if ((File.GetUnixFileMode(target) & UnixFileMode.UserExecute) == 0)
            {
                File.SetUnixFileMode(target, executable);
            }

            return target;
        }

        var temp = target + ".part";
        File.Copy(source, temp, overwrite: true);
        using (var stream = File.OpenRead(temp))
        {
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(stream)), listed, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(temp);
                throw new IOException("the program does not match its checksum");
            }
        }

        File.SetUnixFileMode(temp, executable);
        File.Move(temp, target, overwrite: true);
        File.WriteAllText(marker, listed + "\n");
        return target;
    }

    public GameCommand? Prepare(GameLaunchRequest request)
    {
        if (pieceFolder is null || !File.Exists(Path.Combine(pieceFolder, BinaryName)))
        {
            request.Log("couchbox-games: emberhold: the program is not in the app piece");
            return null;
        }

        if (Problem(Path.Combine(pieceFolder, BinaryName)) is { } problem)
        {
            request.Log("couchbox-games: emberhold cannot run on this box: " + problem);
            return null;
        }

        string program;
        try
        {
            program = PrepareCopy(request.Apps, pieceFolder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            request.Log("couchbox-games: emberhold could not be made ready: " + e.Message);
            return null;
        }

        var env = ProgramEnvironment(request.Apps, request.Environment, request.SoftwareGraphics);
        request.Log("couchbox-games: emberhold is starting");
        // Through a small start script that turns the session's TERM (Home, Power menu, leave-game combination) into the game's own
        // "Save & Quit". Without bash or a place to write it the game starts directly, as before.
        if (File.Exists(EmberholdQuit.Shell))
        {
            try
            {
                var script = EmberholdQuit.Write(RunDir(request.Apps));
                return new GameCommand(EmberholdQuit.Shell, [script, program, FullscreenArg], env);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                request.Log("couchbox-games: emberhold: no save-on-Home start script (" + e.Message + "); starting the game directly");
            }
        }

        return new GameCommand(program, [FullscreenArg], env);
    }
}
