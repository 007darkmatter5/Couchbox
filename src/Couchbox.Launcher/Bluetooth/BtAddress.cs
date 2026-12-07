using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Bluetooth;

/// <summary>
/// Bluetooth addresses: aa:bb:cc:dd:ee:ff in any case, dashed, and the underscore form BlueZ uses in object
/// paths (/org/bluez/hci0/dev_AA_BB_CC_DD_EE_FF). They never reach a family screen, a check-in or a crash excerpt.
/// </summary>
public static class BtAddress
{
    public const string Hidden = "[address]";

    private const string Core = "(?:[0-9A-Fa-f]{2}[:_-]){5}[0-9A-Fa-f]{2}";

    private static readonly Regex Find = new("(?<![0-9A-Za-z])" + Core + "(?![0-9A-Za-z])", RegexOptions.CultureInvariant);
    private static readonly Regex Whole = new("^(?:dev_)?" + Core + "$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>The text with every address replaced (by [address] unless told otherwise).</summary>
    public static string Scrub(string? text, string replacement = Hidden) =>
        string.IsNullOrEmpty(text) ? string.Empty : Find.Replace(text, replacement);

    public static bool Contains(string? text) => !string.IsNullOrEmpty(text) && Find.IsMatch(text);

    /// <summary>True when the whole text is just an address (a device that has no real name).</summary>
    public static bool IsAddress(string? text) => !string.IsNullOrWhiteSpace(text) && Whole.IsMatch(text.Trim());
}
