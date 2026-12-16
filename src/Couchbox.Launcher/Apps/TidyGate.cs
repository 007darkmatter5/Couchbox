namespace Couchbox.Launcher.Apps;

/// <summary>
/// One run at a time, and never together with a game (design 6.7). The game player asks <see cref="TryClaimGame"/> for the
/// moment it takes the one game slot; tidy-up asks <see cref="TryBegin"/> with a look at whether a game runs. Both go
/// through one lock, so they can't both win.
/// </summary>
public sealed class TidyGate
{
    public const string BusyText = "Tidy-up is working on your games. Try again in a moment.";

    private readonly object _lock = new();
    private bool _busy;

    public bool IsBusy
    {
        get
        {
            lock (_lock)
            {
                return _busy;
            }
        }
    }

    /// <summary>False when a run is already going or a game is running.</summary>
    public bool TryBegin(Func<bool> gameRunning)
    {
        lock (_lock)
        {
            if (_busy || gameRunning())
            {
                return false;
            }

            _busy = true;
            return true;
        }
    }

    public void End()
    {
        lock (_lock)
        {
            _busy = false;
        }
    }

    /// <summary>Runs <paramref name="claim"/> (which takes the game slot) unless a run is working; false then.</summary>
    public bool TryClaimGame(Action claim)
    {
        lock (_lock)
        {
            if (_busy)
            {
                return false;
            }

            claim();
            return true;
        }
    }
}
