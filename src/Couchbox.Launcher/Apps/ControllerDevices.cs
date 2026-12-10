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

/// <summary>Reads /proc/bus/input/devices (world-readable) and finds the game controllers in it.</summary>
public static class ControllerDevices
{
    public const int MaxBytes = 1024 * 1024;

    public static IReadOnlyList<DetectedController> Scan(string path)
    {
        try
        {
            // /proc files report length 0, so the size is capped while reading.
            if (!File.Exists(path))
            {
                return [];
            }

            using var reader = new StreamReader(path);
            var buffer = new char[MaxBytes];
            var read = reader.ReadBlock(buffer, 0, buffer.Length);
            return Parse(new string(buffer, 0, read));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // A key in BTN_JOYSTICK..BTN_THUMBR (0x120-0x13e: joystick, gamepad, thumbs, bumpers ...) or BTN_TRIGGER_HAPPY (0x2c0-0x2ff).
    private static bool HasGameKey(ulong[] bits, int count)
    {
        bool Has(int code)
        {
            var word = code / 64;
            return word < count && (bits[word] & (1UL << (code % 64))) != 0;
        }

        for (var code = 0x120; code <= 0x13e; code++)
        {
            if (Has(code))
            {
                return true;
            }
        }

        for (var code = 0x2c0; code <= 0x2ff; code++)
        {
            if (Has(code))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The game controllers in the text of /proc/bus/input/devices, one per identity, the one on the lowest event number first.</summary>
    public static IReadOnlyList<DetectedController> Parse(string text)
    {
        var found = new Dictionary<ControllerKey, (int Count, int Event, string Phys)>();
        foreach (var block in Regex.Split(text.Replace("\r", string.Empty), "\n\n"))
        {
            string? name = null;
            string? vendor = null;
            string? product = null;
            var phys = string.Empty;
            var evt = -1;
            ulong[]? bits = null;
            var words = 0;
            foreach (var line in block.Split('\n'))
            {
                if (line.StartsWith("N: Name=\"", StringComparison.Ordinal))
                {
                    // The name has to end the line with its quote; anything else (a name with a line break in it) is not a device.
                    name = line.EndsWith('"') && line.Length >= 10 ? line[9..^1] : null;
                }
                else if (line.StartsWith("P: Phys=", StringComparison.Ordinal))
                {
                    phys = line["P: Phys=".Length..].Trim();
                }
                else if (line.StartsWith("I: ", StringComparison.Ordinal))
                {
                    var m = Regex.Match(line, @"Vendor=([0-9a-fA-F]{4}) Product=([0-9a-fA-F]{4})");
                    if (m.Success)
                    {
                        vendor = m.Groups[1].Value.ToLowerInvariant();
                        product = m.Groups[2].Value.ToLowerInvariant();
                    }
                }
                else if (line.StartsWith("H: Handlers=", StringComparison.Ordinal))
                {
                    var m = Regex.Match(line, @"\bevent(\d{1,6})\b");
                    if (m.Success)
                    {
                        evt = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    }
                }
                else if (line.StartsWith("B: KEY=", StringComparison.Ordinal))
                {
                    // Words are 64 bits, the highest first.
                    var parts = line["B: KEY=".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length is > 0 and <= 64)
                    {
                        bits = new ulong[parts.Length];
                        words = parts.Length;
                        for (var i = 0; i < parts.Length; i++)
                        {
                            if (!ulong.TryParse(parts[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bits[parts.Length - 1 - i]))
                            {
                                bits = null;
                                break;
                            }
                        }
                    }
                }
            }

            if (name is null || vendor is null || product is null || evt < 0 || bits is null || !HasGameKey(bits, words)
                || Regex.IsMatch(name, @"\bCEC\b|HDMI", RegexOptions.IgnoreCase))
            {
                continue;
            }

            var key = new ControllerKey(vendor, product, name);
            if (!key.IsValid)
            {
                // Seen, but never mapped or written anywhere: a name that is not safe is left out.
                continue;
            }

            found[key] = found.TryGetValue(key, out var old)
                ? (old.Count + 1, Math.Min(old.Event, evt), evt < old.Event ? phys : old.Phys)
                : (1, evt, phys);
        }

        return found.Select(p => new DetectedController(p.Key, p.Value.Count, p.Value.Event, p.Value.Phys)).OrderBy(c => c.Event).ThenBy(c => c.Key.Name, StringComparer.Ordinal).ToList();
    }
}
