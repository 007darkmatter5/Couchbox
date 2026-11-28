using System.Buffers.Binary;

namespace Couchbox.Input;

public readonly record struct EvdevEvent(ushort Type, ushort Code, int Value)
{
    public const int Size = 24;
    public const ushort EvKey = 0x01;
    public const ushort EvRel = 0x02;
    public const ushort EvAbs = 0x03;

    public static bool TryRead(ReadOnlySpan<byte> buffer, out EvdevEvent ev)
    {
        if (buffer.Length < Size)
        {
            ev = default;
            return false;
        }

        var type = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(16, 2));
        var code = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(18, 2));
        var value = BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(20, 4));
        ev = new EvdevEvent(type, code, value);
        return true;
    }
}

public static class KeyCodes
{
    private static readonly Dictionary<string, ushort> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["KEY_ESC"] = 1,
        ["KEY_BACKSPACE"] = 14,
        ["KEY_ENTER"] = 28,
        ["KEY_M"] = 50,
        ["KEY_SPACE"] = 57,
        ["KEY_KPENTER"] = 96,
        ["KEY_UP"] = 103,
        ["KEY_LEFT"] = 105,
        ["KEY_RIGHT"] = 106,
        ["KEY_DOWN"] = 108,
        ["KEY_F12"] = 88,
        ["KEY_HOMEPAGE"] = 172,
        ["BTN_LEFT"] = 0x110,
        ["BTN_RIGHT"] = 0x111,
        ["BTN_MIDDLE"] = 0x112,
        ["BTN_SOUTH"] = 0x130,
        ["BTN_EAST"] = 0x131,
        ["BTN_NORTH"] = 0x133,
        ["BTN_WEST"] = 0x134,
        ["BTN_TL"] = 0x136,
        ["BTN_TR"] = 0x137,
        ["BTN_SELECT"] = 0x13a,
        ["BTN_START"] = 0x13b,
        ["BTN_MODE"] = 0x13c,
        ["BTN_DPAD_UP"] = 0x220,
        ["BTN_DPAD_DOWN"] = 0x221,
        ["BTN_DPAD_LEFT"] = 0x222,
        ["BTN_DPAD_RIGHT"] = 0x223,
        ["ABS_X"] = 0x00,
        ["ABS_Y"] = 0x01,
        ["ABS_HAT0X"] = 0x10,
        ["ABS_HAT0Y"] = 0x11,
    };

    public static bool TryGet(string name, out ushort code) => Names.TryGetValue(name, out code);

    public static ushort Require(string name)
    {
        if (!TryGet(name, out var code))
        {
            throw new KeyNotFoundException(name);
        }

        return code;
    }
}

public static class Keymap
{
    public static IReadOnlyDictionary<ushort, NavAction> Load(string path)
    {
        var sections = SimpleConfig.Parse(File.ReadAllText(path));
        if (!sections.TryGetValue("map", out var map))
        {
            throw new InvalidDataException($"No [map] section in {path}");
        }

        var result = new Dictionary<ushort, NavAction>();
        foreach (var (name, actionName) in map)
        {
            if (!KeyCodes.TryGet(name, out var code))
            {
                throw new InvalidDataException($"Unknown key '{name}' in {path}");
            }

            if (!Enum.TryParse<NavAction>(actionName, ignoreCase: true, out var action))
            {
                throw new InvalidDataException($"Unknown action '{actionName}' in {path}");
            }

            result[code] = action;
        }

        return result;
    }
}
