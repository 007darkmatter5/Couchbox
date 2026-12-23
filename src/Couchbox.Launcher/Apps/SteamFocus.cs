using System.Diagnostics;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// Gives the keyboard back to the launcher after Steam's window was hidden. cage (the kiosk compositor, 0.2.0) only moves the keyboard focus when a window
/// is mapped or destroyed. A window that is only unmapped (XUnmapWindow) keeps the focus, so the launcher's page was visible but the keyboard and the
/// Shield remote did nothing, and a mouse click then crashed cage (it asks for the focused view, finds none and dereferences it; found in the 0.6.65 VM test).
/// So nothing may ever click here. A new window being mapped and then destroyed is the path cage does handle: it hands the focus to the newest window that is
/// left, the launcher's browser. A plain terminal (foot, already in the image for the splash) in the launcher's own colours does it in well under a second.
/// </summary>
public interface IFocusRestorer
{
    /// <summary>Puts the keyboard back on the launcher. True when it could be done. Never throws.</summary>
    bool Restore();
}

/// <summary>The default when nothing restores the focus (tests).</summary>
public sealed class NoFocusRestore : IFocusRestorer
{
    public bool Restore() => true;
}

/// <summary>Maps a window for a moment and ends it, so cage focuses the launcher's browser again (see <see cref="IFocusRestorer"/>).</summary>
public sealed class FootFocusRestore : IFocusRestorer
{
    public const string FootBinary = "/usr/bin/foot";
    public const string AppId = "couchbox-refocus";

    /// <summary>The launcher's own background colour: the window is the same dark as Home, with nothing drawn on it.</summary>
    public const string Dark = "07080c";

    private readonly string _foot;
    private readonly string _runtimeDir;
    private readonly string _waylandDisplay;
    private readonly Action<string> _log;
    private readonly TimeSpan _visible;

    public FootFocusRestore(string runtimeDir, string? waylandDisplay = null, Action<string>? log = null, TimeSpan? visible = null, string? foot = null)
    {
        _runtimeDir = runtimeDir;
        _waylandDisplay = waylandDisplay ?? GameEnvironment.WaylandDisplay;
        _log = log ?? (_ => { });
        _visible = visible ?? TimeSpan.FromMilliseconds(700);
        _foot = foot ?? FootBinary;
    }

    /// <summary>The terminal's arguments: no decorations, no padding, nothing drawn, and a command that does nothing for a while.</summary>
    public static string[] Arguments() =>
    [
        "--app-id=" + AppId,
        "--title=Couchbox",
        "--working-directory=/",
        "-o", "colors.background=" + Dark,
        "-o", "colors.foreground=" + Dark,
        "-o", "csd.preferred=none",
        "-o", "pad=0x0",
        "-o", "scrollback.indicator-position=none",
        "-o", "cursor.color=" + Dark + " " + Dark,
        "/usr/bin/sleep", "30",
    ];

    public bool Restore()
    {
        try
        {
            var info = new ProcessStartInfo(_foot)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var arg in Arguments())
            {
                info.ArgumentList.Add(arg);
            }

            info.Environment["XDG_RUNTIME_DIR"] = _runtimeDir;
            info.Environment["WAYLAND_DISPLAY"] = _waylandDisplay;
            info.Environment["LC_ALL"] = "C.UTF-8";
            using var process = Process.Start(info);
            if (process is null)
            {
                return false;
            }

            _ = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            // Long enough for the window to be mapped (cage then focuses it), short enough to be only a blink.
            Thread.Sleep(_visible);
            try
            {
                process.Kill();
            }
            catch (InvalidOperationException)
            {
                // It already ended; its window is gone too, which is all that was needed.
            }

            process.WaitForExit(2000);
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _log($"couchbox-steam: could not give the keyboard back ({e.GetType().Name})");
            return false;
        }
    }
}
