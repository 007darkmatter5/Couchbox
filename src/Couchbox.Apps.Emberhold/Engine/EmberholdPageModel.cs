using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;

namespace Couchbox.Apps.Emberhold;

/// <summary>What the Emberhold screen is doing.</summary>
public enum EmberholdState
{
    /// <summary>Nothing started yet.</summary>
    Idle,

    /// <summary>"Opening Emberhold…": the start has been asked for.</summary>
    Opening,

    /// <summary>Emberhold is up in front. The screen stays behind it until it ends.</summary>
    Playing,

    /// <summary>It did not start (or stopped at once): a plain line and one button, Back to Home.</summary>
    Failed,

    /// <summary>It is over, or was never going to start: the screen asks to go Home.</summary>
    Done,
}

/// <summary>
/// The one screen of Emberhold: a short loading card, then the game in front, then Home. When the game cannot start (the program is
/// missing or damaged, another app is running, the disk is full) it says so in one line with a Back to Home button: never a hang or a blank screen.
/// </summary>
public sealed class EmberholdPageModel(GamePlayer player, AppsPaths apps) : INavPage, IDisposable
{
    public const string Title = "Emberhold";
    public const string OpeningText = "Opening Emberhold…";
    public const string PlayingText = "Playing Emberhold";
    public const string ClosingText = "Closing Emberhold…";
    public const string DidNotStartText = "Emberhold didn't start. Go back to Home and try again. If it keeps happening, remove it in the Store and install it again.";
    public const string BusyText = "Something else is open right now. Close it first, then open Emberhold.";
    public const string BackButtonId = "back";
    public const string BackButtonLabel = "Back to Home";

    private readonly CancellationTokenSource _stop = new();
    private bool _started;
    private bool _disposed;

    public event Action? Changed;

    /// <summary>Raised once when the screen is finished and Couchbox Home should come back.</summary>
    public event Action? LeaveRequested;

    public EmberholdState State { get; private set; }

    /// <summary>The one line shown when it did not start; null otherwise.</summary>
    public string? Problem { get; private set; }

    public bool Closing => State == EmberholdState.Playing && player.Closing;

    public string CardText => State switch
    {
        EmberholdState.Playing => Closing ? ClosingText : PlayingText,
        _ => OpeningText,
    };

    public bool ShowBack => State == EmberholdState.Failed;

    /// <summary>Starts Emberhold once. A second call (the page drawn again) does nothing.</summary>
    public async Task StartAsync()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        player.Changed += OnPlayerChanged;
        State = EmberholdState.Opening;
        Changed?.Invoke();
        // A short beat so the card is on screen before the game covers it.
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(400), _stop.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        LaunchOutcome outcome;
        try
        {
            outcome = await player.LaunchAsync(EmberholdEngine.Entry(apps), _stop.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            outcome = LaunchOutcome.Unavailable;
        }

        if (_disposed)
        {
            // The page was left while the game was starting: it must not stay up behind Couchbox.
            if (outcome == LaunchOutcome.Started)
            {
                await player.EndAsync();
            }

            return;
        }

        if (outcome == LaunchOutcome.Started)
        {
            State = EmberholdState.Playing;
            // It may already be over (a very quick exit): then Home comes straight back, with the line if it did not start.
            OnPlayerChanged();
            return;
        }

        Fail(outcome == LaunchOutcome.Busy ? BusyText : DidNotStartText);
    }

    private void OnPlayerChanged()
    {
        if (_disposed)
        {
            return;
        }

        if (State == EmberholdState.Playing && !player.IsPlaying && !player.Closing)
        {
            if (player.DidNotStart)
            {
                player.ClearNotice();
                Fail(DidNotStartText);
                return;
            }

            State = EmberholdState.Done;
            Changed?.Invoke();
            LeaveRequested?.Invoke();
            return;
        }

        Changed?.Invoke();
    }

    private void Fail(string text)
    {
        State = EmberholdState.Failed;
        Problem = text;
        Changed?.Invoke();
    }

    /// <summary>Back to Home from the button.</summary>
    public void GoHome()
    {
        if (State is EmberholdState.Failed or EmberholdState.Done)
        {
            LeaveRequested?.Invoke();
        }
    }

    public bool Handle(NavCommand command)
    {
        if (State == EmberholdState.Failed && command == NavCommand.Select)
        {
            GoHome();
            return true;
        }

        // The arrows have nowhere to go (one button); Back and Home are the launcher's.
        return State == EmberholdState.Failed && command is NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right;
    }

    public bool HandleText(string key) => false;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        player.Changed -= OnPlayerChanged;
        try
        {
            _stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
