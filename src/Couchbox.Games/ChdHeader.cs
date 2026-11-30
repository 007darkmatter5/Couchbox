using System.Buffers.Binary;
using System.Text;

namespace Couchbox.Games;

/// <summary>
/// CHD v5 header only. The scan never reads the hunk map, so a disc image
/// is identified from the logical SHA-1 (and a SERIAL line in metadata).
/// </summary>
static class ChdHeader
{
    public static ChdInfo? Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length < 124)
            {
                return null;
            }

            var header = new byte[124];
            stream.ReadExactly(header);
            if (!header.AsSpan(0, 8).SequenceEqual("MComprHD"u8))
            {
                return null;
            }

            var length = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8));
            var version = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(12));
            if (version != 5 || length < 124)
            {
                return null;
            }

            var sha1 = Convert.ToHexString(header.AsSpan(64, 20)).ToLowerInvariant();
            var raw = Convert.ToHexString(header.AsSpan(84, 20)).ToLowerInvariant();
            var meta = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(48));
            return new ChdInfo(sha1, raw, ReadSerial(stream, meta));
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static string? ReadSerial(Stream stream, ulong metaOffset)
    {
        if (metaOffset < 124 || metaOffset >= (ulong)stream.Length)
        {
            return null;
        }

        stream.Position = (long)metaOffset;
        for (var guard = 0; guard < 32; guard++)
        {
            var prefix = new byte[16];
            if (stream.Read(prefix) != 16)
            {
                return null;
            }

            var size = (prefix[4] << 16) | (prefix[5] << 8) | prefix[6];
            var next = BinaryPrimitives.ReadUInt64BigEndian(prefix.AsSpan(8));
            if (stream.Position + size > stream.Length)
            {
                return null;
            }

            var data = new byte[size];
            stream.ReadExactly(data);
            var text = Encoding.ASCII.GetString(data);
            var at = text.IndexOf("SERIAL:", StringComparison.OrdinalIgnoreCase);
            if (at >= 0)
            {
                var serial = text[(at + "SERIAL:".Length)..].Trim();
                var end = serial.IndexOfAny([' ', '\r', '\n', '\0']);
                if (end >= 0)
                {
                    serial = serial[..end];
                }

                if (serial.Length > 0)
                {
                    return serial;
                }
            }

            if (next == 0 || next >= (ulong)stream.Length)
            {
                return null;
            }

            stream.Position = (long)next;
        }

        return null;
    }
}

sealed record ChdInfo(string Sha1, string RawSha1, string? Serial);
