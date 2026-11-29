using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Settings;

/// <summary>
/// Turns the updater log into one percentage and a short stage.
/// Download fills most of the bar. Install fills the rest. The number never falls.
/// </summary>
public static partial class UpdateProgress
{
    public static (int Percent, string Stage) Measure(string? log, string? state, int previous)
    {
        previous = Math.Clamp(previous, 0, 100);
        if (state == "done")
        {
            return (100, "Ready to restart");
        }

        var download = -1;
        var installing = false;
        if (!string.IsNullOrEmpty(log))
        {
            foreach (Match match in GotPercent().Matches(log))
            {
                var raw = FirstGroup(match);
                if (int.TryParse(raw, out var percent))
                {
                    download = Math.Max(download, Math.Clamp(percent, 0, 100));
                }
            }

            installing = InstallHint().IsMatch(log);
        }

        int next;
        string stage;
        if (state == "error")
        {
            next = previous;
            stage = "error";
        }
        else if (download >= 100 || (installing && download >= 95))
        {
            stage = "Installing";
            next = Math.Max(previous, 90);
            if (log?.Contains("Successfully", StringComparison.OrdinalIgnoreCase) == true)
            {
                next = Math.Max(next, 96);
            }
        }
        else if (download >= 0)
        {
            stage = "Downloading";
            next = Math.Max(previous, download * 85 / 100);
        }
        else if (state == "running")
        {
            stage = previous >= 86 ? "Installing" : "Downloading";
            next = Math.Max(previous, 3);
        }
        else
        {
            stage = "";
            next = previous;
        }

        if (next < previous)
        {
            next = previous;
        }

        return (Math.Clamp(next, 0, 100), stage);
    }

    public static string FriendlyError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return "The update did not finish.";
        }

        var line = message.Split('\n', '\r')[0].Trim();
        if (line.Length == 0 || line.Length > 120 || line.Contains('%') || line.Contains("http", StringComparison.OrdinalIgnoreCase))
        {
            return "The update did not finish.";
        }

        return line;
    }

    private static string FirstGroup(Match match)
    {
        for (var i = 1; i < match.Groups.Count; i++)
        {
            if (match.Groups[i].Success && match.Groups[i].Length > 0)
            {
                return match.Groups[i].Value;
            }
        }

        return "";
    }

    [GeneratedRegex(@"Got\s+(\d{1,3})\s*%|(\d{1,3})%|^\s*(\d{1,3})\s+\d", RegexOptions.Multiline)]
    private static partial Regex GotPercent();

    [GeneratedRegex(@"verif|writing the|copying|Successfully installed", RegexOptions.IgnoreCase)]
    private static partial Regex InstallHint();
}
