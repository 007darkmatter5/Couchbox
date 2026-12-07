using System.Text.Json;

namespace Couchbox.Launcher.Updates;

/// <summary>Publishes progress as status.json (root-owned, world-readable) for the Settings screen.</summary>
public sealed class StatusWriter(string path, TimeProvider? time = null, Action<StatusFile>? onWrite = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    /// <summary>Well under <see cref="StatusFile.StaleAfter"/>.</summary>
    public static readonly TimeSpan HeartbeatEvery = TimeSpan.FromSeconds(3);

    private readonly object _gate = new();
    private StatusFile _current = new();

    public void Set(string state, string? version = null, int percent = 0, int elapsedSeconds = 0, int stalledSeconds = 0, int retryMinutes = 0, long savedListAt = 0)
    {
        lock (_gate)
        {
            _current = new StatusFile
            {
                State = state,
                Version = version,
                Percent = percent,
                ElapsedSeconds = elapsedSeconds,
                StalledSeconds = stalledSeconds,
                RetryMinutes = retryMinutes,
                SavedListAt = savedListAt,
            };
            Write();
        }
    }

    private void Write()
    {
        _current.UpdatedAt = _time.GetUtcNow().ToUnixTimeSeconds();
        onWrite?.Invoke(_current);
        try
        {
            AtomicFile.Write(path, JsonSerializer.Serialize(_current));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"couchbox-update: could not write {path}: {e.Message}");
        }
    }

    /// <summary>
    /// Long steps (the slow write, the filesystem check on a card) can go quiet.
    /// Re-stamp the status so the screen can tell it is still alive. The updater
    /// keeps this running for the whole install.
    /// </summary>
    public IDisposable Heartbeat(TimeSpan? every = null)
    {
        var cts = new CancellationTokenSource();
        var task = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(every ?? HeartbeatEvery, _time);
            try
            {
                while (await timer.WaitForNextTickAsync(cts.Token))
                {
                    lock (_gate)
                    {
                        Write();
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
