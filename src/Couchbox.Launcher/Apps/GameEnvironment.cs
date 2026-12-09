using System.Runtime.InteropServices;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// Where the launcher's Wayland session lives and the environment flatpak is started with. One place, so a game and the
/// sound test (which must behave exactly like a game) can never drift apart.
/// </summary>
public static class GameEnvironment
{
    public const string WaylandDisplay = "wayland-0";

    /// <summary>XDG_RUNTIME_DIR for the launcher user: the configured one, the environment's, else /run/user/uid.</summary>
    public static string RuntimeDir(GamesPaths games) =>
        games.RuntimeDir
        ?? (Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } fromEnv && Directory.Exists(fromEnv)
            ? fromEnv
            : $"/run/user/{getuid()}");

    public static Dictionary<string, string> For(string runtimeDir) => new()
    {
        ["XDG_RUNTIME_DIR"] = runtimeDir,
        ["WAYLAND_DISPLAY"] = WaylandDisplay,
    };

    [DllImport("libc")]
    private static extern uint getuid();
}
