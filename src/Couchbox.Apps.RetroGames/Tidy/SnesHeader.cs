namespace Couchbox.Launcher.Apps;

/// <summary>
/// Finds the 512-byte copier header (Super Magicom, SWC, UFO) some SNES dumps carry in front of the ROM. Careful by design: a file is
/// only called headered when it has the size such a dump has AND the data after the first 512 bytes has a valid SNES internal header
/// (LoROM at 0x7FC0, HiROM at 0xFFC0 or ExHiROM at 0x40FFC0) AND the data as it is does not itself have one at 0x7FC0 / 0xFFC0.
/// When in doubt the answer is no, and the file is left alone.
/// </summary>
public static class SnesHeader
{
    public const int CopierSize = 512;

    /// <summary>The smallest file worth looking at: the header plus a 32 KB ROM.</summary>
    public const int MinSize = CopierSize + 0x8000;

    private static readonly int[] Locations = [0x7FC0, 0xFFC0, 0x40FFC0];

    /// <summary>Could a file of this size be a ROM with a copier header? (Cheap; decides whether to read the file at all.)</summary>
    public static bool SizeFits(long size) => size >= MinSize && size % 1024 == CopierSize;

    /// <summary>True only when <paramref name="data"/> is a copier header followed by a ROM that has a valid internal header, and is not a valid ROM as it stands.</summary>
    public static bool IsCopierHeadered(ReadOnlySpan<byte> data)
    {
        if (!SizeFits(data.Length))
        {
            return false;
        }

        // A clean ROM of an unusual size must never be cut.
        if (HasValidHeader(data, 0, onlyLowAndHigh: true))
        {
            return false;
        }

        return HasValidHeader(data, CopierSize, onlyLowAndHigh: false);
    }

    /// <summary>Is there a valid internal header at one of the standard places, counted from <paramref name="start"/>?</summary>
    public static bool HasValidHeader(ReadOnlySpan<byte> data, int start, bool onlyLowAndHigh)
    {
        for (var i = 0; i < Locations.Length; i++)
        {
            if (onlyLowAndHigh && i == 2)
            {
                break;
            }

            var at = (long)start + Locations[i];
            if (at + 32 > data.Length)
            {
                continue;
            }

            if (ValidAt(data.Slice((int)at, 32), i))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The 32 bytes from the title on: title(21) map(1) type(1) romsize(1) sramsize(1) region(1) dev(1) version(1) complement(2) checksum(2).</summary>
    private static bool ValidAt(ReadOnlySpan<byte> h, int location)
    {
        var complement = h[28] | (h[29] << 8);
        var checksum = h[30] | (h[31] << 8);
        if (checksum == 0 || (checksum ^ complement) != 0xFFFF)
        {
            return false;
        }

        // Title: JIS/ASCII text, padded with spaces. Allow a few odd bytes, no more.
        var odd = 0;
        for (var i = 0; i < 21; i++)
        {
            var b = h[i];
            if (!((b >= 0x20 && b <= 0x7E) || (b >= 0xA1 && b <= 0xDF)))
            {
                odd++;
            }
        }

        if (odd > 2)
        {
            return false;
        }

        var map = h[21];
        if ((map & 0xE0) != 0x20)
        {
            return false;
        }

        var kind = map & 0x0F;
        var fits = location switch
        {
            0 => kind is 0 or 2 or 3 or 5,       // LoROM (also SA-1 and Super FX), a few odd dumps say 5
            1 => kind is 1 or 3 or 5 or 10,      // HiROM (SPC7110 is 0x3A)
            _ => kind is 5 or 1,                 // ExHiROM
        };
        if (!fits)
        {
            return false;
        }

        // ROM size is 2^n KB: 256 KB to 8 MB are real, a little either side is allowed. SRAM size likewise; region is 0..0x14.
        return h[23] is >= 0x05 and <= 0x0E && h[24] <= 0x0C && h[25] <= 0x14;
    }

    // ---- reading ----

    /// <summary>Reads a stream whose length is known and decides, reading no more than <see cref="TidyIdentifier.MaxBytes"/>.</summary>
    public static bool IsCopierHeadered(Stream s, long length)
    {
        if (!SizeFits(length) || length > TidyIdentifier.MaxBytes)
        {
            return false;
        }

        var buffer = new byte[length];
        var n = 0;
        while (n < buffer.Length)
        {
            var r = s.Read(buffer, n, buffer.Length - n);
            if (r <= 0)
            {
                break;
            }

            n += r;
        }

        return n == buffer.Length && IsCopierHeadered(buffer);
    }

    /// <summary>The extensions of the files that can hold a SNES ROM.</summary>
    public static bool IsRomName(string name)
    {
        var ext = Path.GetExtension(name);
        return ext.Equals(".smc", StringComparison.OrdinalIgnoreCase) || ext.Equals(".sfc", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The name of a ROM inside an archive once its header is gone: .sfc in place of the copier-era extension.</summary>
    public static string CleanName(string name) => IsRomName(name) ? Path.ChangeExtension(name, ".sfc") : name;
}
