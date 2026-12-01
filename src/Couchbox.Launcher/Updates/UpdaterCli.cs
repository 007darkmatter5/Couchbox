using System.Diagnostics;

namespace Couchbox.Launcher.Updates;

/// <summary>
/// The root half of the updater: <c>Couchbox.Launcher --updater now|auto|boot-check</c>.
/// Runs from systemd before any web host is built.
///   now         the Settings "Update now" button: look, download, install, restart
///   auto        the overnight job: same, but only if nobody is around, and never a version that already failed
///   boot-check  once per boot: record a rollback, wait for the launcher, commit or reboot
/// </summary>
public static class UpdaterCli
{
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(30);
    public const int DefaultHealthSeconds = 300;

    public static async Task<int> RunAsync(string[] args, UpdatePaths? paths = null)
    {
        paths ??= UpdatePaths.Default;
        var mode = args.Length > 0 ? args[0] : string.Empty;
        try
        {
            return mode switch
            {
                "now" => await UpdateAsync(paths, automatic: false),
                "auto" => await UpdateAsync(paths, automatic: true),
                "boot-check" => await BootCheckAsync(paths),
                _ => Usage(),
            };
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-update: {mode} failed: {e.Message}");
            return 1;
        }
    }

    private static int Usage()
    {
        Console.Error.WriteLine("usage: Couchbox.Launcher --updater now|auto|boot-check");
        return 2;
    }

    public static bool RecentInput(UpdatePaths paths, DateTimeOffset now)
    {
        try
        {
            if (!File.Exists(paths.LastInputFile))
            {
                return false;
            }

            return now - new DateTimeOffset(File.GetLastWriteTimeUtc(paths.LastInputFile), TimeSpan.Zero) < Quiet;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static async Task<int> UpdateAsync(UpdatePaths paths, bool automatic)
    {
        // The request is consumed here, before anything slow, so a second tap queues nothing.
        TryDelete(paths.RequestFile);

        Directory.CreateDirectory(paths.StatusDir);
        FileStream lockFile;
        try
        {
            lockFile = new FileStream(paths.LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            Console.WriteLine("couchbox-update: another update is running");
            return 0;
        }

        await using var _ = lockFile;
        var status = new StatusWriter(paths.StatusFile);
        var state = UpdateRecord.Load(paths.StateFile);

        if (state.Pending is not null)
        {
            // A new version is still on trial. Do not stack another one on top.
            Console.WriteLine("couchbox-update: an update is waiting for its first successful boot");
            if (!automatic)
            {
                status.Set(StatusFile.UpToDate);
            }

            return 0;
        }

        if (automatic && RecentInput(paths, DateTimeOffset.UtcNow))
        {
            Console.WriteLine("couchbox-update: someone is using the box; skipping tonight");
            return 0;
        }

        status.Set(StatusFile.Checking);
        var feed = new FeedClient(paths);
        UpdateOffer? offer;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            offer = await feed.FindAsync(automatic ? state.FailedVersions() : null, cts.Token);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-update: could not read the release list: {e.Message}");
            status.Set(StatusFile.CheckFailed);
            return 1;
        }

        if (offer is null)
        {
            Console.WriteLine("couchbox-update: up to date");
            status.Set(StatusFile.UpToDate);
            return 0;
        }

        var version = offer.Version.ToString();
        Console.WriteLine($"couchbox-update: installing {version} ({offer.PayloadName})");
        var helper = new SlotHelper(paths);
        var installer = new Installer(helper, status);
        string slot;
        try
        {
            slot = await installer.InstallAsync(
                offer,
                feed.AllowHttp,
                target =>
                {
                    state.Pending = new PendingUpdate { Slot = target, Version = version };
                    state.Save(paths.StateFile);
                },
                CancellationToken.None);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-update: install of {version} failed: {e.Message}");
            state.Pending = null;
            state.Save(paths.StateFile);
            status.Set(StatusFile.Failed, version);
            return 1;
        }

        status.Set(StatusFile.Restarting, version);
        Console.WriteLine($"couchbox-update: {version} is in slot {slot}; restarting");
        await Reboot();
        return 0;
    }

    private static async Task<int> BootCheckAsync(UpdatePaths paths)
    {
        var helper = new SlotHelper(paths);
        var state = UpdateRecord.Load(paths.StateFile);
        var slot = await helper.CurrentAsync();
        var version = VersionInfo.Read(paths);

        var trial = state.Reconcile(slot, version);
        if (state.LastResult is { Kind: LastResult.RolledBack } rolledBack && state.Pending is null)
        {
            Console.WriteLine($"couchbox-health: update {rolledBack.Version} did not stick; running {version}");
        }

        state.Save(paths.StateFile);

        var seconds = UpdateConf.Load(paths.ConfFile).HealthTimeoutSec ?? DefaultHealthSeconds;
        Console.WriteLine($"couchbox-health: slot {slot} version {version}{(trial ? " (trial boot)" : string.Empty)}; waiting up to {seconds}s for the launcher");
        if (await WaitHealthyAsync(paths.HealthUrl, TimeSpan.FromSeconds(seconds)))
        {
            try
            {
                await helper.CommitAsync();
            }
            catch (UpdateException e)
            {
                Console.Error.WriteLine($"couchbox-health: {e.Message}");
                return 1;
            }

            if (trial)
            {
                state.Succeeded();
                state.Save(paths.StateFile);
            }

            Console.WriteLine("couchbox-health: healthy");
            return 0;
        }

        Console.Error.WriteLine("couchbox-health: the launcher did not answer");
        if (trial)
        {
            // Only a version on trial restarts the box. A committed slot never loops.
            Console.Error.WriteLine("couchbox-health: restarting so the box can go back");
            await Reboot();
        }

        return 1;
    }

    public static async Task<bool> WaitHealthyAsync(string url, TimeSpan timeout, HttpMessageHandler? handler = null)
    {
        using var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.Timeout = TimeSpan.FromSeconds(3);
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                using var response = await http.GetAsync(url);
                if (response.IsSuccessStatusCode)
                {
                    return true;
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
            }

            if (deadline.Elapsed >= timeout)
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }

    private static async Task Reboot()
    {
        using var sync = Process.Start("sync");
        if (sync is not null)
        {
            await sync.WaitForExitAsync();
        }

        using var reboot = Process.Start("systemctl", "reboot");
        if (reboot is not null)
        {
            await reboot.WaitForExitAsync();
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
        }
    }
}
