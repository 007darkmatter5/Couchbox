using System.Text;
using System.Text.Json;

namespace Couchbox.Launcher.Apps;

public enum LeaveChoice
{
    StartSelect,
    LbRb,
    Custom,
}

/// <summary>
/// How a game is left with the pad alone: two buttons held together. Custom holds two raw evdev key codes the person
/// recorded; it is kept even while another choice is active, so "Your own buttons" can be picked again.
/// </summary>
public sealed record LeaveGameSetting(LeaveChoice Choice, ushort CustomA = 0, ushort CustomB = 0)
{
    public static LeaveGameSetting Default { get; } = new(LeaveChoice.StartSelect);

    public bool HasCustom => ValidPair(CustomA, CustomB);

    /// <summary>Pad buttons only (BTN_MISC to the end of BTN_TRIGGER_HAPPY), and two different ones.</summary>
    public static bool ValidPair(int a, int b) => a != b && InPadRange(a) && InPadRange(b);

    public static bool InPadRange(int code) => code is >= 0x100 and <= 0x2ff;

    public static string[] Names { get; } = ["start-select", "lb-rb", "custom"];
}

/// <summary>
/// leave-game.json in the Games app's config folder. Strict: a small file, known words only; anything else is the default
/// (Start + Select). Written through a temp file and a rename, readable by the launcher user only.
/// </summary>
public sealed class LeaveGameStore(GamesPaths paths)
{
    public const int MaxBytes = 4 * 1024;

    public LeaveGameSetting Load()
    {
        try
        {
            var info = new FileInfo(paths.LeaveFile);
            if (!info.Exists || info.Length > MaxBytes)
            {
                return LeaveGameSetting.Default;
            }

            using var doc = JsonDocument.Parse(File.ReadAllBytes(paths.LeaveFile));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("choice", out var choiceElement)
                || choiceElement.ValueKind != JsonValueKind.String)
            {
                return LeaveGameSetting.Default;
            }

            var index = Array.IndexOf(LeaveGameSetting.Names, choiceElement.GetString());
            if (index < 0)
            {
                return LeaveGameSetting.Default;
            }

            ushort a = 0, b = 0;
            var haveCustom = false;
            if (root.TryGetProperty("custom", out var custom))
            {
                if (custom.ValueKind == JsonValueKind.Array && custom.GetArrayLength() == 2
                    && custom[0].TryGetInt32(out var first) && custom[1].TryGetInt32(out var second)
                    && LeaveGameSetting.ValidPair(first, second))
                {
                    a = (ushort)first;
                    b = (ushort)second;
                    haveCustom = true;
                }
                else
                {
                    return LeaveGameSetting.Default;
                }
            }

            var choice = (LeaveChoice)index;
            return choice == LeaveChoice.Custom && !haveCustom ? LeaveGameSetting.Default : new LeaveGameSetting(choice, a, b);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return LeaveGameSetting.Default;
        }
    }

    /// <summary>False when it could not be saved, or the setting is not valid.</summary>
    public bool Save(LeaveGameSetting setting)
    {
        if (!Enum.IsDefined(setting.Choice) || (setting.Choice == LeaveChoice.Custom && !setting.HasCustom))
        {
            return false;
        }

        var text = new StringBuilder("{\"choice\":\"").Append(LeaveGameSetting.Names[(int)setting.Choice]).Append('"');
        if (setting.HasCustom)
        {
            text.Append(",\"custom\":[").Append(setting.CustomA).Append(',').Append(setting.CustomB).Append(']');
        }

        text.Append("}\n");
        var temp = paths.LeaveFile + ".tmp";
        try
        {
            Directory.CreateDirectory(paths.ConfigDir);
            File.WriteAllText(temp, text.ToString());
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temp, paths.LeaveFile, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>The key bits of one input device (EVIOCGBIT for EV_KEY) and who made it (EVIOCGID).</summary>
public sealed class DeviceKeys(byte[] bitmap, ushort vendor, ushort product)
{
    public ushort Vendor { get; } = vendor;

    public ushort Product { get; } = product;

    public bool Has(int code) => code >= 0 && code / 8 < bitmap.Length && (bitmap[code / 8] & (1 << (code % 8))) != 0;

    /// <summary>Any key from 0x100 to 0x2ff: a pad, joystick or similar. Keyboards, remotes and mice have none and never take part.</summary>
    public bool IsPad
    {
        get
        {
            for (var code = 0x100; code <= 0x2ff; code++)
            {
                if (Has(code))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>A bitmap with these codes set (tests and the reader).</summary>
    public static byte[] Bitmap(IEnumerable<int> codes, int size = 96)
    {
        var map = new byte[size];
        foreach (var code in codes)
        {
            map[code / 8] |= (byte)(1 << (code % 8));
        }

        return map;
    }
}

/// <summary>
/// Which two evdev codes make the leave combo on one device. Codes differ between pads, so the named choices are matched
/// by what the device reports, first match wins.
/// </summary>
public static class LeaveCombo
{
    public const ushort BtnSelect = 0x13a;
    public const ushort BtnStart = 0x13b;
    public const ushort BtnTl = 0x136;
    public const ushort BtnTr = 0x137;

    /// <summary>Null when the choice does not apply to this device.</summary>
    public static (ushort A, ushort B)? Resolve(LeaveGameSetting setting, DeviceKeys device)
    {
        if (!device.IsPad)
        {
            return null;
        }

        if (setting.Choice == LeaveChoice.Custom)
        {
            return setting.HasCustom && device.Has(setting.CustomA) && device.Has(setting.CustomB) ? (setting.CustomA, setting.CustomB) : null;
        }

        var startSelect = setting.Choice == LeaveChoice.StartSelect;
        if (device.Has(BtnStart) && device.Has(BtnSelect))
        {
            return startSelect ? (BtnStart, BtnSelect) : (BtnTl, BtnTr);
        }

        // Xbox One S over Bluetooth (legacy HID), which is also how the 8BitDo Pro 2 shows up: Start is BTN_TR and View is BTN_TL.
        if (device.Vendor == 0x045e && device.Product == 0x02e0)
        {
            return startSelect ? (BtnTr, BtnTl) : ((ushort)0x134, (ushort)0x135);
        }

        // Generic joystick-class pads (USB SNES pads): Start and Select are BTN_BASE4 and BTN_BASE3.
        if (device.Has(0x128) && device.Has(0x129))
        {
            return startSelect ? ((ushort)0x129, (ushort)0x128) : ((ushort)0x124, (ushort)0x125);
        }

        return null;
    }
}

/// <summary>
/// Holding two buttons of one device together for <see cref="Hold"/> ends the game. Pure: the caller feeds events with
/// their time and asks when the time passes. A tap never fires, letting go of either cancels, and it fires once until both
/// were let go. Another device's button does not count.
/// </summary>
public sealed class ComboDetector
{
    public static readonly TimeSpan Hold = TimeSpan.FromSeconds(2);

    private const ushort SynType = 0;
    private const ushort SynDropped = 3;

    private sealed class State(ushort a, ushort b)
    {
        public ushort A { get; } = a;

        public ushort B { get; } = b;

        public bool HeldA;
        public bool HeldB;
        public TimeSpan? Since;
        public bool Fired;
    }

    private readonly Dictionary<string, State> _devices = [];

    /// <summary>A device that can take part, with the two codes that count on it.</summary>
    public void Add(string device, (ushort A, ushort B) combo) => _devices[device] = new State(combo.A, combo.B);

    /// <summary>The device went away: its state goes with it.</summary>
    public void Remove(string device) => _devices.Remove(device);

    public void Feed(string device, InputEvent e, TimeSpan now)
    {
        if (!_devices.TryGetValue(device, out var s))
        {
            return;
        }

        if (e.Type == SynType && e.Code == SynDropped)
        {
            // Events were lost: what is held is not known any more.
            s.HeldA = s.HeldB = false;
            s.Since = null;
            s.Fired = false;
            return;
        }

        if (e.Type != InputEvent.KeyType || e.Value is not (0 or 1) || (e.Code != s.A && e.Code != s.B))
        {
            return; // repeat (2) and every other key are ignored
        }

        var down = e.Value == 1;
        if (e.Code == s.A)
        {
            s.HeldA = down;
        }
        else
        {
            s.HeldB = down;
        }

        if (!s.HeldA && !s.HeldB)
        {
            s.Fired = false;
        }

        if (s.HeldA && s.HeldB)
        {
            s.Since ??= s.Fired ? null : now;
        }
        else
        {
            s.Since = null;
        }
    }

    /// <summary>True once when some device has held both buttons for the whole time.</summary>
    public bool Check(TimeSpan now)
    {
        foreach (var s in _devices.Values)
        {
            if (s.Since is { } since && now - since >= Hold)
            {
                s.Since = null;
                s.Fired = true;
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Finds the two buttons a person holds for 2 seconds (Retro Games > Settings > Record your own buttons): exactly two pad keys
/// (0x100 to 0x2ff) of one device down together and unchanged for <see cref="ComboDetector.Hold"/>.
/// </summary>
public sealed class ComboRecorder
{
    private sealed class State
    {
        public readonly SortedSet<ushort> Held = [];
        public TimeSpan? Since;
    }

    private readonly Dictionary<string, State> _devices = [];

    public void Remove(string device) => _devices.Remove(device);

    public void Feed(string device, InputEvent e, TimeSpan now)
    {
        if (e.Type == 0 && e.Code == 3)
        {
            _devices.Remove(device);
            return;
        }

        if (e.Type != InputEvent.KeyType || e.Value is not (0 or 1) || !LeaveGameSetting.InPadRange(e.Code))
        {
            return;
        }

        if (!_devices.TryGetValue(device, out var s))
        {
            s = _devices[device] = new State();
        }

        var changed = e.Value == 1 ? s.Held.Add(e.Code) : s.Held.Remove(e.Code);
        if (changed)
        {
            // Any change starts the count again; only exactly two held counts.
            s.Since = s.Held.Count == 2 ? now : null;
        }
    }

    /// <summary>The two codes (smaller first) once they were held long enough; null until then.</summary>
    public (ushort A, ushort B)? Check(TimeSpan now)
    {
        foreach (var s in _devices.Values)
        {
            if (s.Since is { } since && s.Held.Count == 2 && now - since >= ComboDetector.Hold)
            {
                return (s.Held.Min, s.Held.Max);
            }
        }

        return null;
    }
}
