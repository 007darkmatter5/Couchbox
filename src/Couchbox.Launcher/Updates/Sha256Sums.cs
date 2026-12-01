using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Updates;

/// <summary>Parses sha256sum output: "&lt;64 hex&gt;  &lt;filename&gt;" (a "*" before the name is accepted).</summary>
public static partial class Sha256Sums
{
    [GeneratedRegex(@"^([0-9a-fA-F]{64}) [ *](.+)$")]
    private static partial Regex Line();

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
