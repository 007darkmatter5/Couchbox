using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using Couchbox.Launcher.Network;
using Couchbox.Launcher.Updates;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// Everything the Store helper does to the machine: run a program, look at free space, reach the network,
/// download, hash. Tests replace it, so they never run flatpak or touch the network.
/// </summary>
public interface IAppsSystem
{
    /// <summary>"x86_64" or "aarch64".</summary>
    string Arch { get; }

    /// <summary>Runs a program with an argument list (no shell). Scratch files go to the staging directory.</summary>
    Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct);

    (long Free, long Total) DiskSpace(string path);

    /// <summary>True if any of the hosts answers on port 443.</summary>
    Task<bool> IsOnlineAsync(IReadOnlyList<string> hosts, CancellationToken ct);

    /// <summary>Downloads to a file, carrying on from what is already there if the connection drops. Reports bytes so far.</summary>
    Task DownloadAsync(string url, string destination, long expectedSize, Action<long> progress, CancellationToken ct);

    Task<string> Sha256Async(string path, CancellationToken ct);

    /// <summary>Total size of the files under a directory (0 if it is not there).</summary>
    long TreeBytes(string path);

    /// <summary>Marks the box as in use, so the overnight update leaves it alone. The file stays owned by the launcher user.</summary>
    void TouchLastInput();
}

public sealed class RealAppsSystem : IAppsSystem
{
    private readonly AppsPaths _paths;
    private readonly ICommandRunner _run;

    public RealAppsSystem(AppsPaths paths)
    {
        _paths = paths;
        // flatpak and bsdtar write their scratch files on the data partition, never on the small system slot.
        _run = new ProcessRunner(new Dictionary<string, string> { ["TMPDIR"] = paths.StagingDir });
    }

    public string Arch => Catalog.CurrentArch();

    public Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        Directory.CreateDirectory(_paths.StagingDir);
        return _run.RunAsync(file, args, timeout, ct);
    }

    public (long Free, long Total) DiskSpace(string path)
    {
        var drive = new DriveInfo(path);
        return (drive.AvailableFreeSpace, drive.TotalSize);
    }

    public async Task<bool> IsOnlineAsync(IReadOnlyList<string> hosts, CancellationToken ct)
    {
        foreach (var host in hosts)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(6));
                using var client = new TcpClient();
                await client.ConnectAsync(host, 443, cts.Token);
                return true;
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException or IOException or ObjectDisposedException)
            {
                ct.ThrowIfCancellationRequested();
            }
        }

        return false;
    }

    public async Task DownloadAsync(string url, string destination, long expectedSize, Action<long> progress, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Couchbox", "1"));
        Exception? last = null;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                var have = File.Exists(destination) ? new FileInfo(destination).Length : 0;
                if (have >= expectedSize)
                {
                    progress(have);
                    return;
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (have > 0)
                {
                    request.Headers.Range = new RangeHeaderValue(have, null);
                }

                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                var append = have > 0 && response.StatusCode == System.Net.HttpStatusCode.PartialContent;
                await using var input = await response.Content.ReadAsStreamAsync(ct);
                await using var output = new FileStream(destination, append ? FileMode.Append : FileMode.Create, FileAccess.Write);
                var total = append ? have : 0;
                var buffer = new byte[256 * 1024];
                while (true)
                {
                    // A connection that stops sending for a minute counts as dropped.
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    stall.CancelAfter(TimeSpan.FromSeconds(60));
                    var read = await input.ReadAsync(buffer, stall.Token);
                    if (read == 0)
                    {
                        break;
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    total += read;
                    progress(total);
                }

                return;
            }
            catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                last = e;
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }

        throw new IOException("download did not finish", last);
    }

    public async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).ToLowerInvariant();
    }

    public long TreeBytes(string path)
    {
        long total = 0;
        try
        {
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                total += file.Length;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return total;
    }

    public void TouchLastInput()
    {
        try
        {
            var file = UpdatePaths.Default.LastInputFile;
            if (!File.Exists(file))
            {
                if (!Directory.Exists(Path.GetDirectoryName(file)))
                {
                    return;
                }

                File.WriteAllBytes(file, []);
                // Created by root here, so hand it to the launcher user, who stamps it on every key press.
                using var chown = System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo("/usr/bin/chown") { ArgumentList = { _paths.PlayUser + ":" + _paths.PlayUser, file }, UseShellExecute = false });
                chown?.WaitForExit(5000);
            }

            File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
        }
    }
}
