using System.Text;

namespace Couchbox.Launcher.Diagnostics;

/// <summary>
/// The graphics card line for Settings &gt; Status (0.6.69). Read-only: it only reads /run/couchbox/graphics, which the
/// kiosk script writes at start (the renderer line as before, then the "gfx.*" lines from gfx-detect). Nothing here
/// changes how anything is drawn.
/// The main line has friendly words only ("NVIDIA GeForce RTX 3060 · Basic graphics · Hardware video decoding: Off").
/// PCI ids, the kernel module, its version and the reason for software drawing go only in the Details section.
/// </summary>
public static class GraphicsStatus
{
    public const string BasicGraphics = "Basic graphics";

    /// <summary>Splits the graphics file into key/value pairs ("renderer", "gfx.name" ...). The first line holds the renderer fields.</summary>
    public static Dictionary<string, string> Parse(string? text)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text))
        {
            return map;
        }

        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.StartsWith("gfx.", StringComparison.Ordinal))
            {
                var eq = line.IndexOf('=');
                if (eq > 4)
                {
                    map[line[..eq]] = line[(eq + 1)..].Trim();
                }

                continue;
            }

            if (i == 0)
            {
                foreach (var part in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var eq = part.IndexOf('=');
                    if (eq > 0)
                    {
                        map[part[..eq]] = part[(eq + 1)..];
                    }
                }
            }
        }

        return map;
    }

    /// <summary>The one friendly line, or null when the card was not detected (an older file, or the kiosk has not started yet).</summary>
    public static string? Line(IReadOnlyDictionary<string, string> f)
    {
        if (!f.TryGetValue("gfx.name", out var name) || string.IsNullOrWhiteSpace(name) || !f.TryGetValue("gfx.family", out var family))
        {
            return null;
        }

        var hardware = f.TryGetValue("renderer", out var renderer) && renderer == "gpu";
        string driver;
        if (hardware && family == "intel")
        {
            driver = "Intel driver";
        }
        else if (hardware && family == "amd")
        {
            driver = "AMD driver";
        }
        else if (hardware && family == "nvidia")
        {
            driver = "NVIDIA driver";
        }
        else
        {
            driver = BasicGraphics;
        }

        // Decoding is reported On only where Couchbox really uses the card: hardware drawing on an Intel card that has a render device.
        var decoding = hardware && family == "intel" && f.TryGetValue("gfx.render", out var render) && render == "1";
        return $"{name} · {driver} · Hardware video decoding: {(decoding ? "On" : "Off")}";
    }

    /// <summary>The Details block: IDs, module, driver version, the other cards and the reason for software drawing.</summary>
    public static string? Details(IReadOnlyDictionary<string, string> f)
    {
        if (!f.ContainsKey("gfx.name"))
        {
            return null;
        }

        var sb = new StringBuilder();
        sb.AppendLine("Graphics card used");
        sb.AppendLine($"Card: {Get(f, "gfx.name")}");
        sb.AppendLine($"PCI id: {Get(f, "gfx.pci")} at {Get(f, "gfx.slot")}");
        sb.AppendLine($"Kernel module: {Get(f, "gfx.module")}");
        if (f.TryGetValue("gfx.version", out var version))
        {
            sb.AppendLine($"Driver version: {version}");
        }

        sb.AppendLine($"TV: {(Get(f, "gfx.tv") == "connected" ? "connected to this card" : "no connected display found")}");
        sb.AppendLine($"Graphics cards found: {Get(f, "gfx.count")}");
        if (f.TryGetValue("gfx.others", out var others))
        {
            sb.AppendLine($"Other cards: {others}");
        }

        sb.AppendLine($"Drawing: {Get(f, "renderer")} (reason: {Get(f, "reason")}{(f.TryGetValue("failed", out var failed) ? ", failed: " + failed : string.Empty)})");
        return sb.ToString().TrimEnd();
    }

    /// <summary>Puts the Graphics line first in the report's Summary and the Details block first in its Details. A report without those headings is returned as it was.</summary>
    public static string Decorate(string text, string? graphicsFileText)
    {
        var f = Parse(graphicsFileText);
        var line = Line(f);
        if (line is null)
        {
            return text;
        }

        text = Insert(text, "Summary\n-------\n", $"Graphics: {line}\n");
        var details = Details(f);
        return details is null ? text : Insert(text, "Details\n-------\n", "\n" + details + "\n");
    }

    private static string Insert(string text, string heading, string add)
    {
        var at = text.IndexOf("\n" + heading, StringComparison.Ordinal);
        if (at < 0)
        {
            return text;
        }

        var end = at + 1 + heading.Length;
        return text[..end] + add + text[end..];
    }

    private static string Get(IReadOnlyDictionary<string, string> f, string key) => f.TryGetValue(key, out var v) && v.Length > 0 ? v : "unknown";
}
