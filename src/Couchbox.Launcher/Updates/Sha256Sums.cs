using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Updates;

/// <summary>Parses sha256sum output: "&lt;64 hex&gt;  &lt;filename&gt;" (a "*" before the name is accepted).</summary>
public static partial class Sha256Sums
{
    [GeneratedRegex(@"^([0-9a-fA-F]{64}) [ *](.+)$")]
    private static partial Regex Line();

    [GeneratedRegex(@"^#\s*uncompressed-size\s+(\S+)\s+(\d{1,18})\s*$")]
    private static partial Regex SizeLine();

    /// <summary>
    /// The decompressed size of each payload, from lines like
    /// "# uncompressed-size couchbox-0.4.7-pc-update.ext4.xz 1234567890". Empty for older releases.
    /// <see cref="Parse"/> ignores these lines, as do older updaters and "sha256sum -c".
    /// </summary>
    public static IReadOnlyDictionary<string, long> ParseUncompressedSizes(string text)
    {
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var raw in text.Split('\n'))
        {
            var match = SizeLine().Match(raw.TrimEnd('\r'));
            if (match.Success && long.Parse(match.Groups[2].Value) > 0)
            {
                sizes[match.Groups[1].Value] = long.Parse(match.Groups[2].Value);
            }
        }

        return sizes;
    }

    public static IReadOnlyDictionary<string, string> Parse(string text)
    {
        var sums = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in text.Split('\n'))
        {
            var match = Line().Match(raw.TrimEnd('\r'));
            if (!match.Success)
            {
                continue;
            }

            var name = match.Groups[2].Value;
            // Only bare file names are meaningful. A path would be a different file.
            if (name.Contains('/') || name.Contains('\\'))
            {
                continue;
            }

            sums[name] = match.Groups[1].Value.ToLowerInvariant();
        }

        return sums;
    }

    public static bool Matches(string expectedHex, string actualHex) =>
        string.Equals(expectedHex, actualHex, StringComparison.OrdinalIgnoreCase);
}
