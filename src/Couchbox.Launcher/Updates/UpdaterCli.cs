using System.Diagnostics;
using Couchbox.Launcher.Share;

namespace Couchbox.Launcher.Updates;

/// <summary>
/// The root half of the updater: <c>Couchbox.Launcher --updater now|auto|boot-check</c>.
/// Runs from systemd before any web host is built.
///   now         the Settings "Update now" button: look, download, install, restart
///   auto        the overnight job: same, but only if nobody is around, and never a version that already failed
///   boot-check  once per boot: record a rollback, wait for the launcher, commit or reboot
///   refresh-list  once per boot, in its own unit that waits for the network: keep the saved update list current
/// </summary>
public static class UpdaterCli
{
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(30);
    public const int DefaultHealthSeconds = 300;

    /// <summary>
    /// The exit status for an exception nothing handled. Handled failures return 1, so the
    /// exit hook can tell the two apart and report only this one as an updater crash.
    /// </summary>
    public const int UnhandledExit = 70;

    /// <summary>The longest the Store list refresh may take after an update check.</summary>
    public static readonly TimeSpan StoreRefreshCap = TimeSpan.FromSeconds(30);

    /// <summary>
    /// <paramref name="storeRefresh"/> runs after the update check of "now" and "auto". Left out, a real one runs, but
    /// only for the real <see cref="UpdatePaths.Default"/> (a test that passes its own paths never reaches the network).
    /// </summary>
    public static async Task<int> RunAsync(string[] args, UpdatePaths? paths = null, ShareContext? share = null, Func<CancellationToken, Task>? storeRefresh = null, UpdaterSeams? seams = null)
    {
        // The real apps helper is only asked about by a real run (a test that passes its own paths never opens the socket).
        var apps = seams?.AppsHelper ?? (paths is null ? new Apps.SocketAppsClient() : null);
        storeRefresh ??= paths is null ? RefreshStoreAsync : null;
        paths ??= UpdatePaths.Default;
        share ??= new ShareContext { Update = paths };
        var mode = args.Length > 0 ? args[0] : string.Empty;
        try
        {
            return mode switch
            {
                "now" => await WithStoreRefreshAsync(await UpdateAsync(paths, automatic: false, share, seams), storeRefresh),
                "auto" => await WithStoreRefreshAsync(await UpdateAsync(paths, automatic: true, share, seams, apps), storeRefresh),
                "boot-check" => await BootDecisionAsync(paths, share, seams, () => { }),
                "refresh-list" => await RefreshListWithRetryAsync(paths, seams),
                _ => Usage(),
            };
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-update: {mode} failed: {e.Message}");
            return UnhandledExit;
        }
    }

    /// <summary>
    /// After the normal check: one Store list refresh, at most 30 seconds, every error swallowed. It never changes the
    /// update result: the exit code passes through, and it never touches the status file.
    /// </summary>
    public static async Task<int> WithStoreRefreshAsync(int exitCode, Func<CancellationToken, Task>? refresh)
    {
        if (refresh is null)
        {
            return exitCode;
        }

        try
        {
            using var cap = new CancellationTokenSource(StoreRefreshCap);
            await refresh(cap.Token).WaitAsync(cap.Token);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-update: store list not refreshed: {e.GetType().Name}");
        }

        return exitCode;
    }

    private static Task RefreshStoreAsync(CancellationToken ct)
    {
        var paths = Apps.AppsPaths.Default;
        return new Apps.StoreFeedRefresher(paths, new Apps.RealStoreFeedHttp()).RefreshAsync(ct);
    }

    /// <summary>
    /// The root updater's feed client. Its ETag cache and its saved update list live in StatusDir (root-owned). It
    /// must NEVER read a cache from RunDir or any other couch-writable folder: a compromised launcher could poison
    /// the feed that this root process installs from.
    /// </summary>
    public static FeedClient CreateFeed(UpdatePaths paths, HttpMessageHandler? handler = null) =>
        new(paths, handler, cachePath: paths.RootFeedCacheFile, listCachePath: paths.RootListCacheFile);

    /// <summary>TEST seams for the root apply path: the feed, the install step and the reboot.</summary>
    public sealed class UpdaterSeams
    {
        public FeedClient? Feed { get; init; }

        public Func<UpdateOffer, bool, Action<string>, CancellationToken, Task<string>>? Install { get; init; }

        public Func<Task>? Reboot { get; init; }

        /// <summary>For boot-check: the handler for the launcher's /health request.</summary>
        public HttpMessageHandler? HealthHandler { get; init; }

        /// <summary>For refresh-list: the clock, the wait between tries, the jitter (0..1) and the total budget.</summary>
        public TimeProvider? Time { get; init; }

        public Func<TimeSpan, CancellationToken, Task>? Delay { get; init; }

        public Func<double>? Jitter { get; init; }

        public TimeSpan? ListRetryBudget { get; init; }

        /// <summary>For auto: the apps helper to ask whether an app update is running (the overnight job waits for it). Left out, a real run uses the helper's socket and a test uses none.</summary>
        public Apps.IAppsClient? AppsHelper { get; init; }

        /// <summary>For auto: how often to look at the helper and how long to wait for an app update (45 minutes).</summary>
        public TimeSpan? AppsPoll { get; init; }

        public TimeSpan? AppsLimit { get; init; }
    }

    /// <summary>
    /// Keeps the root saved update list current: the list only, never GitHub's API, never status.json. At most
    /// 20 seconds and it swallows everything, so it can never change what the caller returns.
    /// </summary>
    private static async Task RefreshListAsync(UpdatePaths paths, UpdaterSeams? seams)
    {
        try
        {
            var feed = seams?.Feed ?? CreateFeed(paths);
            using var cap = new CancellationTokenSource(FeedClient.RefreshCap);
            await feed.RefreshSavedListAsync(cap.Token).WaitAsync(cap.Token);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-update: saved list not refreshed: {e.GetType().Name}");
        }
    }

    /// <summary>Waits before try 2, 3, 4 ... of the boot-time list refresh (try 1 goes at once); the last one repeats.</summary>
    public static readonly TimeSpan[] ListRetryWaits =
        [TimeSpan.Zero, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(60)];

    /// <summary>About how long the boot-time refresh keeps trying before it gives up.</summary>
    public static readonly TimeSpan ListRetryBudget = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The boot-time list refresh (<c>--updater refresh-list</c>). The network is often not up yet when the box has just
    /// started, so a network failure is retried with a growing wait (0, 5, 10, 20, 40, 60, 60 ... seconds, each with a
    /// little jitter) for about ten minutes. A list that arrived but is unusable or older is not retried. Same rules as
    /// every refresh: the list only, never GitHub's API, never status.json. Always returns 0 (a refresh is only a bonus).
    /// </summary>
    public static async Task<int> RefreshListWithRetryAsync(UpdatePaths paths, UpdaterSeams? seams)
    {
        var feed = seams?.Feed ?? CreateFeed(paths);
        var time = seams?.Time ?? TimeProvider.System;
        Func<TimeSpan, CancellationToken, Task> delay = seams?.Delay ?? ((span, ct) => Task.Delay(span, ct));
        Func<double> jitter = seams?.Jitter ?? Random.Shared.NextDouble;
        var budget = seams?.ListRetryBudget ?? ListRetryBudget;
        var started = time.GetTimestamp();
        for (var attempt = 1; ; attempt++)
        {
            var result = FeedClient.ListRefresh.Retry;
            try
            {
                result = await feed.RefreshSavedListDetailedAsync();
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"couchbox-update: list refresh try {attempt} failed: {e.GetType().Name}");
            }

            switch (result)
            {
                case FeedClient.ListRefresh.Saved:
                    Console.WriteLine($"couchbox-update: saved list refreshed (try {attempt})");
                    return 0;
                case FeedClient.ListRefresh.Older:
                    Console.WriteLine("couchbox-update: the saved list is already newer than the one online; keeping it");
                    return 0;
                case FeedClient.ListRefresh.Off:
                    Console.WriteLine("couchbox-update: the update list is turned off; nothing to refresh");
                    return 0;
                case FeedClient.ListRefresh.Rejected:
                    Console.Error.WriteLine("couchbox-update: the online list was not usable; not trying again");
                    return 0;
            }

            var next = ListRetryWaits[Math.Min(attempt, ListRetryWaits.Length - 1)];
            // Up to 20 percent either way, so a house full of boxes does not all ask in the same second.
            next *= 0.8 + (0.4 * Math.Clamp(jitter(), 0, 1));
            if (time.GetElapsedTime(started) + next > budget)
            {
                Console.Error.WriteLine($"couchbox-update: saved list not refreshed after {attempt} tries; giving up until the next boot");
                return 0;
            }

            Console.Error.WriteLine($"couchbox-update: list refresh try {attempt} failed (network); trying again in {(int)Math.Round(next.TotalSeconds)}s");
            await delay(next, CancellationToken.None);
        }
    }

    private static int Usage()
    {
        Console.Error.WriteLine("usage: Couchbox.Launcher --updater now|auto|boot-check|refresh-list");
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

    /// <summary>
    /// The overnight job never checks or installs while an apps job runs: the launcher's overnight app updates start at 02:50, ahead
    /// of this, and one that is still going finishes first. Polls the helper (read only, over its socket; root may use it) for up to
    /// <see cref="Apps.AppJobRunner.DefaultLimit"/>. A helper that can't be reached counts as no job. False when the wait ran out.
    /// </summary>
    private static async Task<bool> WaitForAppsJobAsync(Apps.IAppsClient? apps, UpdaterSeams? seams)
    {
        if (apps is null || !await Apps.AppJobRunner.JobRunningAsync(apps, CancellationToken.None))
        {
            return true;
        }

        Console.Error.WriteLine("couchbox-update: waiting for an app update to finish");
        var free = await Apps.AppJobRunner.WaitFreeAsync(
            apps, seams?.Time ?? TimeProvider.System, seams?.AppsPoll ?? Apps.AppJobRunner.DefaultPoll, seams?.AppsLimit ?? Apps.AppJobRunner.DefaultLimit, CancellationToken.None);
        Console.Error.WriteLine(free ? "couchbox-update: the app update finished" : "couchbox-update: an app update is still running; skipping tonight");
        return free;
    }

    private static async Task<int> UpdateAsync(UpdatePaths paths, bool automatic, ShareContext share, UpdaterSeams? seams, Apps.IAppsClient? apps = null)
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
        if (automatic && !await WaitForAppsJobAsync(apps, seams))
        {
            return 0;
        }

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
            await RefreshListAsync(paths, seams);
            return 0;
        }

        status.Set(StatusFile.Checking);
        var feed = seams?.Feed ?? CreateFeed(paths);
        UpdateCheckResult found;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            found = await feed.FindDetailedAsync(automatic ? state.FailedVersions() : null, cts.Token);
        }
        catch (FeedRateLimitedException e)
        {
            // Not a crash and not a failed update: GitHub asked us to wait. An overnight run just skips.
            Console.Error.WriteLine($"couchbox-update: rate limited, retry in {e.RetryMinutes} min");
            status.Set(StatusFile.RateLimited, retryMinutes: e.RetryMinutes);
            return automatic ? 0 : 1;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-update: could not read the release list: {e.Message}");
            status.Set(StatusFile.CheckFailed);
            return 1;
        }

        if (found.Offer is not { } offer)
        {
            Console.WriteLine("couchbox-update: up to date");
            status.Set(StatusFile.UpToDate, savedListAt: found.SavedListAt?.ToUnixTimeSeconds() ?? 0);
            return 0;
        }

        var version = offer.Version.ToString();
        Console.WriteLine($"couchbox-update: installing {version} ({offer.PayloadName})");
        var install = seams?.Install ?? new Installer(new SlotHelper(paths), status).InstallAsync;
        string slot;
        try
        {
            slot = await install(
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
            // An install was attempted and did not finish. (A failed check never gets here.)
            CrashRecorder.Record(share, "update_failed", ReportExitCli.UpdaterProcess, e.Message,
                fromVersion: VersionInfo.Read(paths).ToString(), toVersion: version);
            return 1;
        }

        status.Set(StatusFile.Restarting, version);
        Console.WriteLine($"couchbox-update: {version} is in slot {slot}; restarting");
        await (seams?.Reboot ?? Reboot)();
        return 0;
    }

    private static async Task<int> BootDecisionAsync(UpdatePaths paths, ShareContext share, UpdaterSeams? seams, Action rebooting)
    {
        var helper = new SlotHelper(paths);
        var state = UpdateRecord.Load(paths.StateFile);
        var slot = await helper.CurrentAsync();
        var version = VersionInfo.Read(paths);

        var trial = state.Reconcile(slot, version);
        if (state.LastResult is { Kind: LastResult.RolledBack } rolledBack && state.Pending is null)
        {
            Console.WriteLine($"couchbox-health: update {rolledBack.Version} did not stick; running {version}");
            if (state.RollbackUnreported)
            {
                // Once per rollback. fromVersion = the version the box is running again (where it went back
                // to); toVersion = the version that did not stick. The marker is saved just below.
                state.RollbackUnreported = false;
                CrashRecorder.Record(share, "rolled_back", ReportExitCli.UpdaterProcess,
                    $"update {rolledBack.Version} did not stick; running {version}",
                    fromVersion: version.ToString(), toVersion: rolledBack.Version);
            }
        }

        state.Save(paths.StateFile);

        var seconds = UpdateConf.Load(paths.ConfFile).HealthTimeoutSec ?? DefaultHealthSeconds;
        Console.WriteLine($"couchbox-health: slot {slot} version {version}{(trial ? " (trial boot)" : string.Empty)}; waiting up to {seconds}s for the launcher");
        if (await WaitHealthyAsync(paths.HealthUrl, TimeSpan.FromSeconds(seconds), seams?.HealthHandler))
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
            rebooting();
            await (seams?.Reboot ?? Reboot)();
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
