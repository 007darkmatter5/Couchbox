using Microsoft.Extensions.Hosting;

namespace Couchbox.Launcher.Apps;

public enum StandardFoldersOutcome
{
    /// <summary>Both folders are there (made now or before).</summary>
    Ready,

    /// <summary>No ROMs folder is set, or it is not one Couchbox may write in (a read-only network folder).</summary>
    NothingToDo,

    /// <summary>The share did not answer, was refused or could not be written. Tried again later.</summary>
    TryLater,
}

/// <summary>
/// Makes sure the ROMs folder has the two folders tidy-up works with, <c>Import</c> and <c>Needs attention</c>. A folder that is already there
/// in any capitals counts and is never touched or doubled. Only ever inside the chosen ROMs folder (never the box's own games folder). A
/// read-only share, a refused write or a share that does not answer is not an error: nothing is thrown and it is tried again later.
/// </summary>
public sealed class StandardFolders(ITidyRootSource roots)
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(8);

    public static readonly string[] Names = [TidyNames.ImportFolder, TidyNames.NeedsAttentionFolder];

    /// <summary>Looks at the saved ROMs folder and makes the missing folders. Never throws.</summary>
    public async Task<StandardFoldersOutcome> EnsureAsync(CancellationToken ct = default)
    {
        try
        {
            var found = (await roots.ListAsync(ct)).Where(r => !r.IsBox).ToList();
            if (found.Count == 0)
            {
                return StandardFoldersOutcome.NothingToDo;
            }

            var outcome = StandardFoldersOutcome.NothingToDo;
            foreach (var root in found)
            {
                if (root.Offline)
                {
                    outcome = StandardFoldersOutcome.TryLater;
                    continue;
                }

                if (!root.Writable)
                {
                    continue;
                }

                var (done, ok) = await RomsPath.LookAsync(() => EnsureIn(root.Path), Timeout, ct);
                if (!done || !ok)
                {
                    outcome = StandardFoldersOutcome.TryLater;
                }
                else if (outcome != StandardFoldersOutcome.TryLater)
                {
                    outcome = StandardFoldersOutcome.Ready;
                }
            }

            return outcome;
        }
        catch (OperationCanceledException)
        {
            return StandardFoldersOutcome.TryLater;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException)
        {
            return StandardFoldersOutcome.TryLater;
        }
    }

    /// <summary>Makes each missing folder directly inside <paramref name="romsPath"/>. False when a folder could not be made.</summary>
    public static bool EnsureIn(string romsPath)
    {
        if (!Directory.Exists(romsPath))
        {
            return false;
        }

        var allMade = true;
        foreach (var name in Names)
        {
            if (TidyPlanner.FindTop(romsPath, name) is not null)
            {
                continue;
            }

            try
            {
                Directory.CreateDirectory(Path.Combine(romsPath, name));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                allMade = false;
            }
        }

        return allMade;
    }
}

/// <summary>
/// When Retro Games starts with a ROMs folder already saved, makes the missing Import and Needs attention folders (a setup from before they were
/// made by themselves). A share that is not there yet (a box that just started, a NAS that is off) is looked at again every few minutes, a few
/// times; after that the next start tries again. Nothing here logs a path or ever stops the launcher.
/// </summary>
public sealed class StandardFoldersStartup(StandardFolders folders) : BackgroundService
{
    public TimeSpan FirstDelay { get; init; } = TimeSpan.FromSeconds(20);

    public TimeSpan RetryEvery { get; init; } = TimeSpan.FromMinutes(5);

    public int Tries { get; init; } = 12;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstDelay, stoppingToken);
            for (var i = 0; i < Tries; i++)
            {
                if (await folders.EnsureAsync(stoppingToken) != StandardFoldersOutcome.TryLater)
                {
                    return;
                }

                await Task.Delay(RetryEvery, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }
}
