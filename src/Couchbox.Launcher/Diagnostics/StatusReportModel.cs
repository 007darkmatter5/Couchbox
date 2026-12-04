using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Diagnostics;

/// <summary>One scroll request: a comfortable chunk (line) or nearly a screen (page), up (-1) or down (+1).</summary>
public readonly record struct ReportScroll(int Direction, bool Page);

/// <summary>The two buttons under the report, top to bottom.</summary>
public enum StatusButton
{
    Refresh,
    CanRun,
}

/// <summary>
/// What the Status page shows and how the remote drives it. Left and Right always move a page. Down on
/// Refresh report moves the highlight to "What this box can run" and Up on that button moves it back;
/// otherwise Up and Down scroll a chunk. Select presses Refresh report (the launcher opens the new screen
/// for the other button). Back is left to the launcher (it returns to the tiles).
/// Opening the page only reads latest.txt; a new report is collected only when Refresh report is pressed.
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

    private readonly HardwareReportService _reports;
    private readonly TimeProvider _time;
    private long _startedAt;
    private DateTimeOffset _startedTime;

    public StatusReportModel(HardwareReportService reports, TimeProvider? time = null)
    {
        _reports = reports;
        _time = time ?? TimeProvider.System;
    }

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
        var read = _reports.ReadLatest();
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
            var read = _reports.ReadLatest();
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
                if (Focus == StatusButton.CanRun)
                {
                    FocusButton(StatusButton.Refresh);
                }
                else
                {
                    Scroll(new ReportScroll(-1, false));
                }

                return true;
            case NavCommand.Down:
                if (Focus == StatusButton.Refresh)
                {
                    FocusButton(StatusButton.CanRun);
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
                // On "What this box can run" the launcher opens the new screen; nothing to refresh.
                if (Focus == StatusButton.Refresh)
                {
                    Refresh();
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
