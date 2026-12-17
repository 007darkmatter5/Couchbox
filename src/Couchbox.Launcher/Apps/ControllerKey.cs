using System.Globalization;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// What a controller is, as games see it: the vendor and product ids (four lower-case hex digits) and the exact name the kernel gives.
/// Two controllers with the same identity are one entry (and share one map).
/// </summary>
public sealed record ControllerKey(string Vendor, string Product, string Name)
{
    public static readonly Regex HexId = new("^[0-9a-f]{4}$", RegexOptions.Compiled);

    /// <summary>A name that is safe to write between quotes in a settings file and to keep: printable, 1 to 80 characters, no quote, no backslash.</summary>
    public static bool NameIsSafe(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= 80 && name.All(c => !char.IsControl(c) && c != '"' && c != '\\' && c != (char)0x2028 && c != (char)0x2029);

    public bool IsValid => HexId.IsMatch(Vendor) && HexId.IsMatch(Product) && NameIsSafe(Name);

    public int VendorNumber => int.Parse(Vendor, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    public int ProductNumber => int.Parse(Product, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    /// <summary>The same words the browser reports for this controller ("Vendor: 045e Product: 028e") name this one.</summary>
    public bool MatchesPadId(string? padId)
    {
        if (string.IsNullOrEmpty(padId))
        {
            return false;
        }

        var m = Regex.Match(padId, @"Vendor:\s*([0-9a-f]{4})\s+Product:\s*([0-9a-f]{4})", RegexOptions.IgnoreCase);
        if (!m.Success)
        {
            // Firefox style: "045e-028e-Name".
            m = Regex.Match(padId, @"^([0-9a-f]{4})-([0-9a-f]{4})-", RegexOptions.IgnoreCase);
        }

        if (m.Success)
        {
            return string.Equals(m.Groups[1].Value, Vendor, StringComparison.OrdinalIgnoreCase)
                && string.Equals(m.Groups[2].Value, Product, StringComparison.OrdinalIgnoreCase);
        }

        // No ids in it: the name has to start it.
        return padId.StartsWith(Name, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>One game controller the kernel lists: its identity, how many of it there are, and the lowest /dev/input event number.</summary>
public sealed record DetectedController(ControllerKey Key, int Count, int Event, string Phys = "");
