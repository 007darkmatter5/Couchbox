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
    /// <summary>The most one file is read into memory, to compute a CRC32 without a header.</summary>
    public const int MaxBytes = 32 * 1024 * 1024;

    public Identity Identify(Candidate c)
    {
        var system = c.System;
        var list = system is null ? null : GameLists.For(system.Id);
        if (system is null || list is null)
        {
            return new Identity(IdentityKind.None, null, null, 0, null);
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
                    hit = Pick(list.FindContent(Crc32Util.Of(view.Span), view.Length), c);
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
