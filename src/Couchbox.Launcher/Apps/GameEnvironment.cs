using System.Runtime.InteropServices;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// Where the launcher's Wayland session lives and the environment flatpak is started with. One place, so a game and the
/// sound test (which must behave exactly like a game) can never drift apart.
/// </summary>
public static class GameEnvironment
{
    public const string WaylandDisplay = "wayland-0";

    /// <summary>
    /// 0.6.44: an app in a flatpak sandbox draws no system pointer. The image has the pointer theme couchbox-blank (every pointer one transparent
    /// pixel); flatpak shows the host's icon folder inside the sandbox at /run/host/share/icons, and the two variables point the app's
    /// pointer lookup (Xcursor, Qt, SDL) at it. A host without the theme just leaves the app's own pointer.
    /// </summary>
    public static readonly string[] PointerArgs = ["--env=XCURSOR_THEME=couchbox-blank", "--env=XCURSOR_PATH=/run/host/share/icons"];

    /// <summary>XDG_RUNTIME_DIR for the launcher user: the configured one, the environment's, else /run/user/uid.</summary>
    public static string RuntimeDir(GamesPaths games) =>
        games.RuntimeDir
        ?? (Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } fromEnv && Directory.Exists(fromEnv)
            ? fromEnv
            : $"/run/user/{getuid()}");

    /// <summary>True when the box draws in software (the graphics file says renderer=software): apps then get LIBGL_ALWAYS_SOFTWARE=1.</summary>
    public static bool IsSoftwareGraphics(GamesPaths games)
    {
        try
        {
            return File.Exists(games.GraphicsFile) && File.ReadAllText(games.GraphicsFile).Contains("renderer=software", StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static Dictionary<string, string> For(string runtimeDir) => new()
    {
        ["XDG_RUNTIME_DIR"] = runtimeDir,
        ["WAYLAND_DISPLAY"] = WaylandDisplay,
    };

    [DllImport("libc")]
    private static extern uint getuid();
}
