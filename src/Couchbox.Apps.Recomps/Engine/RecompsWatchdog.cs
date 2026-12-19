namespace Couchbox.Launcher.Apps;

/// <summary>
/// RecompLauncher shows its own library window when it cannot start a game (and keeps it up). The family must never see it. RecompLauncher writes a
/// "playing" marker (a process id) in its data folder while the game runs; this watches that file. No marker within <see cref="StartWait"/>: the game never
/// started, so the program is ended and Couchbox says so. A marker that was there and is gone while the program is still up: the game is over, end it.
/// </summary>
public sealed class RecompsWatchdog(string markerFile, TimeSpan? startWait = null, TimeSpan? poll = null, Func<string, bool>? alive = null) : IGameWatchdog
{
    /// <summary>How long the game has to show up. RecompLauncher has nothing to sync or ask (no cloud, setup done) and the program is on this box's own disk; on the test VM the marker came within 3 s. Short on purpose: until the marker shows, a failed start would show RecompLauncher's own library.</summary>
    public static readonly TimeSpan StartWait = TimeSpan.FromSeconds(10);

    /// <summary>How long a vanished marker must stay gone, so a rewrite of the file is not taken for the end of the game.</summary>
    public static readonly TimeSpan GoneFor = TimeSpan.FromSeconds(4);

    public static string MarkerFor(string libraryFolder, string id) => Path.Combine(libraryFolder, "playing", FolderName(id));

    /// <summary>RecompLauncher's <c>library::folder_name</c>: letters, digits, '-' and '_' stay, everything else becomes '-'.</summary>
    public static string FolderName(string id)
    {
        var s = new string(id.Select(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_' ? c : '-').ToArray());
        return s.Length == 0 || s.All(c => c == '-') ? "game" : s;
    }

    public async Task<WatchResult> RunAsync(IRunningGame process, CancellationToken ct)
    {
        var wait = startWait ?? StartWait;
        var step = poll ?? TimeSpan.FromMilliseconds(500);
        var isAlive = alive ?? MarkerAlive;
        try
        {
            var waited = TimeSpan.Zero;
            while (!isAlive(markerFile))
            {
                if (waited >= wait)
                {
                    return WatchResult.NeverStarted;
                }

                await Task.Delay(step, ct);
                waited += step;
                if (process.Exited.IsCompleted)
                {
                    return WatchResult.Fine;
                }
            }

            var gone = TimeSpan.Zero;
            while (!process.Exited.IsCompleted)
            {
                await Task.Delay(step, ct);
                gone = isAlive(markerFile) ? TimeSpan.Zero : gone + step;
                if (gone >= GoneFor)
                {
                    return WatchResult.Over;
                }
            }

            return WatchResult.Fine;
        }
        catch (OperationCanceledException)
        {
            return WatchResult.Fine;
        }
    }

    /// <summary>The marker names a process that is still there (an empty marker counts while it is young).</summary>
    public static bool MarkerAlive(string file)
    {
        try
        {
            var text = File.ReadAllText(file).Trim();
            return int.TryParse(text, out var pid) ? Directory.Exists("/proc/" + pid) : DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < TimeSpan.FromSeconds(90);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
