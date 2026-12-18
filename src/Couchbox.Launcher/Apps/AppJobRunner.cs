namespace Couchbox.Launcher.Apps;

/// <summary>How an install request, watched to its end, went. <see cref="Kind"/> is a short word for the log (no paths, no names).</summary>
public sealed record AppJobOutcome(bool Done, bool Busy, string Kind)
{
    public static AppJobOutcome Finished { get; } = new(true, false, "done");

    public static AppJobOutcome Refused(string code) => new(false, code == AppsCodes.Busy, code);

    public static AppJobOutcome Failed(string kind) => new(false, false, kind);
}

/// <summary>
/// The update path the Store's Update button uses (an install request to the root helper for an app that is already
/// installed), run without a PIN and watched until it ends. The automatic updater and Update now share it.
/// </summary>
public static class AppJobRunner
{
    public static readonly TimeSpan DefaultPoll = TimeSpan.FromSeconds(2);

    /// <summary>A Retro Games update downloads a few hundred MB; a job that is still running after this is given up on (the helper carries on).</summary>
    public static readonly TimeSpan DefaultLimit = TimeSpan.FromMinutes(45);

    private const int LostLimit = 10;

    /// <summary>
    /// Waits while another job runs, asks for the install, then follows the helper's status until it is no longer running.
    /// <paramref name="progress"/> gets the percent now and then. Never throws except for cancellation.
    /// </summary>
    public static async Task<AppJobOutcome> UpdateAsync(
        IAppsClient client,
        string id,
        TimeProvider time,
        TimeSpan poll,
        TimeSpan limit,
        Action<int>? progress = null,
        CancellationToken ct = default,
        bool screensOnly = false)
    {
        try
        {
            var result = screensOnly ? await client.InstallScreensAsync(id, ct) : await client.InstallAsync(id, ct);
            if (!result.Ok)
            {
                return AppJobOutcome.Refused(result.Code);
            }

            var started = time.GetUtcNow();
            var lost = 0;
            while (true)
            {
                await Task.Delay(poll, time, ct);
                var status = await client.StatusAsync(ct);
                if (status is null)
                {
                    if (++lost >= LostLimit)
                    {
                        return AppJobOutcome.Failed("lost");
                    }
                }
                else
                {
                    lost = 0;
                    if (status.Id == id && status.Running)
                    {
                        progress?.Invoke(status.Percent);
                    }
                    else if (status.Id == id && status.State == AppsJobStates.Done)
                    {
                        return AppJobOutcome.Finished;
                    }
                    else if (status.Id == id && status.State == AppsJobStates.Failed)
                    {
                        return AppJobOutcome.Failed("job");
                    }
                    else if (!status.Running)
                    {
                        // The helper forgot the job (it restarted): the disk says whether it worked, which the caller checks.
                        return AppJobOutcome.Failed("forgotten");
                    }
                    // Another app's job is on: ours has not shown yet or was replaced; keep waiting.
                }

                if (time.GetUtcNow() - started > limit)
                {
                    return AppJobOutcome.Failed("timeout");
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return AppJobOutcome.Failed(e.GetType().Name);
        }
    }

    /// <summary>True while the helper reports a job running. An unreachable helper counts as not busy (the install then says why it failed).</summary>
    public static async Task<bool> JobRunningAsync(IAppsClient client, CancellationToken ct)
    {
        try
        {
            return (await client.StatusAsync(ct))?.Running == true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Waits (polling) until no job runs or the limit passes. True when the helper is free.</summary>
    public static async Task<bool> WaitFreeAsync(IAppsClient client, TimeProvider time, TimeSpan poll, TimeSpan limit, CancellationToken ct)
    {
        var started = time.GetUtcNow();
        while (await JobRunningAsync(client, ct))
        {
            if (time.GetUtcNow() - started > limit)
            {
                return false;
            }

            await Task.Delay(poll, time, ct);
        }

        return true;
    }
}
