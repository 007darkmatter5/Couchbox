using System.Text;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Share;

/// <summary>Cleans a crash excerpt before it is stored or sent: no secrets, addresses or Wi-Fi names.</summary>
public static class ExcerptStripper
{
    public const int MaxBytes = 8192;
    public const string Hidden = "(line hidden: it looked like a secret)";

    private const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // The same pattern couchbox-diag uses.
    // Network folders (0.5.1): sign-in files and options, folder mount points, and what cifs/nfs print
    // all name servers, folders or credential paths, so those lines never leave the box either.
    // Games (0.6.0): the emulator and its game files, by folder or by file extension, are hidden the same way.
    private static readonly Regex Secret = new(
        "pass(phrase|word)|presharedkey|psk|wpa|secret|shadow|credentials=|username=|couchbox[/-](shares|mounts)|couchbox/(games|apps)|retroarch|libretro|\\.(nes|sfc|smc)\\b|cifs|nfs", O);
    private static readonly Regex Ssid = new("ssid", O);
    private static readonly Regex Mac = new(@"(?<![0-9A-Za-z])(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}(?![0-9A-Za-z])", O);
    private static readonly Regex Ipv4 = new(@"(?<![0-9A-Za-z.])(?:[0-9]{1,3}\.){3}[0-9]{1,3}(?![0-9A-Za-z])", O);

    private static readonly Regex Ipv6 = new(
        @"(?<![0-9A-Za-z_:])(?:(?:[0-9A-Fa-f]{1,4}:){7}[0-9A-Fa-f]{1,4}"
        + @"|(?:[0-9A-Fa-f]{1,4}:){1,7}:(?:[0-9A-Fa-f]{1,4}(?::[0-9A-Fa-f]{1,4}){0,6})?"
        + @"|::(?:[0-9A-Fa-f]{1,4}(?::[0-9A-Fa-f]{1,4}){0,6})?)(?![0-9A-Za-z_:])",
        O);

    public static string Strip(string? text, int maxBytes = MaxBytes)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var kept = new List<string>();
        foreach (var raw in text.Replace("\r", string.Empty).Split('\n'))
        {
            if (Ssid.IsMatch(raw))
            {
                continue;
            }

            if (Secret.IsMatch(raw))
            {
                kept.Add(Hidden);
                continue;
            }

            var line = Mac.Replace(raw, "[address]");
            line = Ipv6.Replace(line, "[address]");
            kept.Add(Ipv4.Replace(line, "[address]"));
        }

        return KeepEnd(string.Join('\n', kept).TrimEnd(), maxBytes);
    }

    /// <summary>Truncate to at most maxBytes of UTF-8, keeping the END and never splitting a character.</summary>
    public static string KeepEnd(string text, int maxBytes)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length <= maxBytes)
        {
            return text;
        }

        var start = bytes.Length - maxBytes;
        while (start < bytes.Length && (bytes[start] & 0xC0) == 0x80)
        {
            start++;
        }

        return Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
    }
}
