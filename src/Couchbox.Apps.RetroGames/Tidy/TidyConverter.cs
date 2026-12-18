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

    public static ConvertResult Convert(string sevenZip, string zipFinal, CancellationToken ct = default) => Convert(sevenZip, zipFinal, false, ct);

    /// <summary>
    /// With <paramref name="strip"/> the SNES ROM inside, if it has a 512-byte copier header (see <see cref="SnesHeader"/>), is written without it and named .sfc;
    /// everything else is copied as it is. What is checked afterwards is the zip against what the .7z gave, with that one change.
    /// </summary>
    public static ConvertResult Convert(string sevenZip, string zipFinal, bool strip, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(zipFinal)!;
        var partial = Path.Combine(dir, "." + Path.GetFileName(zipFinal) + PartialSuffix);
        var expected = new Dictionary<string, (long Size, uint Crc)>(StringComparer.Ordinal);
        var stripped = 0;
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

                        using var from = reader.OpenEntryStream();
                        stripped += AddEntry(zip, Normalize(reader.Entry.Key), reader.Entry.Size, from, strip, expected);
                    }
                }

                output.Flush(true);
            }

            return Finish(partial, zipFinal, expected, strip && stripped == 0 ? "changed" : null);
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

    /// <summary>
    /// Puts one file into the zip being made. With <paramref name="strip"/> a SNES ROM that has a copier header goes in without it, named .sfc, and
    /// <paramref name="expected"/> is changed to say so. Returns 1 when it did that. Only such a ROM is held in memory (a few MB); anything else is streamed.
    /// </summary>
    private static int AddEntry(ZipArchive zip, string name, long size, Stream from, bool strip, Dictionary<string, (long Size, uint Crc)> expected)
    {
        if (strip && SnesHeader.IsRomName(name) && SnesHeader.SizeFits(size) && size <= TidyIdentifier.MaxBytes)
        {
            var data = new byte[size];
            var n = 0;
            while (n < data.Length)
            {
                var r = from.Read(data, n, data.Length - n);
                if (r <= 0)
                {
                    break;
                }

                n += r;
            }

            if (n == data.Length && SnesHeader.IsCopierHeadered(data))
            {
                var cleanName = SnesHeader.CleanName(name);
                var clean = data.AsSpan(SnesHeader.CopierSize);
                expected.Remove(name);
                expected[cleanName] = (clean.Length, Crc32Util.Of(clean));
                using var to = zip.CreateEntry(cleanName, CompressionLevel.Optimal).Open();
                to.Write(clean);
                return 1;
            }

            // Not headered after all: as it is.
            using var plain = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
            plain.Write(data, 0, n);
            return 0;
        }

        using var copy = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        from.CopyTo(copy);
        return 0;
    }

    /// <summary>Checks the finished partial against what it should hold, then renames it into place, never over anything.</summary>
    private static ConvertResult Finish(string partial, string zipFinal, Dictionary<string, (long Size, uint Crc)> expected, string? fail)
    {
        if (fail is not null)
        {
            return new ConvertResult(false, fail, 0, null, partial);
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

    /// <summary>
    /// Makes a new file from a SNES ROM that has a 512-byte copier header (design: strip on import and tidy-up). A .7z or .zip becomes a .zip holding the clean .sfc;
    /// a plain .smc or .sfc becomes a plain clean file. Same safety as <see cref="Convert(string, string, CancellationToken)"/>: a hidden partial next to its final
    /// place, read back and compared, then renamed, never over anything. The source is not touched.
    /// </summary>
    public static ConvertResult Strip(string source, string finalPath, CancellationToken ct = default)
    {
        if (source.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
        {
            return Convert(source, finalPath, true, ct);
        }

        var dir = Path.GetDirectoryName(finalPath)!;
        var partial = Path.Combine(dir, "." + Path.GetFileName(finalPath) + PartialSuffix);
        try
        {
            if (source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var expected = new Dictionary<string, (long Size, uint Crc)>(StringComparer.Ordinal);
                var stripped = 0;
                using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var from = new ZipArchive(input, ZipArchiveMode.Read))
                {
                    foreach (var e in from.Entries.Where(e => !e.FullName.EndsWith('/')))
                    {
                        expected[Normalize(e.FullName)] = (e.Length, e.Crc32);
                    }

                    if (expected.Count == 0)
                    {
                        return new ConvertResult(false, "empty", 0, null, null);
                    }

                    using var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        foreach (var e in from.Entries.Where(e => !e.FullName.EndsWith('/')))
                        {
                            ct.ThrowIfCancellationRequested();
                            using var s = e.Open();
                            stripped += AddEntry(zip, Normalize(e.FullName), e.Length, s, true, expected);
                        }
                    }

                    output.Flush(true);
                }

                return Finish(partial, finalPath, expected, stripped == 0 ? "changed" : null);
            }

            // A plain ROM file.
            var length = new FileInfo(source).Length;
            if (!SnesHeader.SizeFits(length) || length > TidyIdentifier.MaxBytes)
            {
                return new ConvertResult(false, "changed", 0, null, null);
            }

            var data = File.ReadAllBytes(source);
            if (!SnesHeader.IsCopierHeadered(data))
            {
                return new ConvertResult(false, "changed", 0, null, null);
            }

            var clean = data.AsMemory(SnesHeader.CopierSize);
            var crc = Crc32Util.Of(clean.Span);
            using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(clean.Span);
                output.Flush(true);
            }

            var back = FileFingerprint(partial);
            if (back is null || back.Value.Size != clean.Length || !string.Equals(back.Value.Crc, Crc32Util.Hex(crc), StringComparison.OrdinalIgnoreCase))
            {
                return new ConvertResult(false, "crc", 0, null, partial);
            }

            switch (NoOverwrite.Move(partial, finalPath))
            {
                case MoveResult.Moved:
                    return new ConvertResult(true, null, clean.Length, Crc32Util.Hex(crc), null);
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

    /// <summary>
    /// For an interrupted strip: does <paramref name="output"/> hold exactly the ROM <paramref name="source"/> holds, minus its copier header? Compared by
    /// size and CRC32 of the ROM (a plain file, or the one SNES ROM inside a zip or 7z).
    /// </summary>
    public static bool StripMatches(string source, string output)
    {
        try
        {
            var from = RomData(source);
            var to = RomData(output);
            return from is not null && to is not null && SnesHeader.IsCopierHeadered(from)
                && to.AsSpan().SequenceEqual(from.AsSpan(SnesHeader.CopierSize));
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static byte[]? RomData(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Stream? s = null;
        long length;
        IDisposable? owner = null;
        if (path.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
        {
            var seven = SevenZipArchive.Open(input);
            owner = seven;
            var e = seven.Entries.FirstOrDefault(e => !e.IsDirectory && SnesHeader.IsRomName(e.Key ?? ""));
            if (e is null)
            {
                return null;
            }

            length = e.Size;
            s = e.OpenEntryStream();
        }
        else if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            var zip = new ZipArchive(input, ZipArchiveMode.Read);
            owner = zip;
            var e = zip.Entries.FirstOrDefault(e => !e.FullName.EndsWith('/') && SnesHeader.IsRomName(e.FullName));
            if (e is null)
            {
                return null;
            }

            length = e.Length;
            s = e.Open();
        }
        else
        {
            length = input.Length;
            s = input;
        }

        using (owner)
        using (s == input ? null : s)
        {
            if (length > TidyIdentifier.MaxBytes)
            {
                return null;
            }

            var data = new byte[length];
            var n = 0;
            while (n < data.Length)
            {
                var r = s.Read(data, n, data.Length - n);
                if (r <= 0)
                {
                    break;
                }

                n += r;
            }

            return n == data.Length ? data : null;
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
