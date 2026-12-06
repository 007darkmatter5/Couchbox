using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Remote;

namespace Couchbox.Launcher.Web;

/// <summary>The TV page for Web settings: one button (Turn on / Turn off) and, while on, the addresses and the one-time code.</summary>
public sealed class WebSettingsPageModel : INavPage
{
    private readonly WebSettingsService _web;
    private bool _busy;

    public WebSettingsPageModel(WebSettingsService web)
    {
        _web = web;
        Snapshot = web.Snapshot();
    }

    public WebSettingsSnapshot Snapshot { get; private set; }

    public event Action? Changed;

    public bool IsOn => Snapshot.On;

    public bool Busy => _busy || Snapshot.Door == DoorState.Starting;

    public string ButtonText => IsOn ? "Turn off" : "Turn on";

    public string? Error => Snapshot is { On: true, Door: DoorState.Failed } ? Snapshot.Error ?? WebSettingsService.BindFailed : null;

    public bool ShowCode => Snapshot is { On: true, Door: DoorState.Running, Code: not null };

    public string CodeLine => Snapshot.Code is { } code ? code : string.Empty;

    public string TimeLine => "Code ends in " + RemoteMode.FormatLeft(Snapshot.CodeLeft);

    public string AddressLine1 => "http://couchbox.local";

    public string? AddressLine2 => Snapshot.Ip is { } ip ? "http://" + ip : null;

    public void Refresh()
    {
        Snapshot = _web.Snapshot();
        Changed?.Invoke();
    }

    public bool Handle(NavCommand command)
    {
        // One button: every direction stays on it, Select presses it, Back is the launcher's.
        switch (command)
        {
            case NavCommand.Select:
                Press();
                return true;
            case NavCommand.Left:
            case NavCommand.Right:
            case NavCommand.Up:
            case NavCommand.Down:
                return true;
            default:
                return false;
        }
    }

    public bool HandleText(string key) => false;

    public void Press()
    {
        if (Busy)
        {
            return;
        }

        _busy = true;
        var turnOn = !IsOn;
        _ = Task.Run(async () =>
        {
            try
            {
                if (turnOn)
                {
                    await _web.TurnOnAsync();
                }
                else
                {
                    await _web.TurnOffAsync();
                }
            }
            finally
            {
                _busy = false;
                Refresh();
            }
        });
        Refresh();
    }
}
