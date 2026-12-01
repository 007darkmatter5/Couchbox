using System.Runtime.InteropServices;
using System.Text;

namespace Couchbox.Games;

/// <summary>
/// Replaces a file so a power cut cannot leave it empty with the previous copy gone.
/// The new bytes are fsynced, then renamed into place, then the directory is fsynced.
/// </summary>
public static class DurableFile
{
    public static void Write(string path, string text, UnixFileMode? mode = null)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = path + ".next";
        var bytes = Encoding.UTF8.GetBytes(text);
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }

        if (mode is not null && OperatingSystem.IsLinux())
        {
            try
            {
                File.SetUnixFileMode(temp, mode.Value);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        File.Move(temp, path, overwrite: true);
        SyncDirectory(directory);
    }

    public static void SyncDirectory(string? directory)
    {
        if (string.IsNullOrEmpty(directory) || !OperatingSystem.IsLinux())
        {
            return;
        }

        // O_RDONLY | O_DIRECTORY. fsync on the directory keeps the rename.
        var fd = open(directory, 0x10000);
        if (fd < 0)
        {
            return;
        }

        try
        {
            fsync(fd);
        }
        finally
        {
            close(fd);
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int open(string pathname, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int fsync(int fd);

    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);
}
