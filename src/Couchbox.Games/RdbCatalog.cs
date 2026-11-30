using System.Buffers.Binary;
using System.Text;

namespace Couchbox.Games;

public sealed record RomHit(
    string SystemId,
    string Name,
    string? Region,
    int? Year,
    int? Players,
    string? Genre,
    string? Serial);

/// <summary>
/// Reads libretro .rdb files (RARCHDB header plus MessagePack maps).
/// A CRC is the four-byte big-endian value No-Intro prints in hex.
/// The file name (snes.rdb) is the system id.
/// </summary>
public sealed class RdbCatalog
{
    private readonly Dictionary<uint, RomHit> _byCrc = [];
    private readonly Dictionary<string, RomHit> _bySha1 = new(StringComparer.OrdinalIgnoreCase);

    public static RdbCatalog Load(string directory)
    {
        var catalog = new RdbCatalog();
        if (!Directory.Exists(directory))
        {
            return catalog;
        }

        foreach (var path in Directory.EnumerateFiles(directory, "*.rdb").OrderBy(path => path, StringComparer.Ordinal))
        {
            var systemId = Path.GetFileNameWithoutExtension(path);
            try
            {
                catalog.ReadFile(path, systemId);
            }
            catch (InvalidDataException)
            {
                // A bad database file must not fail the scan.
            }
            catch (EndOfStreamException)
            {
            }
        }

        return catalog;
    }

    public RomHit? ByCrc(uint crc) => _byCrc.TryGetValue(crc, out var hit) ? hit : null;

    public RomHit? BySha1(string hex) =>
        hex.Length > 0 && _bySha1.TryGetValue(hex, out var hit) ? hit : null;

    internal static void Write(string path, IReadOnlyList<RdbEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        stream.Write("RARCHDB\0"u8);
        stream.Write(new byte[8]);
        foreach (var entry in entries)
        {
            WriteEntry(stream, entry);
        }

        var end = stream.Position;
        stream.Position = 8;
        Span<byte> offset = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(offset, (ulong)end);
        stream.Write(offset);
    }

    private void ReadFile(string path, string systemId)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 16 || !bytes.AsSpan(0, 7).SequenceEqual("RARCHDB"u8))
        {
            throw new InvalidDataException(path);
        }

        var metadata = BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(8));
        var stop = metadata == 0 || metadata > (ulong)bytes.Length ? bytes.Length : (int)metadata;
        if (stop < 16)
        {
            stop = bytes.Length;
        }

        var cursor = 16;
        while (cursor < stop)
        {
            if (!TryReadMap(bytes, ref cursor, out var map))
            {
                break;
            }

            Remember(systemId, map);
        }
    }

    private void Remember(string systemId, Dictionary<string, Mp> map)
    {
        if (!map.TryGetValue("name", out var nameValue) || nameValue is not MpText name || name.Text.Length == 0)
        {
            return;
        }

        var (_, _, region, _) = Names.FromCanonical(name.Text);
        var hit = new RomHit(
            systemId,
            name.Text,
            region,
            IntOf(map, "releaseyear"),
            IntOf(map, "users"),
            TextOf(map, "genre"),
            TextOf(map, "serial"));

        if (map.TryGetValue("crc", out var crcValue) && crcValue is MpBytes crc && crc.Data.Length == 4)
        {
            _byCrc[BinaryPrimitives.ReadUInt32BigEndian(crc.Data)] = hit;
        }

        if (map.TryGetValue("sha1", out var shaValue) && shaValue is MpBytes sha && sha.Data.Length == 20)
        {
            _bySha1[Convert.ToHexString(sha.Data).ToLowerInvariant()] = hit;
        }
    }

    private static int? IntOf(Dictionary<string, Mp> map, string key) =>
        map.TryGetValue(key, out var value) && value is MpInt number ? (int)number.Value : null;

    private static string? TextOf(Dictionary<string, Mp> map, string key) =>
        map.TryGetValue(key, out var value) && value is MpText text && text.Text.Length > 0 ? text.Text : null;

    private static void WriteEntry(Stream stream, RdbEntry entry)
    {
        var fields = new List<(string Key, Action<Stream> Write)> { ("name", s => WriteString(s, entry.Name)) };
        if (entry.Crc is uint crc)
        {
            fields.Add(("crc", s => WriteBin(s, U32(crc))));
        }

        if (entry.Sha1 is { Length: 20 } sha)
        {
            fields.Add(("sha1", s => WriteBin(s, sha)));
        }

        if (!string.IsNullOrEmpty(entry.Serial))
        {
            fields.Add(("serial", s => WriteString(s, entry.Serial)));
        }

        if (entry.Year is int year)
        {
            fields.Add(("releaseyear", s => WriteUint(s, (ulong)year)));
        }

        if (entry.Players is int players)
        {
            fields.Add(("users", s => WriteUint(s, (ulong)players)));
        }

        if (!string.IsNullOrEmpty(entry.Genre))
        {
            fields.Add(("genre", s => WriteString(s, entry.Genre)));
        }

        if (fields.Count < 16)
        {
            stream.WriteByte((byte)(0x80 | fields.Count));
        }
        else
        {
            stream.WriteByte(0xde);
            Span<byte> len = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(len, (ushort)fields.Count);
            stream.Write(len);
        }

        foreach (var (key, write) in fields)
        {
            WriteString(stream, key);
            write(stream);
        }
    }

    private static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static void WriteString(Stream stream, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length < 32)
        {
            stream.WriteByte((byte)(0xa0 | bytes.Length));
        }
        else if (bytes.Length <= 255)
        {
            stream.WriteByte(0xd9);
            stream.WriteByte((byte)bytes.Length);
        }
        else
        {
            stream.WriteByte(0xda);
            Span<byte> len = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(len, (ushort)bytes.Length);
            stream.Write(len);
        }

        stream.Write(bytes);
    }

    private static void WriteBin(Stream stream, byte[] data)
    {
        if (data.Length <= 255)
        {
            stream.WriteByte(0xc4);
            stream.WriteByte((byte)data.Length);
        }
        else
        {
            stream.WriteByte(0xc5);
            Span<byte> len = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(len, (ushort)data.Length);
            stream.Write(len);
        }

        stream.Write(data);
    }

    private static void WriteUint(Stream stream, ulong value)
    {
        if (value <= 0x7f)
        {
            stream.WriteByte((byte)value);
            return;
        }

        if (value <= 0xff)
        {
            stream.WriteByte(0xcc);
            stream.WriteByte((byte)value);
            return;
        }

        if (value <= 0xffff)
        {
            stream.WriteByte(0xcd);
            Span<byte> bytes = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)value);
            stream.Write(bytes);
            return;
        }

        stream.WriteByte(0xce);
        Span<byte> wide = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(wide, (uint)value);
        stream.Write(wide);
    }

    private static bool TryReadMap(byte[] bytes, ref int cursor, out Dictionary<string, Mp> map)
    {
        map = [];
        if (cursor >= bytes.Length)
        {
            return false;
        }

        var marker = bytes[cursor];
        int count;
        if ((marker & 0xf0) == 0x80)
        {
            count = marker & 0x0f;
            cursor++;
        }
        else if (marker == 0xde)
        {
            cursor++;
            count = ReadU16(bytes, ref cursor);
        }
        else if (marker == 0xdf)
        {
            cursor++;
            count = (int)ReadU32(bytes, ref cursor);
        }
        else
        {
            return false;
        }

        for (var i = 0; i < count; i++)
        {
            var key = ReadValue(bytes, ref cursor);
            var value = ReadValue(bytes, ref cursor);
            if (key is MpText text)
            {
                map[text.Text] = value;
            }
        }

        return true;
    }

    private static Mp ReadValue(byte[] bytes, ref int cursor)
    {
        if (cursor >= bytes.Length)
        {
            throw new EndOfStreamException();
        }

        var marker = bytes[cursor++];
        if (marker <= 0x7f)
        {
            return new MpInt(marker);
        }

        if ((marker & 0xf0) == 0x80 || marker is 0xde or 0xdf)
        {
            cursor--;
            if (!TryReadMap(bytes, ref cursor, out var nested))
            {
                throw new InvalidDataException("map");
            }

            return new MpMap(nested);
        }

        if ((marker & 0xf0) == 0x90)
        {
            SkipValues(bytes, ref cursor, marker & 0x0f);
            return new MpSkip();
        }

        if ((marker & 0xe0) == 0xa0)
        {
            return new MpText(ReadText(bytes, ref cursor, marker & 0x1f));
        }

        return marker switch
        {
            0xc0 => new MpSkip(),
            0xc2 or 0xc3 => new MpSkip(),
            0xc4 => new MpBytes(ReadRaw(bytes, ref cursor, bytes[cursor++])),
            0xc5 => new MpBytes(ReadRaw(bytes, ref cursor, ReadU16(bytes, ref cursor))),
            0xc6 => new MpBytes(ReadRaw(bytes, ref cursor, (int)ReadU32(bytes, ref cursor))),
            0xcc => new MpInt(bytes[cursor++]),
            0xcd => new MpInt(ReadU16(bytes, ref cursor)),
            0xce => new MpInt(ReadU32(bytes, ref cursor)),
            0xcf => new MpInt((long)ReadU64(bytes, ref cursor)),
            0xd0 => new MpInt((sbyte)bytes[cursor++]),
            0xd1 => new MpInt((short)ReadU16(bytes, ref cursor)),
            0xd2 => new MpInt(ReadU32(bytes, ref cursor)),
            0xd9 => new MpText(ReadText(bytes, ref cursor, bytes[cursor++])),
            0xda => new MpText(ReadText(bytes, ref cursor, ReadU16(bytes, ref cursor))),
            0xdb => new MpText(ReadText(bytes, ref cursor, (int)ReadU32(bytes, ref cursor))),
            0xdc => SkipCounted(bytes, ref cursor, ReadU16(bytes, ref cursor)),
            0xdd => SkipCounted(bytes, ref cursor, (int)ReadU32(bytes, ref cursor)),
            _ when marker >= 0xe0 => new MpInt((sbyte)marker),
            _ => throw new InvalidDataException($"msgpack {marker:x2}"),
        };
    }

    private static Mp SkipCounted(byte[] bytes, ref int cursor, int count)
    {
        SkipValues(bytes, ref cursor, count);
        return new MpSkip();
    }

    private static void SkipValues(byte[] bytes, ref int cursor, int count)
    {
        for (var i = 0; i < count; i++)
        {
            ReadValue(bytes, ref cursor);
        }
    }

    private static string ReadText(byte[] bytes, ref int cursor, int length) =>
        Encoding.UTF8.GetString(ReadRaw(bytes, ref cursor, length));

    private static byte[] ReadRaw(byte[] bytes, ref int cursor, int length)
    {
        if (length < 0 || cursor + length > bytes.Length)
        {
            throw new EndOfStreamException();
        }

        var slice = bytes.AsSpan(cursor, length).ToArray();
        cursor += length;
        return slice;
    }

    private static int ReadU16(byte[] bytes, ref int cursor)
    {
        var value = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(cursor));
        cursor += 2;
        return value;
    }

    private static uint ReadU32(byte[] bytes, ref int cursor)
    {
        var value = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(cursor));
        cursor += 4;
        return value;
    }

    private static ulong ReadU64(byte[] bytes, ref int cursor)
    {
        var value = BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(cursor));
        cursor += 8;
        return value;
    }

    private abstract record Mp;
    private sealed record MpInt(long Value) : Mp;
    private sealed record MpText(string Text) : Mp;
    private sealed record MpBytes(byte[] Data) : Mp;
    private sealed record MpMap(Dictionary<string, Mp> Map) : Mp;
    private sealed record MpSkip : Mp;
}

internal sealed record RdbEntry(
    string Name,
    uint? Crc,
    byte[]? Sha1,
    string? Serial,
    int? Year,
    int? Players,
    string? Genre);
