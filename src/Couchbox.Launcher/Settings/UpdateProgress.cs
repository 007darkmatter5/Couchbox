namespace Couchbox.Launcher.Settings;

/// <summary>
/// Turns the bytes the updater has written into one percentage and a stage.
/// The compressed-file percent is not used: the last sliver of the gzip is
/// most of the partition, so that number sits still while the disk is busy.
/// Download is the start of the write, Installing is the rest of the slot,
/// and Finishing up is the UKI, verify, and sync. 100 is only the done state.
/// </summary>
public static class UpdateProgress
{
    public static (int Percent, string Stage) Measure(
        string? phase,
        long written,
        long total,
        string? state,
        int previous)
    {
        previous = Math.Clamp(previous, 0, 100);
        if (state == "done")
        {
            return (100, "Ready to restart");
        }

        if (state == "error")
        {
            return (Math.Min(previous, 99), "error");
        }

        if (total < 1)
        {
            total = 6L * 1024 * 1024 * 1024;
        }

        if (written < 0)
        {
            written = 0;
        }

        if (written > total)
        {
            written = total;
        }

        var fromBytes = (int)(written * 96 / total);
        int next;
        string stage;
        switch (phase)
        {
            case "install":
                stage = "Installing";
                next = Math.Clamp(fromBytes, 0, 96);
                next = Creep(next, previous, fromBytes + 4, 96);
                break;
            case "finish":
                stage = "Finishing up";
                next = Math.Clamp(Math.Max(fromBytes, Math.Max(previous + 1, 97)), 97, 99);
                break;
            default:
                stage = "Downloading";
                next = Math.Clamp(fromBytes, 0, 30);
                next = Creep(next, previous, fromBytes + 4, 30);
                break;
        }

        if (next < previous)
        {
            next = previous;
        }

        return (Math.Min(next, 99), stage);
    }

    private static int Creep(int next, int previous, int ceiling, int cap)
    {
        if (next > previous)
        {
            return next;
        }

        if (previous >= cap)
        {
            return previous;
        }

        return Math.Min(cap, Math.Min(previous + 1, Math.Max(ceiling, previous)));
    }

    public static string FriendlyError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return "The update did not finish.";
        }

        var line = message.Split('\n', '\r')[0].Trim();
        if (line.Contains("timed out", StringComparison.OrdinalIgnoreCase)
            || line.Contains("urlopen", StringComparison.OrdinalIgnoreCase)
            || line.Contains("temporary failure", StringComparison.OrdinalIgnoreCase))
        {
            return "The update check did not finish. Try again.";
        }

        if (line.Length == 0 || line.Length > 120 || line.Contains('%') || line.Contains("http", StringComparison.OrdinalIgnoreCase))
        {
            return "The update did not finish.";
        }

        return line;
    }

}
