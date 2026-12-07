using System.Net.Sockets;
using Couchbox.Launcher.Network;

namespace Couchbox.Launcher.Folders;

/// <summary>
/// Everything the helper does to the machine: mount, unmount, systemctl, a TCP connect, a look at a
/// folder. Tests replace it, so they never run a real command or touch a real mount.
/// </summary>
public interface IFolderSystem
{
    /// <summary>mount -t type -o options source target. The options may name a credentials file, never hold a password.</summary>
    Task<CommandResult> MountAsync(string fsType, string source, string target, string options, TimeSpan timeout, CancellationToken ct);

    /// <summary>A lazy unmount: it never waits for a NAS that has gone away.</summary>
    Task<CommandResult> UnmountAsync(string target, CancellationToken ct);

    Task<CommandResult> SystemctlAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct);

    Task<bool> TcpConnectAsync(string host, int port, TimeSpan timeout, CancellationToken ct);

    /// <summary>How many things are at the top of this folder, or null if it could not be read in time.</summary>
    Task<int?> CountEntriesAsync(string path, TimeSpan timeout, CancellationToken ct);

    /// <summary>A cheap stat of a mounted folder, in a task that cannot hang the caller.</summary>
    Task<bool> StatAsync(string path, TimeSpan timeout, CancellationToken ct);

    bool IsMounted(string path);

    /// <summary>The last few log lines of a mount unit that failed; empty if it did not fail. Never holds a password.</summary>
    Task<string> FailureTextAsync(string unit, CancellationToken ct);

    /// <summary>
    /// The CIFS lines from the kernel log of the last <paramref name="seconds"/> seconds that name an SMB status
    /// (STATUS_ACCESS_DENIED, STATUS_LOGON_FAILURE ...). mount.cifs itself only prints "Permission denied"; the kernel's
    /// own log is where the server's real answer shows. Empty when there is none or it can't be read.
    /// </summary>
    Task<string> KernelStatusTextAsync(int seconds, CancellationToken ct) => Task.FromResult(string.Empty);
}

public sealed class RealFolderSystem : IFolderSystem
{
    private readonly ICommandRunner _run = new ProcessRunner();

    public Task<CommandResult> MountAsync(string fsType, string source, string target, string options, TimeSpan timeout, CancellationToken ct) =>
        _run.RunAsync("/usr/bin/mount", ["-t", fsType, "-o", options, source, target], timeout, ct);

    public Task<CommandResult> UnmountAsync(string target, CancellationToken ct) =>
        _run.RunAsync("/usr/bin/umount", ["-l", target], TimeSpan.FromSeconds(10), ct);

    public Task<CommandResult> SystemctlAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct) =>
        _run.RunAsync("/usr/bin/systemctl", args, timeout, ct);

    public async Task<bool> TcpConnectAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, cts.Token);
            return true;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or IOException or ObjectDisposedException)
        {
            return false;
        }
    }

    public Task<int?> CountEntriesAsync(string path, TimeSpan timeout, CancellationToken ct) =>
        WithTimeout(() => (int?)Directory.EnumerateFileSystemEntries(path).Count(), timeout, ct);

    public async Task<bool> StatAsync(string path, TimeSpan timeout, CancellationToken ct) =>
        await WithTimeout(() => (bool?)Directory.Exists(path), timeout, ct) == true;

    public bool IsMounted(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            foreach (var line in File.ReadLines("/proc/self/mountinfo"))
            {
                if (MountInfo.IsRealMountAt(line, full))
                {
                    return true;
                }
            }
        }
        catch (IOException)
        {
        }

        return false;
    }

    public async Task<string> FailureTextAsync(string unit, CancellationToken ct)
    {
        var show = await _run.RunAsync(
            "/usr/bin/systemctl", ["show", "-p", "Result", unit], TimeSpan.FromSeconds(5), ct);
        if (!show.Ok || show.Output.Trim() is "Result=success" or "")
        {
            return string.Empty;
        }

        var log = await _run.RunAsync(
            "/usr/bin/journalctl", ["-u", unit, "-n", "8", "-o", "cat", "--no-pager"], TimeSpan.FromSeconds(5), ct);
        var text = log.Ok ? log.Output : string.Empty;
        return text.Length == 0 ? text : text + "\n" + await KernelStatusTextAsync(300, ct);
    }

    public async Task<string> KernelStatusTextAsync(int seconds, CancellationToken ct)
    {
        // Best effort: if the kernel log can't be read the plain mount error stays the only evidence.
        var log = await _run.RunAsync(
            "/usr/bin/journalctl", ["-k", "--since", $"-{seconds}s", "-n", "100", "-o", "cat", "--no-pager"], TimeSpan.FromSeconds(5), ct);
        if (!log.Ok)
        {
            return string.Empty;
        }

        var lines = log.Output.Split('\n')
            .Where(l => l.Contains("CIFS", StringComparison.OrdinalIgnoreCase) && l.Contains("STATUS_", StringComparison.Ordinal));
        return string.Join('\n', lines);
    }

    /// <summary>Runs on a pool thread so that a file system that never answers only leaks that thread, not the helper.</summary>
    private static async Task<T?> WithTimeout<T>(Func<T?> work, TimeSpan timeout, CancellationToken ct)
        where T : struct
    {
        var task = Task.Run(() =>
        {
            try
            {
                return work();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        });
        var done = await Task.WhenAny(task, Task.Delay(timeout, ct));
        return done == task ? await task : null;
    }

}

/// <summary>Reads one line of /proc/self/mountinfo.</summary>
public static class MountInfo
{
    /// <summary>
    /// True when the line is a mount at this path that is not the systemd automount (autofs) placeholder.
    /// The file system type is the first field after the " - " separator.
    /// </summary>
    public static bool IsRealMountAt(string line, string fullPath)
    {
        var fields = line.Split(' ');
        if (fields.Length < 5 || Unescape(fields[4]) != fullPath)
        {
            return false;
        }

        var dash = Array.IndexOf(fields, "-", 5);
        if (dash < 0 || dash + 1 >= fields.Length)
        {
            return false;
        }

        return fields[dash + 1] != "autofs";
    }

    private static string Unescape(string field) => field.Replace("\\040", " ").Replace("\\011", "\t").Replace("\\134", "\\");
}
