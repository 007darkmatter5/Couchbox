using System.Runtime.InteropServices;

namespace Couchbox.Launcher.Apps;

public enum MoveResult
{
    Moved,

    /// <summary>Something is already at the target name. Nothing was changed.</summary>
    TargetExists,

    /// <summary>Nothing is at the source name (any more).</summary>
    SourceMissing,

    /// <summary>Anything else (no permission, a read-only share, the share went away...). Nothing was changed.</summary>
    Failed,
}

/// <summary>
/// "Create only if not there" renames. Tidy-up never overwrites anything: it asks the kernel for renameat2 with
/// RENAME_NOREPLACE, which SMB (cifs) supports. A server that can't (some NFS) answers EINVAL, ENOSYS or EOPNOTSUPP; then
/// the target name is looked at first and the rename follows straight away (the tiny gap between the two only matters if
/// someone adds that exact name at that exact moment). Only libc is used, so it is the same on pc, pi4 and pi5.
/// </summary>
public static class NoOverwrite
{
    private const int AtFdCwd = -100;
    private const uint RenameNoReplace = 1;
    private const int ENOENT = 2;
    private const int EEXIST = 17;
    private const int ENOTEMPTY = 39;
    private const int EINVAL = 22;
    private const int ENOSYS = 38;
    private const int EOPNOTSUPP = 95;

    /// <summary>Tests turn this off to walk the fallback path.</summary>
    public static bool UseKernelNoReplace { get; set; } = true;

    [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
    private static extern int RenameAt2(int oldDir, [MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath, int newDir, [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath, uint flags);

    /// <summary>Moves a file or a folder to a name that is free. Never throws for the ordinary reasons.</summary>
    public static MoveResult Move(string from, string to)
    {
        if (UseKernelNoReplace && OperatingSystem.IsLinux())
        {
            try
            {
                if (RenameAt2(AtFdCwd, from, AtFdCwd, to, RenameNoReplace) == 0)
                {
                    return MoveResult.Moved;
                }

                var errno = Marshal.GetLastPInvokeError();
                switch (errno)
                {
                    case EEXIST or ENOTEMPTY:
                        return MoveResult.TargetExists;
                    case ENOENT:
                        return File.Exists(from) || Directory.Exists(from) ? MoveResult.Failed : MoveResult.SourceMissing;
                    case EINVAL or ENOSYS or EOPNOTSUPP:
                        break; // The file system can't do it: check first, then rename.
                    default:
                        return MoveResult.Failed;
                }
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                // No renameat2 here: the same fallback.
            }
        }

        return CheckThenMove(from, to);
    }

    private static MoveResult CheckThenMove(string from, string to)
    {
        var isDirectory = Directory.Exists(from);
        if (!isDirectory && !File.Exists(from))
        {
            return MoveResult.SourceMissing;
        }

        if (File.Exists(to) || Directory.Exists(to))
        {
            return MoveResult.TargetExists;
        }

        try
        {
            if (isDirectory)
            {
                Directory.Move(from, to);
            }
            else
            {
                File.Move(from, to, overwrite: false);
            }

            return MoveResult.Moved;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return File.Exists(to) || Directory.Exists(to) ? MoveResult.TargetExists : MoveResult.Failed;
        }
    }
}
