using System.Globalization;

namespace Couchbox.Launcher.Network;

/// <summary>Dotted-quad helpers: parsing, masks and subnet maths. Everything is IPv4.</summary>
public static class Ipv4
{
    public const int MinPrefix = 8;
    public const int MaxPrefix = 30;

    /// <summary>Four decimal numbers 0-255 separated by dots. No spaces, no leading zeros.</summary>
    public static bool TryParse(string? text, out uint value)
    {
        value = 0;
        if (text is null)
        {
            return false;
        }

        var parts = text.Split('.');
        if (parts.Length != 4)
        {
            return false;
        }

        uint result = 0;
        foreach (var part in parts)
        {
            if (part.Length is 0 or > 3 || (part.Length > 1 && part[0] == '0'))
            {
                return false;
            }

            foreach (var c in part)
            {
                if (c is < '0' or > '9')
                {
                    return false;
                }
            }

            var n = int.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture);
            if (n > 255)
            {
                return false;
            }

            result = (result << 8) | (uint)n;
        }

        value = result;
        return true;
    }

    public static string Format(uint value) =>
        string.Create(CultureInfo.InvariantCulture, $"{value >> 24}.{(value >> 16) & 255}.{(value >> 8) & 255}.{value & 255}");

    public static uint MaskFromPrefix(int prefix) =>
        prefix <= 0 ? 0 : prefix >= 32 ? uint.MaxValue : uint.MaxValue << (32 - prefix);

    public static string PrefixToMask(int prefix) => Format(MaskFromPrefix(prefix));

    /// <summary>A contiguous mask (ones then zeros) between /8 and /30.</summary>
    public static bool TryMaskToPrefix(string? mask, out int prefix)
    {
        prefix = 0;
        if (!TryParse(mask, out var m))
        {
            return false;
        }

        var inverted = ~m;
        if ((inverted & (inverted + 1)) != 0)
        {
            return false;
        }

        var ones = System.Numerics.BitOperations.PopCount(m);
        if (ones is < MinPrefix or > MaxPrefix)
        {
            return false;
        }

        prefix = ones;
        return true;
    }

    public static uint Network(uint address, int prefix) => address & MaskFromPrefix(prefix);

    public static uint Broadcast(uint address, int prefix) => address | ~MaskFromPrefix(prefix);

    public static bool SameSubnet(uint a, uint b, int prefix) => Network(a, prefix) == Network(b, prefix);

    /// <summary>A unicast address a device can hold: not 0.x, not loopback, not multicast or reserved.</summary>
    public static bool IsUnicast(uint address)
    {
        var first = address >> 24;
        return first is >= 1 and <= 223 && first != 127;
    }
}
