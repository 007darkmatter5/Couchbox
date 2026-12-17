using System.IO.Compression;
using SharpCompress.Archives.SevenZip;

namespace Couchbox.Launcher.Apps;

public sealed record ConvertResult(bool Ok, string? Why, long Size, string? Crc, string? PartialPath);

/// <summary>
/// Makes a .zip from a .7z (design 6.8). The zip is written as a hidden partial next to its final place, every inner file
/// is read back and its CRC32 and size compared with what the .7z says, and only then is the partial renamed (never
/// over anything). The .7z is never touched here, and the partial is never deleted: on failure it is handed back so it
/// can go to Needs attention. One inner file is streamed at a time, so memory stays small on a Pi.
/// </summary>
public static class TidyConverter
{
    public const string PartialSuffix = ".couchbox-partial";

    public static ConvertResult Convert(string sevenZip, string zipFinal, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(zipFinal)!;
        var partial = Path.Combine(dir, "." + Path.GetFileName(zipFinal) + PartialSuffix);
        var expected = new Dictionary<string, (long Size, uint Crc)>(StringComparer.Ordinal);
        try
        {
            using (var input = new FileStream(sevenZip, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var archive = SevenZipArchive.Open(input))
            {
                foreach (var e in archive.Entries.Where(e => !e.IsDirectory))
                {
                    if (e.IsEncrypted)
                    {
                        return new ConvertResult(false, "locked", 0, null, null);
                    }

                    expected[Normalize(e.Key)] = (e.Size, (uint)e.Crc);
                }

                if (expected.Count == 0)
                {
                    return new ConvertResult(false, "empty", 0, null, null);
                }

                // CreateNew: a partial that is already there is somebody else's and is not touched.
                using var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    using var reader = archive.ExtractAllEntries();
                    while (reader.MoveToNextEntry())
                    {
                        ct.ThrowIfCancellationRequested();
                        if (reader.Entry.IsDirectory)
                        {
                            continue;
                        }

                        var entry = zip.CreateEntry(Normalize(reader.Entry.Key), CompressionLevel.Optimal);
                        using var to = entry.Open();
                        using var from = reader.OpenEntryStream();
                        from.CopyTo(to);
                    }
                }

                output.Flush(true);
            }

            var check = Verify(partial, expected);
            if (check is not null)
            {
                return new ConvertResult(false, check, 0, null, partial);
            }

            switch (NoOverwrite.Move(partial, zipFinal))
            {
                case MoveResult.Moved:
                    break;
                case MoveResult.TargetExists:
                    return new ConvertResult(false, "exists", 0, null, partial);
                default:
                    return new ConvertResult(false, "failed", 0, null, partial);
            }

            using var done = new FileStream(zipFinal, FileMode.Open, FileAccess.Read, FileShare.Read);
            return new ConvertResult(true, null, done.Length, GameArtFiles.Crc32Hex(done), null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return new ConvertResult(false, "failed", 0, null, File.Exists(partial) ? partial : null);
        }
    }

    /// <summary>True when the file the archive step makes is a .zip (a converted .7z); false when it is a GameCube disc image taken out of the archive.</summary>
    public static bool IsZipTarget(string path) => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Takes the one GameCube disc image out of a .zip or .7z (standalone Dolphin cannot open an archive). Same safety as <see cref="Convert"/>: written
    /// as a hidden partial next to its final place, its size and CRC32 checked against what the archive says, then renamed, never over anything. The
    /// archive is not touched. The data is streamed through a small buffer, so a multi-gigabyte disc never sits in memory. The final name's extension
    /// is the disc file's; anything else in the archive (a readme, a picture) is left alone.
    /// </summary>
    public static ConvertResult ExtractDisc(string archivePath, string finalPath, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(finalPath)!;
        var partial = Path.Combine(dir, "." + Path.GetFileName(finalPath) + PartialSuffix);
        try
        {
            using var input = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var sevenZip = archivePath.EndsWith(".7z", StringComparison.OrdinalIgnoreCase);
            using var zip = sevenZip ? null : new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
            using var seven = sevenZip ? SevenZipArchive.Open(input) : null;
            long size;
            uint expectedCrc;
            Func<Stream> open;
            if (sevenZip)
            {
                var discs = seven!.Entries.Where(e => !e.IsDirectory && GameCubeSystems.IsDiscFile(e.Key ?? "")).ToList();
                if (discs.Count != 1)
                {
                    return new ConvertResult(false, discs.Count == 0 ? "empty" : "several", 0, null, null);
                }

                if (discs[0].IsEncrypted)
                {
                    return new ConvertResult(false, "locked", 0, null, null);
                }

                size = discs[0].Size;
                expectedCrc = (uint)discs[0].Crc;
                var entry = discs[0];
                open = () => entry.OpenEntryStream();
            }
            else
            {
                var discs = zip!.Entries.Where(e => !e.FullName.EndsWith('/') && GameCubeSystems.IsDiscFile(e.FullName)).ToList();
                if (discs.Count != 1)
                {
                    return new ConvertResult(false, discs.Count == 0 ? "empty" : "several", 0, null, null);
                }

                size = discs[0].Length;
                expectedCrc = discs[0].Crc32;
                var entry = discs[0];
                open = () => entry.Open();
            }

            uint crc = 0xFFFFFFFFu;
            long written = 0;
            // CreateNew: a partial that is already there is somebody else's and is not touched.
            using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                using var from = open();
                var buffer = new byte[1024 * 1024];
                int n;
                while ((n = from.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, n);
                    crc = Crc32Util.Update(crc, buffer.AsSpan(0, n));
                    written += n;
                }

                output.Flush(true);
            }

            crc = ~crc;
            if (written != size || new FileInfo(partial).Length != size)
            {
                return new ConvertResult(false, "size", 0, null, partial);
            }

            // A zero CRC32 in the table of contents means "not given" (the same rule the library scan uses).
            if (expectedCrc != 0 && crc != expectedCrc)
            {
                return new ConvertResult(false, "crc", 0, null, partial);
            }

            switch (NoOverwrite.Move(partial, finalPath))
            {
                case MoveResult.Moved:
                    return new ConvertResult(true, null, written, Crc32Util.Hex(crc), null);
                case MoveResult.TargetExists:
                    return new ConvertResult(false, "exists", 0, null, partial);
                default:
                    return new ConvertResult(false, "failed", 0, null, partial);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return new ConvertResult(false, "failed", 0, null, File.Exists(partial) ? partial : null);
        }
    }

    /// <summary>Is this disc file exactly what the one disc image inside the archive holds (size and CRC32 read back from disk)? For an interrupted run.</summary>
    public static bool DiscMatchesArchive(string archivePath, string disc)
    {
        try
        {
            using var input = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            long size;
            uint crc;
            if (archivePath.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
            {
                using var seven = SevenZipArchive.Open(input);
                var e = seven.Entries.Single(e => !e.IsDirectory && GameCubeSystems.IsDiscFile(e.Key ?? ""));
                (size, crc) = (e.Size, (uint)e.Crc);
            }
            else
            {
                using var zip = new ZipArchive(input, ZipArchiveMode.Read);
                var e = zip.Entries.Single(e => !e.FullName.EndsWith('/') && GameCubeSystems.IsDiscFile(e.FullName));
                (size, crc) = (e.Length, e.Crc32);
            }

            return FileFingerprint(disc) is { } fp && fp.Size == size && (crc == 0 || string.Equals(fp.Crc, Crc32Util.Hex(crc), StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string Normalize(string? key)
    {
        var name = (key ?? "").Replace('\\', '/');
        while (name.StartsWith("./", StringComparison.Ordinal))
        {
            name = name[2..];
        }

        return name.TrimStart('/');
    }

    /// <summary>Null when the closed zip, read again from the start, has exactly the files, sizes and CRC32s the .7z gave.</summary>
    private static string? Verify(string zipPath, Dictionary<string, (long Size, uint Crc)> expected)
    {
        using var stream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var files = zip.Entries.Where(e => !e.FullName.EndsWith('/')).ToList();
        if (files.Count != expected.Count)
        {
            return "count";
        }

        foreach (var e in files)
        {
            if (!expected.TryGetValue(e.FullName, out var want) || e.Length != want.Size)
            {
                return "size";
            }

            // Read every byte back: the stored CRC32 alone would only say what was written, not that it can be read.
            uint crc;
            using (var s = e.Open())
            {
                crc = Crc32Stream(s);
            }

            if (crc != want.Crc)
            {
                return "crc";
            }
        }

        return null;
    }

    private static uint Crc32Stream(Stream s) => System.Convert.ToUInt32(GameArtFiles.Crc32Hex(s), 16);

    /// <summary>The CRC32 of a whole file as 8 hex digits, and its size; null if it can't be read.</summary>
    public static (long Size, string Crc)? FileFingerprint(string path)
    {
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return (s.Length, GameArtFiles.Crc32Hex(s));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
