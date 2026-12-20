namespace Couchbox.Launcher.Apps.Host;

/// <summary>
/// A small corner card an installed piece app asks Couchbox to show on the Home and menu screens (Home 1.0: "Someone is at the door").
/// It never shows over a running game or video (those are separate full-screen windows) and it never makes a sound.
/// </summary>
/// <param name="AppId">The piece app that posted it.</param>
/// <param name="Key">Names one event (one doorbell ring). Posting the same key again only restarts the timer.</param>
/// <param name="Title">The bold line.</param>
/// <param name="Text">The second line.</param>
/// <param name="ImageUrl">A picture on the launcher's own address (the browser never talks to anything else), or null.</param>
/// <param name="OpenArg">What OK asks the app to open (the app's own words: a camera name), or null for a card that OK only closes.</param>
/// <param name="ShowFor">How long it stays when nobody answers.</param>
public sealed record PieceNotice(string AppId, string Key, string Title, string Text, string? ImageUrl, string? OpenArg, TimeSpan ShowFor);

/// <summary>The one corner card at a time. The screens ask it what to draw; the apps post to it. In memory only.</summary>
public sealed class PieceNotifications : IDisposable
{
    public static readonly TimeSpan MaxShowFor = TimeSpan.FromMinutes(2);

    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private PieceNotice? _current;
    private DateTimeOffset _until;
    private ITimer? _timer;
    private string? _dismissedKey;
    private (string AppId, string Arg)? _pendingOpen;

    public PieceNotifications(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <summary>Raised (from any thread) when the card appears, changes or goes away.</summary>
    public event Action? Changed;

    /// <summary>The card to draw now, or null. A card that ran out of time is gone even if nobody asked it to close.</summary>
    public PieceNotice? Current
    {
        get
        {
            lock (_gate)
            {
                if (_current is not null && _time.GetUtcNow() >= _until)
                {
                    _current = null;
                }

                return _current;
            }
        }
    }

    /// <summary>Shows a card. The same key while it is showing only restarts its timer; the key of a card that was closed with Back stays quiet for this ring.</summary>
    public bool Post(PieceNotice notice)
    {
        var show = notice.ShowFor <= TimeSpan.Zero ? TimeSpan.FromSeconds(30) : notice.ShowFor > MaxShowFor ? MaxShowFor : notice.ShowFor;
        lock (_gate)
        {
            if (_dismissedKey == notice.AppId + "/" + notice.Key)
            {
                return false;
            }

            var same = _current is not null && _current.AppId == notice.AppId && _current.Key == notice.Key && _time.GetUtcNow() < _until;
            _current = notice with { ShowFor = show };
            _until = _time.GetUtcNow() + show;
            _timer?.Dispose();
            _timer = _time.CreateTimer(_ => Expire(), null, show + TimeSpan.FromMilliseconds(100), Timeout.InfiniteTimeSpan);
            if (same)
            {
                return true;
            }
        }

        Raise();
        return true;
    }

    /// <summary>Closes the card (Back, or OK after it opened the app). The same ring does not bring it back.</summary>
    public void Dismiss()
    {
        lock (_gate)
        {
            if (_current is null)
            {
                return;
            }

            _dismissedKey = _current.AppId + "/" + _current.Key;
            _current = null;
            _timer?.Dispose();
            _timer = null;
        }

        Raise();
    }

    /// <summary>Raised when OK was pressed on a card: the app (screen already showing, or about to) opens what the card named.</summary>
    public event Action<string>? OpenRequested;

    /// <summary>OK on the card: closes it and asks its app to open what it named. False when there is no card.</summary>
    public bool Open()
    {
        PieceNotice? notice;
        lock (_gate)
        {
            notice = Current;
            if (notice is null)
            {
                return false;
            }

            _pendingOpen = notice.OpenArg is { } arg ? (notice.AppId, arg) : null;
        }

        Dismiss();
        if (notice.OpenArg is not null)
        {
            try
            {
                OpenRequested?.Invoke(notice.AppId);
            }
            catch (Exception)
            {
            }
        }

        return true;
    }

    /// <summary>The app takes what OK asked for (once). Null when nothing is waiting for that app.</summary>
    public string? TakeOpen(string appId)
    {
        lock (_gate)
        {
            if (_pendingOpen is { } pending && pending.AppId == appId)
            {
                _pendingOpen = null;
                return pending.Arg;
            }

            return null;
        }
    }

    /// <summary>Lets the same key show again (an app calls it when the thing that caused the card is over).</summary>
    public void Forget(string appId, string key)
    {
        lock (_gate)
        {
            if (_dismissedKey == appId + "/" + key)
            {
                _dismissedKey = null;
            }
        }
    }

    private void Expire()
    {
        lock (_gate)
        {
            if (_current is null || _time.GetUtcNow() < _until)
            {
                return;
            }

            _current = null;
        }

        Raise();
    }

    private void Raise()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception)
        {
            // A broken screen must never keep the app that posted from going on.
        }
    }

    public void Dispose() => _timer?.Dispose();
}

/// <summary>
/// An installed piece app that holds something the person may want to keep when the app is removed (Home 1.0: the Home Assistant connection).
/// The Store asks the question on its Remove screen and, if the answer is "forget", calls <see cref="Forget"/> before the removal starts.
/// What stays is whatever the app keeps in its <c>keep</c> folder (APPS/ID/keep); the removal leaves that folder alone.
/// </summary>
public interface IPieceRemoveChoice
{
    string AppId { get; }

    /// <summary>The words under "Remove X from this box?".</summary>
    string Question { get; }

    /// <summary>Label of the button that removes the app but keeps the saved thing ("Remove, keep connection").</summary>
    string KeepLabel { get; }

    /// <summary>Label of the button that removes the app and forgets the saved thing.</summary>
    string ForgetLabel { get; }

    /// <summary>Deletes what the app kept. Never throws.</summary>
    void Forget();
}
