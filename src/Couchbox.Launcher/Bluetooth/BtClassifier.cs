using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Bluetooth;

/// <summary>
/// Works out what a device is. Pure. Precedence: Class of Device, GAP Appearance, BlueZ Icon, service UUIDs,
/// name hints, else Other. A step that has nothing to say passes the question on to the next one.
/// </summary>
public static class BtClassifier
{
    private const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private const string BaseSuffix = "-0000-1000-8000-00805f9b34fb";

    private static readonly Regex RemoteName = new(@"\bremote\b|\brc\b|\bvoice\b", O);
    private static readonly Regex KeyboardName = new(@"keyboard|\bkbd\b|\bkeys\b", O);
    private static readonly Regex MouseName = new(@"\bmouse\b|\bmice\b|trackpad|touchpad|trackball", O);

    private static readonly Regex ControllerName = new(
        @"xbox|dualshock|dualsense|wireless controller|pro controller|joy-?con|8bitdo|gamepad|game pad|controller|stadia|joystick", O);

    private static readonly Regex HeadphonesName = new(
        @"headphone|headset|earbud|earphone|airpods|buds|\bwh-\d|\bwf-\d|\bearpods\b", O);

    private static readonly Regex SpeakerName = new(
        @"speaker|soundbar|sound bar|\bboom\b|megaboom|\becho\b|\bhome\b|homepod|sonos|\bflip\b|soundlink", O);

    public static BtKind Classify(BtDevice d) => Classify(d.ClassOfDevice, d.Appearance, d.Icon, d.Uuids, d.Name);

    public static BtKind Classify(uint? classOfDevice, ushort? appearance, string? icon, IEnumerable<string>? uuids, string? name) =>
        FromClass(classOfDevice)
        ?? FromAppearance(appearance)
        ?? FromIcon(icon)
        ?? FromUuids(uuids, name)
        ?? FromName(name)
        ?? BtKind.Other;

    /// <summary>BR/EDR Class of Device.</summary>
    public static BtKind? FromClass(uint? cod)
    {
        if (cod is null or 0)
        {
            return null;
        }

        var c = cod.Value;
        var major = (c >> 8) & 0x1F;
        switch (major)
        {
            case 0x05: // peripheral
                if ((c & 0x40) != 0)
                {
                    return BtKind.Keyboard; // also the keyboard + pointing combo
                }

                if ((c & 0x80) != 0)
                {
                    return BtKind.Mouse;
                }

                return ((c >> 2) & 0x0F) switch
                {
                    1 or 2 => BtKind.Controller,
                    3 => BtKind.Remote,
                    _ => null,
                };
            case 0x04: // audio / video
                return ((c >> 2) & 0x3F) switch
                {
                    1 or 2 or 6 or 7 => BtKind.Headphones,
                    5 or 8 or 10 => BtKind.Speaker,
                    4 or 9 or (>= 11 and <= 16) or 18 => BtKind.Other, // microphone, set-top box, video gear
                    _ => null,
                };
            default:
                return null;
        }
    }

    /// <summary>GAP Appearance. 0x03C0 (generic HID) says nothing, so it falls through.</summary>
    public static BtKind? FromAppearance(ushort? appearance)
    {
        if (appearance is null)
        {
            return null;
        }

        return appearance.Value switch
        {
            0x03C1 => BtKind.Keyboard,
            0x03C2 or 0x03C9 => BtKind.Mouse,
            0x03C3 or 0x03C4 => BtKind.Controller,
            0x03CA => BtKind.Remote,
            >= 0x0840 and <= 0x087F => BtKind.Remote,
            >= 0x03C5 and <= 0x03C8 => BtKind.Other, // tablet, card reader, pen, scanner
            _ => null,
        };
    }

    public static BtKind? FromIcon(string? icon) => icon?.Trim().ToLowerInvariant() switch
    {
        "input-gaming" => BtKind.Controller,
        "input-keyboard" => BtKind.Keyboard,
        "input-mouse" => BtKind.Mouse,
        "audio-headset" or "audio-headphones" => BtKind.Headphones,
        "audio-card" or "audio-speaker" => BtKind.Speaker,
        _ => null,
    };

    /// <summary>Service UUIDs: audio sinks, and HID (which needs a name hint to be told apart).</summary>
    public static BtKind? FromUuids(IEnumerable<string>? uuids, string? name)
    {
        if (uuids is null)
        {
            return null;
        }

        var set = new HashSet<string>(uuids.Select(Normalize).Where(u => u.Length > 0));
        var audio = set.Overlaps(["110b", "1108", "111e"]);
        var hid = set.Overlaps(["1124", "1812"]);
        if (hid)
        {
            return HidNameKind(name) ?? (audio ? AudioNameKind(name) ?? BtKind.Headphones : BtKind.Other);
        }

        return audio ? AudioNameKind(name) ?? BtKind.Headphones : null;
    }

    /// <summary>Last resort: what the name says. Null when it says nothing.</summary>
    public static BtKind? FromName(string? name) => HidNameKind(name) ?? AudioNameKind(name);

    private static BtKind? HidNameKind(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        if (RemoteName.IsMatch(name))
        {
            return BtKind.Remote;
        }

        if (KeyboardName.IsMatch(name))
        {
            return BtKind.Keyboard;
        }

        if (MouseName.IsMatch(name))
        {
            return BtKind.Mouse;
        }

        return ControllerName.IsMatch(name) ? BtKind.Controller : null;
    }

    private static BtKind? AudioNameKind(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        if (HeadphonesName.IsMatch(name))
        {
            return BtKind.Headphones;
        }

        return SpeakerName.IsMatch(name) ? BtKind.Speaker : null;
    }

    /// <summary>16-bit form ("110b") for 16-bit, 0000xxxx-... and bare 4-hex inputs; lower-case full form otherwise.</summary>
    public static string Normalize(string? uuid)
    {
        var u = uuid?.Trim().ToLowerInvariant() ?? string.Empty;
        if (u.StartsWith("0x", StringComparison.Ordinal))
        {
            u = u[2..];
        }

        if (u.Length == 8 && u.StartsWith("0000", StringComparison.Ordinal))
        {
            return u[4..];
        }

        if (u.Length == 36 && u.StartsWith("0000", StringComparison.Ordinal) && u.EndsWith(BaseSuffix, StringComparison.Ordinal))
        {
            return u.Substring(4, 4);
        }

        return u;
    }
}
