using System.Text.Json;

namespace Couchbox.Launcher.Updates;

/// <summary>Publishes progress as status.json (root-owned, world-readable) for the Settings screen.</summary>
public sealed class StatusWriter(string path, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _gate = new();
    private StatusFile _current = new();

    public void Set(string state, string? version = null, int percent = 0)
    {
        lock (_gate)
        {
            _current = new StatusFile { State = state, Version = version, Percent = percent };
            Write();
        }
    }

    private void Write()
    {
        _current.UpdatedAt = _time.GetUtcNow().ToUnixTimeSeconds();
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
    /// Long steps (the filesystem check and resize on a slow card) have no
    /// percent. Re-stamp the status so the screen can tell it is still alive.
    /// </summary>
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
