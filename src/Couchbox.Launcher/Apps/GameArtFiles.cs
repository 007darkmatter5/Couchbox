using System.Security.Cryptography;
using System.Text;

namespace Couchbox.Launcher.Apps;

/// <summary>A picture the launcher can serve: where it is and what to call it.</summary>
public sealed record GameArtFile(string Path, string ContentType);

/// <summary>
/// The file side of box art: finding pictures and saving new ones. Every call that touches a share runs
/// through <see cref="Offload"/>, so a share that never answers cannot hold anything up. Nothing here ever
/// deletes or replaces a file it did not just create as its own partial.
/// </summary>
public static class GameArtFiles
{
    public const int MaxImageBytes = 5 * 1024 * 1024;
    public const string PartialSuffix = ".couchbox-partial";
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg"];

    public static string ContentTypeFor(string path) =>
        System.IO.Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";

    /// <summary>".png" or ".jpg" if the bytes start like one, else null. Only these are ever saved.</summary>
    public static string? ImageExtension(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A)
        {
            return ".png";
        }

        return b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF ? ".jpg" : null;
    }

    /// <summary>A file name that is safe on the box: no separators or control characters, at most about 150 characters.</summary>
    public static string SafeBase(string fileBase)
    {
        var sb = new StringBuilder(fileBase.Length);
        foreach (var c in fileBase)
        {
            sb.Append(c is '/' or '\\' || char.IsControl(c) ? '_' : c);
        }

        var safe = sb.ToString();
        if (safe.Length <= 150)
        {
            return safe;
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fileBase)))[..8].ToLowerInvariant();
        return safe[..140] + "-" + hash;
    }

    /// <summary>The opaque id the page and the endpoint use for a game. The path itself is never exposed.</summary>
    public static string KeyFor(GameEntry game) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(game.Path)))[..24].ToLowerInvariant();

    public static string BoxDir(GamesPaths paths, string systemId) => System.IO.Path.Combine(paths.ArtDir, systemId);

    /// <summary>
    /// Runs file work on a pool thread and waits at most the timeout. A failure or a timeout gives (false, default):
    /// callers treat both as "not there / not possible". Cancelling the token throws.
    /// </summary>
    public static async Task<(bool Done, T? Value)> Offload<T>(Func<T> work, TimeSpan timeout, CancellationToken ct = default)
    {
        var task = Task.Run(() =>
        {
            try
            {
                return (true, work());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                return (false, default(T));
            }
        });
        var done = await Task.WhenAny(task, Task.Delay(timeout, ct));
        ct.ThrowIfCancellationRequested();
        return done == task ? await task : (false, default);
    }

    /// <summary>
    /// Writes a new picture as DIR/NAME.EXT: first to a hidden partial that only we create, then moved into place
    /// without overwriting. If the final file already exists it is kept as it is and returned.
    /// </summary>
    public static string WriteNew(string dir, string name, string ext, byte[] bytes)
    {
        Directory.CreateDirectory(dir);
        var final = System.IO.Path.Combine(dir, name + ext);
        if (File.Exists(final))
        {
            return final;
        }

        var partial = System.IO.Path.Combine(dir, "." + name + ext + PartialSuffix);
        var created = false;
        try
        {
            // CreateNew: a partial we did not just create is never touched.
            using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                try
                {
                    stream.Write(bytes);
                    stream.Flush(true);
                }
                catch
                {
                    stream.Dispose();
                    TryDelete(partial);
                    throw;
                }
            }

            File.Move(partial, final, overwrite: false);
            return final;
        }
        catch (IOException) when (File.Exists(final))
        {
            // Someone else put the file there first: theirs stays; only our partial goes.
            if (created)
            {
                TryDelete(partial);
            }

            return final;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (created)
            {
                TryDelete(partial);
            }

            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left behind; harmless and hidden.
        }
    }

    /// <summary>CRC32 (the zip kind) as 8 upper-case hex digits.</summary>
    public static string Crc32Hex(Stream stream)
    {
        var table = Crc.Table;
        var crc = 0xFFFFFFFFu;
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            for (var i = 0; i < read; i++)
            {
                crc = table[(crc ^ buffer[i]) & 0xFF] ^ (crc >> 8);
            }
        }

        return (~crc).ToString("X8");
    }

    private static class Crc
    {
        public static readonly uint[] Table = Build();

        private static uint[] Build()
        {
            var t = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                var c = n;
                for (var k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                }

                t[n] = c;
            }

            return t;
        }
    }
}
