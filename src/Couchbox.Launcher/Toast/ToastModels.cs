namespace Couchbox.Launcher.Toast;

/// <summary>Where a notification comes from. Each one has its own switch in Settings.</summary>
public enum ToastSource
{
    Other,
    Radarr,
    Sonarr,
    Lidarr,
    HomeAssistant,
    App,
}

/// <summary>What a notification is about, used to merge a burst of the same kind into one summary.</summary>
public enum ToastKind
{
    /// <summary>Plain message: shown as it is, never merged.</summary>
    Plain,

    /// <summary>A new movie, episode or album arrived.</summary>
    NewItem,

    /// <summary>A better copy of something replaced the old one.</summary>
    Upgrade,

    /// <summary>"Test" button of an app: shown at once, never merged, never counted as news.</summary>
    Test,
}

/// <summary>One thing somebody wants shown on the TV. Text is plain: it is drawn as glyphs, never as HTML.</summary>
/// <param name="Title">Short heading (at most 60 characters after cleaning).</param>
/// <param name="Message">The sentence (at most 160 characters after cleaning).</param>
/// <param name="Key">Same key within 10 minutes is shown once. Null: made from source, title and message.</param>
/// <param name="DurationSeconds">3 to 15, or null for the Settings value.</param>
/// <param name="AppId">For <see cref="ToastSource.App"/>: the Store app that sent it.</param>
/// <param name="Noun">For merged kinds: "movie", "episode" or "album" (plural by adding s), used by the summary.</param>
/// <param name="Name">For merged kinds: the short name listed in a summary ("Alien (1979)").</param>
/// <param name="Count">How many items this one request stands for (a season pack of 10 episodes is 10).</param>
public sealed record ToastRequest(
    string Title,
    string Message,
    ToastSource Source = ToastSource.Other,
    string? Key = null,
    int? DurationSeconds = null,
    string? AppId = null,
    ToastKind Kind = ToastKind.Plain,
    string? Noun = null,
    string? Name = null,
    int Count = 1);

/// <summary>What happened to a notification, as the Web Settings log shows it.</summary>
public enum ToastStatus
{
    /// <summary>On the TV now or waiting its turn.</summary>
    Shown,

    /// <summary>Kept back because Plex is playing or a game is running; counted in the catch-up toast afterwards.</summary>
    Held,

    /// <summary>Dropped on purpose: switched off, quiet hours, a repeat, too many.</summary>
    Suppressed,
}

/// <summary>The answer to <see cref="IToastSink.Post"/>.</summary>
/// <param name="Reason">Short word: "ok", "merged", "paused-plex", "paused-game", "quiet-hours", "source-off", "duplicate", "off", "queue-full".</param>
public sealed record ToastResult(ToastStatus Status, string Reason, int Queued = 0)
{
    public bool Shown => Status == ToastStatus.Shown;
}

/// <summary>One line of the "last 20" list.</summary>
public sealed record ToastLogEntry(DateTimeOffset At, ToastSource Source, string Title, string Message, ToastStatus Status, string Reason);

/// <summary>
/// What an app inside the launcher calls to put a notification on the TV. The service applies every rule (on/off, the app's own
/// switch, quiet hours, pauses, repeats, the queue); an app does no policy of its own.
/// </summary>
public interface IToastSink
{
    ToastResult Post(ToastRequest request);
}

public enum ToastCorner
{
    TopRight,
    TopLeft,
    BottomRight,
    BottomLeft,
}

/// <summary>The words a card shows and where.</summary>
public sealed record ToastCard(string Title, string Message, ToastCorner Corner, int Seconds);
