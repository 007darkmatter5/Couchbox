using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Diagnostics;

/// <summary>One scroll request: a comfortable chunk (line) or nearly a screen (page), up (-1) or down (+1).</summary>
public readonly record struct ReportScroll(int Direction, bool Page);

/// <summary>The three buttons under the report, top to bottom.</summary>
public enum StatusButton
{
    Refresh,
    PlaySound,
    CanRun,
}

/// <summary>
/// What the Status page shows and how the remote drives it. Left and Right always move a page. Down moves
/// the highlight Refresh report -> Play test sound -> What this box can run and Up moves it back;
/// Down on the last button and Up on the first scroll a chunk. Select presses Refresh report or Play test sound
/// (the launcher opens the new screen for the last button). Back is left to the launcher (it returns to the Settings grid).
/// Opening the page only reads latest.txt; a new report is collected only when Refresh report is pressed,
/// and the test sound plays only when Play test sound is pressed. The two never run at the same time:
/// a press while the other is busy says so in the one message line above the report.
/// </summary>
public sealed class StatusReportModel : INavPage
{
    /// <summary>How long a refresh may take before the page gives up waiting.</summary>
    public static readonly TimeSpan CollectTimeout = TimeSpan.FromSeconds(120);

    /// <summary>How long the request may sit unclaimed before the page says it did not start.</summary>
    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);

    public const string CollectingMessage = "Collecting a new hardware report.";
    public const string NoReportMessage =
        "There is no hardware report yet. Couchbox writes one a few seconds after it starts. Press Refresh report to collect one.";
    public const string UnreadableMessage = "Couldn't read the hardware report. Press Refresh report to try again.";
    public const string CouldNotAskMessage = "Couldn't ask for a new hardware report right now. Try again in a moment.";
    public const string StillCollectingMessage = "Still collecting. This can take up to a minute.";
    public const string CollectFailedMessage = "Couldn't collect a new hardware report. Try again in a moment.";
    public const string DidNotStartMessage = "The new hardware report didn't start. Try again in a moment.";
    public const string TooSlowMessage = "The new hardware report is taking too long. Try again in a minute.";

    /// <summary>How long the sound request may sit unclaimed before the page says it did not start.</summary>
    public static readonly TimeSpan SoundStartTimeout = TimeSpan.FromSeconds(10);

    /// <summary>How long the test sound may take before the page gives up waiting.</summary>
    public static readonly TimeSpan SoundTimeout = TimeSpan.FromSeconds(30);

    public const string SoundStartingMessage = "Playing a short test sound...";
    public const string SoundStillPlayingMessage = "The test sound is still playing.";
    public const string SoundCouldNotAskMessage = "Couldn't start the test sound right now. Try again in a moment.";
    public const string SoundDidNotStartMessage = "The test sound didn't start. Try again in a moment.";
    public const string SoundTooSlowMessage = "The test sound is taking too long. Try again in a minute.";
    public const string SoundDoneMessage = "Played the test sound.";
    public const string SoundFailedMessage = "Couldn't play the test sound.";
    public const string SoundWhileCollectingMessage = "A new hardware report is being collected. Try the test sound in a moment.";
    public const string CollectWhileSoundMessage = "The test sound is still playing. Try again in a moment.";

    private readonly HardwareReportService _reports;
    private readonly SoundTestService _sound;
    private readonly TimeProvider _time;
    private long _startedAt;
    private DateTimeOffset _startedTime;
    private long _soundStartedAt;
    private DateTimeOffset _soundStartedTime;

    public StatusReportModel(HardwareReportService reports, TimeProvider? time = null, SoundTestService? sound = null)
    {
        _reports = reports;
        _time = time ?? TimeProvider.System;
        _sound = sound ?? new SoundTestService(SoundPaths.Default);
    }

    /// <summary>True while a test sound has been asked for and has not finished.</summary>
    public bool SoundRunning { get; private set; }

    /// <summary>True while the page has something to poll for (a report or a test sound).</summary>
    public bool Busy => Collecting || SoundRunning;

    /// <summary>The report text, or null when there is none to show.</summary>
    public string? Text { get; private set; }

    /// <summary>One plain line above the report.</summary>
    public string Message { get; private set; } = string.Empty;

    public bool Collecting { get; private set; }

    public int ScrollCount { get; private set; }

    public ReportScroll? LastScroll { get; private set; }

    /// <summary>Which button has the highlight. Opening the page starts on Refresh report.</summary>
    public StatusButton Focus { get; private set; } = StatusButton.Refresh;

    public event Action? Changed;

    public event Action<ReportScroll>? ScrollRequested;

    /// <summary>Show what is on disk. Does not collect anything.</summary>
    public void Load()
    {
        var read = _reports.ReadLatestForStatus();
        switch (read.Kind)
        {
            case ReportReadKind.Ok:
                Text = read.Text;
                Message = $"Report from {read.WrittenAt:yyyy-MM-dd HH:mm} UTC. Press Enter or A to collect a new one.";
                break;
            case ReportReadKind.Missing:
                Text = null;
                Message = NoReportMessage;
                break;
            default:
                Text = null;
                Message = UnreadableMessage;
                break;
        }

        Changed?.Invoke();
    }

    /// <summary>Ask the root collector for a new report. Returns at once; <see cref="Tick"/> picks up the result.</summary>
    public void Refresh()
    {
        if (Collecting)
        {
            Message = StillCollectingMessage;
            Changed?.Invoke();
            return;
        }

        if (SoundRunning)
        {
            Message = CollectWhileSoundMessage;
            Changed?.Invoke();
            return;
        }

        var now = _time.GetUtcNow();
        if (!_reports.RequestRefresh())
        {
            Message = CouldNotAskMessage;
            Changed?.Invoke();
            return;
        }

        _startedAt = now.ToUnixTimeSeconds();
        _startedTime = now;
        Collecting = true;
        Message = CollectingMessage;
        Changed?.Invoke();
    }

    /// <summary>Called about once a second while collecting. Never blocks.</summary>
    public void Tick()
    {
        if (SoundRunning)
        {
            TickSound();
        }

        if (!Collecting)
        {
            return;
        }

        var status = _reports.ReadStatus();
        var elapsed = _time.GetUtcNow() - _startedTime;

        // Only a status written after the request counts; an older one is from an earlier run.
        if (status is not null && status.At >= _startedAt && status.State == "done")
        {
            Collecting = false;
            var read = _reports.ReadLatestForStatus();
            if (read.Kind == ReportReadKind.Ok)
            {
                Text = read.Text;
                Message = $"New hardware report collected at {read.WrittenAt:HH:mm} UTC.";
            }
            else
            {
                Message = UnreadableMessage;
            }

            Changed?.Invoke();
            return;
        }

        if (status is not null && status.At >= _startedAt && status.State == "failed")
        {
            Finish(CollectFailedMessage);
        }
        else if (elapsed >= CollectTimeout)
        {
            Finish(TooSlowMessage);
        }
        else if (elapsed >= StartTimeout && _reports.RequestPending && (status is null || status.At < _startedAt))
        {
            Finish(DidNotStartMessage);
        }
    }

    private void Finish(string message)
    {
        Collecting = false;
        Message = message;
        Changed?.Invoke();
    }

    private static string Playing(string? label) =>
        string.IsNullOrWhiteSpace(label) ? SoundStartingMessage : $"Playing a short test sound on {label}...";

    /// <summary>Ask the root helper to play the chime on the chosen output. Returns at once; <see cref="Tick"/> picks up the result.</summary>
    public void PlaySound()
    {
        if (SoundRunning)
        {
            Message = SoundStillPlayingMessage;
            Changed?.Invoke();
            return;
        }

        if (Collecting)
        {
            Message = SoundWhileCollectingMessage;
            Changed?.Invoke();
            return;
        }

        var now = _time.GetUtcNow();
        if (!_sound.RequestTest())
        {
            Message = SoundCouldNotAskMessage;
            Changed?.Invoke();
            return;
        }

        _soundStartedAt = now.ToUnixTimeSeconds();
        _soundStartedTime = now;
        SoundRunning = true;
        Message = Playing(_sound.ReadOutputLabel());
        Changed?.Invoke();
    }

    private void TickSound()
    {
        var status = _sound.ReadStatus();
        var elapsed = _time.GetUtcNow() - _soundStartedTime;

        // Only a status written after the request counts; an older one is from an earlier test.
        if (status is not null && status.At >= _soundStartedAt)
        {
            if (status.State == "running")
            {
                var message = Playing(string.IsNullOrEmpty(status.Label) ? _sound.ReadOutputLabel() : status.Label);
                if (message != Message)
                {
                    Message = message;
                    Changed?.Invoke();
                }

                if (elapsed < SoundTimeout)
                {
                    return;
                }
            }
            else
            {
                var fallback = status.State == "done" ? SoundDoneMessage : SoundFailedMessage;
                FinishSound(status.Message.Length > 0 ? status.Message : fallback);
                return;
            }
        }

        if (elapsed >= SoundTimeout)
        {
            FinishSound(SoundTooSlowMessage);
        }
        else if (elapsed >= SoundStartTimeout && _sound.RequestPending && (status is null || status.At < _soundStartedAt))
        {
            FinishSound(SoundDidNotStartMessage);
        }
    }

    private void FinishSound(string message)
    {
        SoundRunning = false;
        Message = message;
        Changed?.Invoke();
    }

    /// <summary>Move the highlight (also used when the browser focus moves, e.g. with Tab).</summary>
    public void FocusButton(StatusButton button)
    {
        if (Focus != button)
        {
            Focus = button;
            Changed?.Invoke();
        }
    }

    public bool Handle(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Up:
                if (Focus != StatusButton.Refresh)
                {
                    FocusButton(Focus == StatusButton.CanRun ? StatusButton.PlaySound : StatusButton.Refresh);
                }
                else
                {
                    Scroll(new ReportScroll(-1, false));
                }

                return true;
            case NavCommand.Down:
                if (Focus != StatusButton.CanRun)
                {
                    FocusButton(Focus == StatusButton.Refresh ? StatusButton.PlaySound : StatusButton.CanRun);
                }
                else
                {
                    Scroll(new ReportScroll(1, false));
                }

                return true;
            case NavCommand.Left:
                Scroll(new ReportScroll(-1, true));
                return true;
            case NavCommand.Right:
                Scroll(new ReportScroll(1, true));
                return true;
            case NavCommand.Select:
                // On "What this box can run" the launcher opens the new screen; nothing to do here.
                if (Focus == StatusButton.Refresh)
                {
                    Refresh();
                }
                else if (Focus == StatusButton.PlaySound)
                {
                    PlaySound();
                }

                return true;
            default:
                return false;
        }
    }

    public bool HandleText(string key) => false;

    private void Scroll(ReportScroll scroll)
    {
        LastScroll = scroll;
        ScrollCount++;
        ScrollRequested?.Invoke(scroll);
    }
}
