using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Install;

public enum InstallScreen
{
    Picker,
    Confirm1,
    Confirm2,
    Progress,
    Done,
    Failed,
}

/// <summary>
/// Install to this PC without the browser: which screen shows, which button has the highlight, and what each
/// press does. Back is always a cancel and never installs. Once the erase has been confirmed, every key is
/// ignored until the install ends (a cancel that stops halfway is more dangerous than letting it finish).
/// </summary>
public sealed class InstallModel : INavPage
{
    public const string Cancel = "Cancel";
    public const string Continue = "Continue";
    public const string DontInstall = "Don't install";
    public const string EraseAndInstall = "Erase and install";
    public const string Ok = "OK";

    private readonly InstallService _service;
    private InstallStatusFile? _status;
    private bool _restartAsked;

    public InstallModel(InstallService service)
    {
        _service = service;
        Disks = service.Plan.Disks;

        // A page that was reloaded mid-install goes back to its progress or its success screen.
        var running = service.Running();
        if (running is not null)
        {
            _status = running;
            Screen = running.State == InstallStatusFile.Done ? InstallScreen.Done : InstallScreen.Progress;
            return;
        }

        if (Disks.Count == 1)
        {
            Chosen = Disks[0];
            Screen = InstallScreen.Confirm1;
        }
    }

    public event Action? Changed;

    public IReadOnlyList<InstallDisk> Disks { get; }

    public InstallScreen Screen { get; private set; } = InstallScreen.Picker;

    public InstallDisk? Chosen { get; private set; }

    /// <summary>Which button has the highlight. On every confirm screen the safe one is 0.</summary>
    public int Focus { get; private set; }

    public bool Restarting => _restartAsked;

    /// <summary>Set when the person is done with the screen: back to the Settings menu.</summary>
    public bool LeaveRequested { get; private set; }

    public string Description => Chosen?.Description ?? string.Empty;

    public string StatusLine => InstallText.Progress(_status);

    public bool BootEntryFailed => _status?.BootEntryFailed == true;

    public string FailureLine => InstallText.Failure(_status);

    public IReadOnlyList<string> Buttons => Screen switch
    {
        InstallScreen.Picker => Disks.Select(d => d.Description).ToList(),
        InstallScreen.Confirm1 => new[] { Cancel, Continue },
        InstallScreen.Confirm2 => new[] { DontInstall, EraseAndInstall },
        InstallScreen.Done => _restartAsked ? Array.Empty<string>() : new[] { Ok },
        InstallScreen.Failed => new[] { Ok },
        _ => Array.Empty<string>(),
    };

    public bool Handle(NavCommand command)
    {
        switch (Screen)
        {
            case InstallScreen.Progress:
                // No cancel, no back. The poll moves the screen on.
                return true;
            case InstallScreen.Done:
                if (command == NavCommand.Select && !_restartAsked)
                {
                    _restartAsked = _service.RequestReboot();
                }

                break;
            case InstallScreen.Failed:
                if (command is NavCommand.Select or NavCommand.Back)
                {
                    LeaveRequested = true;
                }

                break;
            default:
                HandleChoice(command);
                break;
        }

        Changed?.Invoke();
        return true;
    }

    public bool HandleText(string key) => false;

    /// <summary>A mouse click on a button: highlight, then press.</summary>
    public void Click(int index)
    {
        if (index < 0 || index >= Buttons.Count)
        {
            return;
        }

        Focus = index;
        Handle(NavCommand.Select);
    }

    /// <summary>Called about once a second while the install runs.</summary>
    public void Refresh()
    {
        if (Screen != InstallScreen.Progress)
        {
            return;
        }

        var status = _service.ReadFresh();
        if (status is null)
        {
            return;
        }

        _status = status;
        if (status.State == InstallStatusFile.Done)
        {
            Screen = InstallScreen.Done;
            Focus = 0;
        }
        else if (status.State == InstallStatusFile.Failed)
        {
            Screen = InstallScreen.Failed;
            Focus = 0;
        }

        Changed?.Invoke();
    }

    private void HandleChoice(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Left:
            case NavCommand.Up:
                Focus = Math.Max(0, Focus - 1);
                break;
            case NavCommand.Right:
            case NavCommand.Down:
                Focus = Math.Min(Math.Max(0, Buttons.Count - 1), Focus + 1);
                break;
            case NavCommand.Back:
                LeaveRequested = true;
                break;
            case NavCommand.Select:
                Press();
                break;
        }
    }

    private void Press()
    {
        switch (Screen)
        {
            case InstallScreen.Picker:
                if (Focus < Disks.Count)
                {
                    Chosen = Disks[Focus];
                    Screen = InstallScreen.Confirm1;
                    Focus = 0;
                }

                break;
            case InstallScreen.Confirm1:
                if (Focus == 0)
                {
                    LeaveRequested = true;
                }
                else
                {
                    Screen = InstallScreen.Confirm2;
                    Focus = 0;
                }

                break;
            case InstallScreen.Confirm2:
                if (Focus == 0 || Chosen is null)
                {
                    LeaveRequested = true;
                }
                else if (_service.Start(Chosen))
                {
                    Screen = InstallScreen.Progress;
                    Focus = 0;
                }
                else
                {
                    // Nothing was written, so nothing was touched.
                    _status = new InstallStatusFile { State = InstallStatusFile.Failed };
                    Screen = InstallScreen.Failed;
                    Focus = 0;
                }

                break;
        }
    }
}
