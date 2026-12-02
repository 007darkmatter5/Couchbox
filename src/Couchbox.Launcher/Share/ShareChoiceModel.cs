using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Share;

/// <summary>
/// The Help improve Couchbox screen without the browser: which buttons show, which has the highlight,
/// and what each press stores. First visit has No thanks then Share anonymously; once a choice is
/// stored there is one button (Share anonymously, or Stop sharing). Back on a first visit means No thanks.
/// </summary>
public sealed class ShareChoiceModel : INavPage
{
    public const string NoId = "no";
    public const string ShareId = "share";
    public const string StopId = "stop";

    public const string Off = "Sharing is off";
    public const string On = "Sharing is on";

    public static readonly string[] Consent =
    [
        "If you say yes, this box sends anonymous information to help make Couchbox better. Only the person who makes Couchbox can see it.",
        "It goes over the internet to couchbox-intake.lv426.cloud: a short check-in about once a day, and a report if Couchbox or its updater crashes, or an update fails or is undone.",
        "This is not tied to your name. A random ID is used instead. The kind of machine (for example an Intel PC or a Pi 5) can still identify a box.",
        "What is sent: the random ID; the Couchbox version; whether this is a PC or a Pi, and which model; whether video is Intel Quick Sync or software only; the time it was sent; and crash details, with secrets and addresses removed.",
        "Never sent: Wi-Fi names or passwords, IP addresses, Plex server names, ROM or game titles, or the full Status hardware report.",
        "Stop sharing stops sending right away. Crash reports are kept 90 days, and a box's check-ins until it has not been seen for 180 days.",
    ];

    public const string PinLine = "A parental PIN is not in Couchbox yet. When it is, this setting will sit behind it.";

    private readonly ShareChoiceService _share;
    private int _index;

    public ShareChoiceModel(ShareChoiceService share) => _share = share;

    /// <summary>Raised when the state changed and the page should redraw.</summary>
    public event Action? Changed;

    /// <summary>Set when a press or Back means the person is done with the screen.</summary>
    public bool LeaveRequested { get; private set; }

    public string Status => _share.Sharing ? On : Off;

    public IReadOnlyList<string> Buttons => _share.Read() switch
    {
        null => new[] { NoId, ShareId },
        { Sharing: true } => new[] { StopId },
        _ => new[] { ShareId },
    };

    public string FocusId => Buttons[Math.Clamp(_index, 0, Buttons.Count - 1)];

    public static string Label(string id) => id switch
    {
        NoId => "No thanks",
        ShareId => "Share anonymously",
        _ => "Stop sharing",
    };

    /// <summary>The page was left. Clears the first-boot flag; true if that means the tiles.</summary>
    public bool Leave()
    {
        LeaveRequested = false;
        var home = _share.BootAskActive;
        _share.BootAskActive = false;
        return home;
    }

    public bool Handle(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Left:
            case NavCommand.Up:
                _index = Math.Max(0, _index - 1);
                break;
            case NavCommand.Right:
            case NavCommand.Down:
                _index = Math.Min(Buttons.Count - 1, _index + 1);
                break;
            case NavCommand.Select:
                Press(FocusId);
                return true;
            case NavCommand.Back:
                // With a stored choice Back only leaves; on a first visit it means No thanks.
                if (_share.ShouldAskAtBoot())
                {
                    _share.Decline();
                }

                LeaveRequested = true;
                break;
        }

        Changed?.Invoke();
        return true;
    }

    public bool HandleText(string key) => false;

    /// <summary>A mouse click: highlight, then press.</summary>
    public void Click(string id)
    {
        if (Buttons.Contains(id))
        {
            Press(id);
        }
    }

    private void Press(string id)
    {
        switch (id)
        {
            case NoId:
                _share.Decline();
                LeaveRequested = true;
                break;
            case ShareId:
                _share.Accept();
                break;
            default:
                _share.Decline();
                break;
        }

        _index = 0;
        Changed?.Invoke();
    }
}
