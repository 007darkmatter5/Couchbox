using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Couchbox.Launcher.Install;

/// <summary>Publishes install progress as status.json (root-owned, world-readable).</summary>
public sealed class InstallStatusWriter(string path, string? diskText = null, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly InstallStatusFile _current = new() { DiskText = diskText };

    public bool Erased
    {
        get
        {
            lock (_gate)
            {
                return _current.Erased;
            }
        }
    }

    public void Set(string state, int percent = 0, string? reason = null)
    {
        lock (_gate)
        {
            _current.State = state;
            _current.Percent = percent;
            _current.Reason = reason;
            Write();
        }
    }

    /// <summary>The helper has started destroying the disk. From now on a failure says so.</summary>
    public void MarkErased()
    {
        lock (_gate)
        {
            _current.Erased = true;
            Write();
        }
    }

    /// <summary>The helper's verdict on the firmware boot entry: "ok" or "failed".</summary>
    public void SetBootEntry(string value)
    {
        lock (_gate)
        {
            _current.BootEntry = value;
            Write();
        }
    }

    private void Write()
    {
        _current.UpdatedAt = _time.GetUtcNow().ToUnixTimeSeconds();
        try
        {
            Couchbox.Launcher.Updates.AtomicFile.Write(path, JsonSerializer.Serialize(_current));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"couchbox-install: could not write {path}: {e.Message}");
        }
    }

    /// <summary>mkfs and fsck have no percent. Re-stamp the file so a page that reopens can tell the install is alive.</summary>
    public IDisposable Heartbeat()
    {
        var cts = new CancellationTokenSource();
        var task = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            try
            {
                while (await timer.WaitForNextTickAsync(cts.Token))
                {
                    lock (_gate)
                    {
                        if (_current.IsActive)
                        {
                            Write();
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
        return new Stopper(cts, task);
    }

    private sealed class Stopper(CancellationTokenSource cts, Task task) : IDisposable
    {
        public void Dispose()
        {
            cts.Cancel();
            task.Wait();
            cts.Dispose();
        }
    }
}

/// <summary>
/// The root half of Install to this PC: <c>Couchbox.Launcher --installer run</c>, started by
/// couchbox-install.path. After a successful install it stays running until OK, then restarts. The request file is written by the launcher user, so
/// it is read, deleted, and used only as a lookup key: every check is made again here, as root, from lsblk.
/// </summary>
public static class InstallCli
{
    /// <summary>Runs the helper on a kernel disk name, calling back with each stdout line. Returns its exit code.</summary>
    public delegate Task<int> HelperRunner(string kname, Action<string> onLine);

    public static async Task<int> RunAsync(string[] args, InstallPaths? paths = null)
    {
        paths ??= InstallPaths.Default;
        var mode = args.Length > 0 ? args[0] : string.Empty;
        try
        {
            switch (mode)
            {
                case "run":
                {
                    string? bootDisk = null;
                    var exit = await RunInstallAsync(
                        paths,
                        () => ReadLsblk(),
                        RuntimeInformation.ProcessArchitecture,
                        (kname, onLine) => RunHelperAsync(paths.Helper, kname, onLine),
                        disk => bootDisk = disk);
                    if (exit == 0)
                    {
                        // The stick may be pulled from here on: stay in this process until OK, then restart.
                        InstallRestart.Create(paths, bootDisk).WaitAndRestart();
                    }

                    return exit;
                }
                default:
                    Console.Error.WriteLine("usage: Couchbox.Launcher --installer run");
                    return 2;
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-install: {mode} failed: {e.Message}");
            return 1;
        }
    }

    public static async Task<int> RunInstallAsync(
        InstallPaths paths,
        Func<string?> lsblk,
        Architecture architecture,
        HelperRunner helper,
        Action<string?>? onBootDisk = null)
    {
        // Read the request and delete it before doing anything else, so one tap can never queue two installs.
        string? text = null;
        try
        {
            text = File.ReadAllText(paths.RequestFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        try
        {
            File.Delete(paths.RequestFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        Directory.CreateDirectory(paths.StatusDir);
        var status = new InstallStatusWriter(paths.StatusFile);

        if (!InstallRequest.TryParse(text, out var request) || request is null)
        {
            return Refuse(status, "the request is not valid");
        }

        var kname = InstallDetector.ResolveKname(paths.ByIdDir, request.DiskId);
        if (kname is null)
        {
            return Refuse(status, "that disk is not here");
        }

        var devices = LsblkParser.Parse(lsblk());
        var plan = InstallDetector.Detect(devices, architecture, d => InstallDetector.FindById(paths.ByIdDir, d.Kname));
        var disk = plan.Disks.FirstOrDefault(d => d.Kname == kname);
        if (!plan.Offered || disk is null || disk.Kname == plan.BootDisk || disk.Size != request.Size)
        {
            return Refuse(status, "that disk is not eligible");
        }

        // An update and an install must never run together. Same lock, same open as the updater.
        Directory.CreateDirectory(Path.GetDirectoryName(paths.UpdateLockFile)!);
        FileStream lockFile;
        try
        {
            lockFile = new FileStream(paths.UpdateLockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            Console.Error.WriteLine("couchbox-install: an update is running");
            status.Set(InstallStatusFile.Failed, reason: InstallStatusFile.Busy);
            return 1;
        }

        await using var _ = lockFile;
        status = new InstallStatusWriter(paths.StatusFile, disk.Description);
        status.Set(InstallStatusFile.Preparing);
        Console.WriteLine($"couchbox-install: installing onto {disk.Description}");

        int exit;
        using (status.Heartbeat())
        {
            try
            {
                exit = await helper(kname, line => ApplyLine(status, line));
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"couchbox-install: the helper did not run: {e.Message}");
                exit = 1;
            }
        }

        if (exit != 0)
        {
            Console.Error.WriteLine($"couchbox-install: the helper failed ({exit})");
            status.Set(InstallStatusFile.Failed);
            return 1;
        }

        // Once "done" shows, the user may pull the stick. Load everything the restart needs first.
        if (onBootDisk is not null)
        {
            onBootDisk(plan.BootDisk);
            InstallRestart.Prepare();
        }

        status.Set(InstallStatusFile.Done, 100);
        Console.WriteLine("couchbox-install: done");
        return 0;
    }

    /// <summary>One stdout line of install-disk: <c>PROGRESS &lt;stage&gt; [percent]</c> <c>ERASED</c> or <c>BOOTENTRY ok|failed [reason]</c>.</summary>
    public static void ApplyLine(InstallStatusWriter status, string line)
    {
        var words = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 1 && words[0] == "ERASED")
        {
            status.MarkErased();
            return;
        }

        if (words.Length >= 2 && words[0] == "BOOTENTRY" && (words[1] == "ok" || words[1] == "failed"))
        {
            status.SetBootEntry(words[1]);
            return;
        }

        if (words.Length < 2 || words[0] != "PROGRESS")
        {
            Console.WriteLine(line);
            return;
        }

        var percent = words.Length > 2 && int.TryParse(words[2], out var p) ? Math.Clamp(p, 0, 100) : 0;
        switch (words[1])
        {
            case "preparing":
                status.Set(InstallStatusFile.Preparing);
                break;
            case "copying":
                status.Set(InstallStatusFile.Copying, percent);
                break;
            case "bootsetup":
                status.Set(InstallStatusFile.BootSetup);
                break;
            case "finishing":
                status.Set(InstallStatusFile.Finishing);
                break;
            // "done" is only believed once the helper exits 0.
        }
    }

    private static int Refuse(InstallStatusWriter status, string why)
    {
        Console.Error.WriteLine($"couchbox-install: refused: {why}");
        status.Set(InstallStatusFile.Failed);
        return 1;
    }

    /// <summary>lsblk as the page runs it. Null if it cannot run.</summary>
    public static string? ReadLsblk()
    {
        try
        {
            var info = new ProcessStartInfo("lsblk")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            info.ArgumentList.Add("-J");
            info.ArgumentList.Add("-b");
            info.ArgumentList.Add("-o");
            info.ArgumentList.Add(LsblkParser.Columns);
            using var process = Process.Start(info);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(10_000))
            {
                process.Kill(true);
                return null;
            }

            return process.ExitCode == 0 ? output.Result : null;
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task<int> RunHelperAsync(string helper, string kname, Action<string> onLine)
    {
        var info = new ProcessStartInfo(helper)
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        info.ArgumentList.Add("/dev/" + kname);
        using var process = Process.Start(info) ?? throw new IOException("cannot start " + helper);
        string? line;
        while ((line = await process.StandardOutput.ReadLineAsync()) is not null)
        {
            onLine(line);
        }

        await process.WaitForExitAsync();
        return process.ExitCode;
    }
}
