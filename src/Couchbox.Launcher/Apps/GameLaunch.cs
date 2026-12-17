namespace Couchbox.Launcher.Apps;

/// <summary>The flatpak app ids Couchbox itself needs to know (the Store removes and checks them by id).</summary>
public static class GameApps
{
    public const string RetroArch = "org.libretro.RetroArch";
}

/// <summary>The command that plays one game.</summary>
public static class GameLaunch
{
    public const string SetprivBinary = "/usr/bin/setpriv";

    /// <summary>
    /// The file and arguments that start flatpak. The launcher service holds CAP_NET_BIND_SERVICE (web settings page) and
    /// children inherit it; flatpak's bubblewrap refuses to run with capabilities, so setpriv clears them first.
    /// Without setpriv it is the plain flatpak start.
    /// </summary>
    public static (string File, string[] Args) Command(string flatpak, string[] flatpakArgs, bool setprivPresent) =>
        setprivPresent
            ? (SetprivBinary, ["--ambient-caps=-all", "--inh-caps=-all", flatpak, .. flatpakArgs])
            : (flatpak, flatpakArgs);
}
