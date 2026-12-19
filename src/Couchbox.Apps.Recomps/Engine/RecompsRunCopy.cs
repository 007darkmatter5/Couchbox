using System.Runtime.InteropServices;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// A program on a network folder cannot start: Couchbox mounts every network folder without the execute bit on its files (and the NAS is never
/// asked to change). So a native program (ELF or AppImage) that is not executable where it lies is run from a copy of its game folder on this
/// box's own disk, made executable there. The first start copies the whole folder (a large game takes as long as it takes to read it over the
/// network and needs that much free disk); later starts only copy what changed on the share. Scripts are not copied: they run through bash.
/// Files the game wrote into its own copy are never overwritten by an older share file: a file is copied again only when the share's file changed.
/// </summary>
public static class RecompsRunCopy
{
    public const string ManifestName = ".couchbox-copied";
    public const long SpareBytes = 256L * 1024 * 1024;

    [DllImport("libc", EntryPoint = "access", SetLastError = true)]
    private static extern int Access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);

    private const int XOk = 1;

    /// <summary>
    /// Why this native program could not run on this box (null when it looks fine): not 64-bit x86 Linux, or its program loader is not here. Cheap and
    /// certain, so a program that cannot run never reaches RecompLauncher (whose own screen would show).
    /// </summary>
    public static string? Problem(string program, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        try
        {
            using var stream = new FileStream(program, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var head = new byte[64];
            if (stream.Read(head) < 64 || head[0] != 0x7F || head[1] != (byte)'E' || head[2] != (byte)'L' || head[3] != (byte)'F')
            {
                return null; // not an ELF: a script or something RecompLauncher handles
            }

            var type = BitConverter.ToUInt16(head, 16);
            var machine = BitConverter.ToUInt16(head, 18);
            if (head[4] != 2 || head[5] != 1 || machine != 62 || (type != 2 && type != 3))
            {
                return "not a 64-bit Linux program for this PC";
            }

            var phoff = BitConverter.ToInt64(head, 32);
            var phentsize = BitConverter.ToUInt16(head, 54);
            var phnum = BitConverter.ToUInt16(head, 56);
            if (phentsize < 56 || phnum == 0 || phnum > 128 || phoff < 64 || phoff > stream.Length)
            {
                return "damaged program";
            }

            for (var i = 0; i < phnum; i++)
            {
                var entry = new byte[56];
                stream.Position = phoff + (long)i * phentsize;
                if (stream.Read(entry) < 56)
                {
                    return "damaged program";
                }

                if (BitConverter.ToUInt32(entry, 0) != 3) // PT_INTERP
                {
                    continue;
                }

                var offset = BitConverter.ToInt64(entry, 8);
                var size = (int)Math.Min(BitConverter.ToInt64(entry, 32), 256);
                var bytes = new byte[size];
                stream.Position = offset;
                if (offset < 0 || stream.Read(bytes) < size)
                {
                    return "damaged program";
                }

                var interpreter = System.Text.Encoding.ASCII.GetString(bytes).TrimEnd('\0');
                return exists(interpreter) ? null : "its program loader is missing";
            }

            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // unreadable here: the start itself reports it
        }
    }

    /// <summary>True when this program would be refused for lack of the execute bit and is a native program that needs one.</summary>
    public static bool NeedsCopy(string program)
    {
        try
        {
            var info = new FileInfo(program);
            if (!info.Exists || Access(program, XOk) == 0)
            {
                return false;
            }

            return RecompsScanner.IsElf(info);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Brings the copy of <paramref name="sourceFolder"/> in <paramref name="copyFolder"/> up to date and returns the program's path inside it.
    /// Throws <see cref="IOException"/> when the share cannot be read or the disk is too full: the game then does not start.
    /// </summary>
    public static string Prepare(string sourceFolder, string program, string copyFolder, Func<string, long>? freeSpace = null)
    {
        var relative = Path.GetRelativePath(sourceFolder, program);
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            throw new IOException("The program is not inside its folder.");
        }

        Directory.CreateDirectory(copyFolder);
        var manifestFile = Path.Combine(copyFolder, ManifestName);
        var manifest = ReadManifest(manifestFile);
        var todo = new List<(FileInfo Source, string Rel, string Stamp)>();
        long needed = 0;
        foreach (var file in new DirectoryInfo(sourceFolder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            var rel = Path.GetRelativePath(sourceFolder, file.FullName);
            var stamp = $"{file.Length}\t{file.LastWriteTimeUtc.Ticks}";
            if (manifest.TryGetValue(rel, out var old) && old == stamp && File.Exists(Path.Combine(copyFolder, rel)))
            {
                continue;
            }

            todo.Add((file, rel, stamp));
            needed += file.Length;
        }

        var free = (freeSpace ?? FreeBytes)(copyFolder);
        if (free >= 0 && needed + SpareBytes > free)
        {
            throw new IOException("Not enough free disk space to copy the game.");
        }

        foreach (var (source, rel, stamp) in todo)
        {
            var target = Path.Combine(copyFolder, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temp = target + ".couchbox-tmp";
            File.Copy(source.FullName, temp, overwrite: true);
            File.SetUnixFileMode(temp, IsProgramLike(temp) ? (UnixFileMode)0b111_101_101 : (UnixFileMode)0b110_100_100);
            File.Move(temp, target, overwrite: true);
            manifest[rel] = stamp;
        }

        if (todo.Count > 0 || !File.Exists(manifestFile))
        {
            WriteManifest(manifestFile, manifest);
        }

        var copied = Path.Combine(copyFolder, relative);
        if (!File.Exists(copied))
        {
            throw new IOException("The program was not copied.");
        }

        File.SetUnixFileMode(copied, (UnixFileMode)0b111_101_101);
        return copied;
    }

    // An ELF file, or a script with a "#!" line: they get the execute bit in the copy.
    private static bool IsProgramLike(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            Span<byte> head = stackalloc byte[4];
            var n = stream.Read(head);
            return n >= 2 && ((head[0] == (byte)'#' && head[1] == (byte)'!') || (n == 4 && head[0] == 0x7f && head[1] == (byte)'E' && head[2] == (byte)'L' && head[3] == (byte)'F'));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static long FreeBytes(string folder)
    {
        try
        {
            return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return -1;
        }
    }

    private static Dictionary<string, string> ReadManifest(string file)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (var line in File.Exists(file) ? File.ReadAllLines(file) : [])
            {
                var parts = line.Split('\t', 3);
                if (parts.Length == 3)
                {
                    map[parts[2]] = parts[0] + "\t" + parts[1];
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            map.Clear();
        }

        return map;
    }

    private static void WriteManifest(string file, Dictionary<string, string> manifest)
    {
        var temp = file + ".tmp";
        File.WriteAllLines(temp, manifest.Select(p => p.Value + "\t" + p.Key));
        File.Move(temp, file, overwrite: true);
    }
}
