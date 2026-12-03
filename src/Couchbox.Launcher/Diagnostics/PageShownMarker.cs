namespace Couchbox.Launcher.Diagnostics;

/// <summary>
/// Writes /run/couchbox/page-shown (the uptime in seconds) once per launcher process, when the
/// interactive layout first renders. The boot log and the boot-time hardware report wait for it
/// (couchbox-wait-page) so their disk writes do not compete with Chromium on a slow USB stick.
/// Best effort: it never throws and never creates the run directory.
/// COUCHBOX_PAGE_SHOWN_FILE moves the file (tests).
/// </summary>
public sealed class PageShownMarker
{
    public const string DefaultFile = "/run/couchbox/page-shown";

    /// <summary>The one the layout uses: once per launcher process.</summary>
    public static PageShownMarker Shared { get; } = new();

    private int _done;

    public static string FilePath =>
        Environment.GetEnvironmentVariable("COUCHBOX_PAGE_SHOWN_FILE") is { Length: > 0 } path ? path : DefaultFile;

    public void Mark(string? file = null, string? uptimeFile = null)
    {
        if (Interlocked.Exchange(ref _done, 1) != 0)
        {
            return;
        }

        try
        {
            file ??= FilePath;
            var dir = Path.GetDirectoryName(file);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                return;
            }

            var uptime = "0";
            try
            {
                uptime = File.ReadAllText(uptimeFile ?? "/proc/uptime").Split(' ')[0].Split('.')[0];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }

            var tmp = file + ".tmp";
            File.WriteAllText(tmp, uptime + "\n");
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception)
        {
            // Best effort by design: a missing marker only means the log waits for the 240 s cap.
        }
    }
}
