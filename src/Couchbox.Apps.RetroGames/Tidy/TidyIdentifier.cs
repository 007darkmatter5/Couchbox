using System.IO.Compression;
using SharpCompress.Archives.SevenZip;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// Works out which game a cartridge file is (design section 4): a game a person named wins; else the content (size and
/// CRC32, also without a NES or SNES copier header, also streamed out of a zip or 7z when its table of contents
/// doesn't match); else the name. Nothing is written to disk and no more than <see cref="MaxBytes"/> is read per file.
/// </summary>
public sealed class TidyIdentifier(IdentifiedStore identified)
{
    /// <summary>The most one NES or SNES file is read into memory, to compute a CRC32 without a header. Nintendo 64 files (up to 64 MB) are streamed instead and have no limit.</summary>
    public const int MaxBytes = 32 * 1024 * 1024;

    public Identity Identify(Candidate c)
    {
        return WithStrip(c, IdentifyContent(c));
    }

    /// <summary>Marks a sure SNES identity whose file has a copier header (see <see cref="SnesHeader"/>); anything else comes back as it was.</summary>
    public static Identity WithStrip(Candidate c, Identity id)
    {
        if (c.System?.Id != "snes" || !id.Sure || !SnesHeader.SizeFits(id.Size) || id.Size > MaxBytes)
        {
            return id;
        }

        // A SNES dump with a 512-byte copier header is recognised (matching above already looked past it) and marked, so it is stored without it.
        if (c.IsArchive && (c.InnerName is null || !SnesHeader.IsRomName(c.InnerName)))
        {
            return id;
        }

        var bytes = c.IsArchive ? ReadInner(c) : ReadFile(c.Full);
        if (bytes is null || !SnesHeader.IsCopierHeadered(bytes))
        {
            return id;
        }

        return id with { StripHeader = true, CleanCrc = Crc32Util.Hex(Crc32Util.Of(bytes.AsSpan(SnesHeader.CopierSize))) };
    }

    private Identity IdentifyContent(Candidate c)
    {
        var system = c.System;
        var list = system is null ? null : GameLists.For(system.Id);
        if (system is null || list is null)
        {
            return new Identity(IdentityKind.None, null, null, 0, null);
        }

        if (system.Id == GameCubeSystems.Id)
        {
            return IdentifyDisc(c, list);
        }

        if (system.Id == "n64")
        {
            return IdentifyN64(c, list);
        }

        byte[]? bytes = null;
        long size;
        string? crc;
        if (c.IsArchive)
        {
            size = c.InnerSize;
            crc = c.InnerCrc;
            if (crc is null)
            {
                bytes = ReadInner(c);
                crc = bytes is null ? null : Crc32Util.Hex(Crc32Util.Of(bytes));
            }
        }
        else
        {
            bytes = c.Length <= MaxBytes ? ReadFile(c.Full) : null;
            size = bytes?.Length ?? c.Length;
            crc = bytes is null ? null : Crc32Util.Hex(Crc32Util.Of(bytes));
        }

        if (crc is not null && identified.Find(size, crc) is { } named)
        {
            return new Identity(IdentityKind.User, named.System, named.Name, size, crc);
        }

        if (crc is not null)
        {
            var hit = Pick(list.FindContent(Convert.ToUInt32(crc, 16), size), c);
            if (hit is not null)
            {
                return new Identity(IdentityKind.Content, system.Id, hit, size, crc);
            }

            // The list may hold the game with or without its header: try the other form of the data.
            if (size <= MaxBytes && HeaderCouldDiffer(system.Id, size))
            {
                bytes ??= c.IsArchive ? ReadInner(c) : ReadFile(c.Full);
                if (bytes is not null && HeaderlessView(system.Id, bytes) is { } view)
                {
                    var viewCrc = Crc32Util.Of(view.Span);

                    // A game a person named is kept by the content as it was then: with or without the header.
                    if (identified.Find(view.Length, Crc32Util.Hex(viewCrc)) is { } viewNamed)
                    {
                        return new Identity(IdentityKind.User, viewNamed.System, viewNamed.Name, size, crc);
                    }

                    hit = Pick(list.FindContent(viewCrc, view.Length), c);
                    if (hit is not null)
                    {
                        return new Identity(IdentityKind.Content, system.Id, hit, size, crc);
                    }
                }
            }
        }

        var byName = list.FindExactName(c.FileBase);
        if (byName is not null)
        {
            return new Identity(IdentityKind.NameOnly, system.Id, byName, size, crc);
        }

        var titled = list.FindTitle(c.FileBase);
        return titled.Count switch
        {
            1 => new Identity(IdentityKind.NameOnly, system.Id, titled[0], size, crc),
            > 1 => new Identity(IdentityKind.Several, system.Id, null, size, crc),
            _ => new Identity(IdentityKind.None, system.Id, null, size, crc),
        };
    }

    // ---- Nintendo 64: streamed, in any of the three byte orders ----

    private Identity IdentifyN64(Candidate c, GameList list)
    {
        var size = c.IsArchive ? c.InnerSize : c.Length;
        var crc = c.IsArchive ? c.InnerCrc : null;
        string? big = null;

        // An archive's table of contents already gives the stored file's CRC32: often that alone is the list's .z64 or .v64 entry.
        if (crc is null || list.FindContent(Convert.ToUInt32(crc, 16), size).Count == 0)
        {
            var hashed = c.IsArchive ? WithInner(c, s => HashN64(s)) : WithFile(c.Full, s => HashN64(s));
            if (hashed is not null)
            {
                size = hashed.Value.Size;
                crc = hashed.Value.Raw;
                big = hashed.Value.BigEndian;
            }
        }

        if (crc is not null && identified.Find(size, crc) is { } named)
        {
            return new Identity(IdentityKind.User, named.System, named.Name, size, crc);
        }

        if (crc is not null)
        {
            var hit = Pick(list.FindContent(Convert.ToUInt32(crc, 16), size), c);
            if (hit is null && big is not null)
            {
                hit = Pick(list.FindContent(Convert.ToUInt32(big, 16), size), c);
            }

            if (hit is not null)
            {
                return new Identity(IdentityKind.Content, "n64", hit, size, crc);
            }
        }

        return ByName(c, list, "n64", size, crc);
    }

    /// <summary>The CRC32 of a Nintendo 64 file as it is stored and, when it is stored as .v64 or .n64, as .z64 (the order the list's main entry is in). One pass, one small buffer.</summary>
    public static (long Size, string Raw, string? BigEndian)? HashN64(Stream stream)
    {
        var buffer = new byte[1024 * 1024];
        var raw = 0xFFFFFFFFu;
        var big = 0xFFFFFFFFu;
        string? order = null;
        var first = true;
        long total = 0;
        while (true)
        {
            var read = FillBuffer(stream, buffer);
            if (read == 0)
            {
                break;
            }

            if (first)
            {
                order = N64Rom.ByteOrder(buffer.AsSpan(0, read));
                first = false;
            }

            total += read;
            raw = Crc32Util.Update(raw, buffer.AsSpan(0, read));
            if (order is "v64" or "n64")
            {
                var swap = order == "v64" ? 2 : 4;
                var whole = read - read % swap;
                for (var i = 0; i < whole; i += swap)
                {
                    Array.Reverse(buffer, i, swap);
                }

                big = Crc32Util.Update(big, buffer.AsSpan(0, read));
            }
        }

        if (first)
        {
            return null;
        }

        return (total, Crc32Util.Hex(~raw), order is "v64" or "n64" ? Crc32Util.Hex(~big) : null);
    }

    private static int FillBuffer(Stream stream, byte[] buffer)
    {
        var filled = 0;
        while (filled < buffer.Length)
        {
            var n = stream.Read(buffer, filled, buffer.Length - filled);
            if (n <= 0)
            {
                break;
            }

            filled += n;
        }

        return filled;
    }

    // ---- GameCube: a disc is too big to read; the header says it is one and the name says which ----

    private Identity IdentifyDisc(Candidate c, GameList list)
    {
        var size = c.IsArchive ? c.InnerSize : c.Length;
        var ext = Path.GetExtension(c.IsArchive ? c.InnerName ?? "" : c.Name);
        var head = c.IsArchive ? WithInner(c, s => ReadHead(s, 0x60)) : WithFile(c.Full, s => ReadHead(s, 0x60));
        if (head is null || !DiscHeaderOk(ext, head))
        {
            return new Identity(IdentityKind.None, GameCubeSystems.Id, null, size, null);
        }

        // The disc's own name first (inside an archive), then the file's: an exact list name, else a title only one game has.
        var names = new List<string>();
        if (c.IsArchive && c.InnerBase is { Length: > 0 } inner)
        {
            names.Add(inner);
        }

        names.Add(c.FileBase);
        var found = names.Select(list.FindExactName).FirstOrDefault(n => n is not null)
            ?? names.Select(n => list.FindTitle(n)).Where(t => t.Count == 1).Select(t => t[0]).FirstOrDefault()
            ?? names[0];
        return new Identity(IdentityKind.Disc, GameCubeSystems.Id, found, size, null);
    }

    /// <summary>Is this the start of a GameCube disc in the file type its extension says? Wii discs and other .iso files are not.</summary>
    public static bool DiscHeaderOk(string ext, byte[] head)
    {
        bool At(int offset, params byte[] bytes) => head.Length >= offset + bytes.Length && head.AsSpan(offset, bytes.Length).SequenceEqual(bytes);
        switch (ext.ToLowerInvariant())
        {
            case ".iso":
                return At(0x1C, 0xC2, 0x33, 0x9F, 0x3D);
            case ".rvz":
                return At(0, (byte)'R', (byte)'V', (byte)'Z', 0x01);
            case ".gcz":
                return At(0, 0x01, 0xC0, 0x0B, 0xB1);
            case ".ciso":
                return At(0, (byte)'C', (byte)'I', (byte)'S', (byte)'O');
            default:
                return false;
        }
    }

    private static byte[]? ReadHead(Stream s, int count)
    {
        var b = new byte[count];
        var n = FillBuffer(s, b);
        return n == 0 ? null : b[..n];
    }

    private Identity ByName(Candidate c, GameList list, string systemId, long size, string? crc)
    {
        var byName = list.FindExactName(c.FileBase);
        if (byName is not null)
        {
            return new Identity(IdentityKind.NameOnly, systemId, byName, size, crc);
        }

        var titled = list.FindTitle(c.FileBase);
        return titled.Count switch
        {
            1 => new Identity(IdentityKind.NameOnly, systemId, titled[0], size, crc),
            > 1 => new Identity(IdentityKind.Several, systemId, null, size, crc),
            _ => new Identity(IdentityKind.None, systemId, null, size, crc),
        };
    }

    private static T? WithFile<T>(string path, Func<Stream, T?> use) where T : struct
    {
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
            return use(s);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static T? WithFile<T>(string path, Func<Stream, T?> use) where T : class
    {
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
            return use(s);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Streams the one game file inside an archive to <paramref name="use"/> (never to disk, never whole into memory). Null if it can't be read.</summary>
    public static T? WithInner<T>(Candidate c, Func<Stream, T?> use) where T : struct
    {
        T? result = null;
        OpenInner(c, s => result = use(s));
        return result;
    }

    public static T? WithInner<T>(Candidate c, Func<Stream, T?> use) where T : class
    {
        T? result = null;
        OpenInner(c, s => result = use(s));
        return result;
    }

    private static void OpenInner(Candidate c, Action<Stream> use)
    {
        if (c.InnerName is null)
        {
            return;
        }

        try
        {
            using var file = new FileStream(c.Full, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (c.IsSevenZip)
            {
                using var archive = SevenZipArchive.Open(file);
                var entry = archive.Entries.FirstOrDefault(e => !e.IsDirectory && (e.Key ?? "").Replace('\\', '/') == c.InnerName);
                if (entry is not null)
                {
                    using var s = entry.OpenEntryStream();
                    use(s);
                }
            }
            else
            {
                using var zip = new ZipArchive(file, ZipArchiveMode.Read);
                var entry = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/') == c.InnerName);
                if (entry is not null)
                {
                    using var s = entry.Open();
                    use(s);
                }
            }
        }
        catch (Exception)
        {
            // Unreadable: the caller sees nothing.
        }
    }

    // Several names for one content is not expected; the one the file's own name says, else the first, keeps it steady.
    private static string? Pick(IReadOnlyList<string> names, Candidate c) =>
        names.Count == 0
            ? null
            : names.FirstOrDefault(n => string.Equals(n, c.FileBase, StringComparison.OrdinalIgnoreCase)) ?? names.OrderBy(n => n, StringComparer.Ordinal).First();

    private static bool HeaderCouldDiffer(string systemId, long size) =>
        systemId == "nes" || (systemId == "snes" && size % 1024 == 512);

    private static ReadOnlyMemory<byte>? HeaderlessView(string systemId, byte[] bytes)
    {
        if (systemId == "nes" && bytes.Length > 16 && bytes[0] == 'N' && bytes[1] == 'E' && bytes[2] == 'S' && bytes[3] == 0x1A)
        {
            return bytes.AsMemory(16);
        }

        return systemId == "snes" && bytes.Length > 512 && bytes.Length % 1024 == 512 ? bytes.AsMemory(512) : null;
    }

    private static byte[]? ReadFile(string path)
    {
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The one game file inside an archive, streamed into memory (never to disk). Null if it is too big or can't be read.</summary>
    public static byte[]? ReadInner(Candidate c)
    {
        if (c.InnerName is null || c.InnerSize > MaxBytes)
        {
            return null;
        }

        try
        {
            using var file = new FileStream(c.Full, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var memory = new MemoryStream();
            if (c.IsSevenZip)
            {
                using var archive = SevenZipArchive.Open(file);
                var entry = archive.Entries.FirstOrDefault(e => !e.IsDirectory && (e.Key ?? "").Replace('\\', '/') == c.InnerName);
                if (entry is null)
                {
                    return null;
                }

                using var s = entry.OpenEntryStream();
                s.CopyTo(memory);
            }
            else
            {
                using var zip = new ZipArchive(file, ZipArchiveMode.Read);
                var entry = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/') == c.InnerName);
                if (entry is null)
                {
                    return null;
                }

                using var s = entry.Open();
                s.CopyTo(memory);
            }

            return memory.Length > MaxBytes ? null : memory.ToArray();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
