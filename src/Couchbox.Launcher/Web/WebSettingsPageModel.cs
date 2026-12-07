using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Remote;

namespace Couchbox.Launcher.Web;

/// <summary>
/// The TV page for Web settings: two buttons (Turn on / Turn off, and Accounts) and, while on, the addresses and either
/// the one-time code (no accounts yet) or a line saying to sign in with an account.
/// </summary>
public sealed class WebSettingsPageModel : INavPage
{
    private readonly WebSettingsService _web;
    public const int ToggleButton = 0;
    public const int AccountsButton = 1;

    private readonly Action? _openAccounts;
    private bool _busy;

    public WebSettingsPageModel(WebSettingsService web, Action? openAccounts = null)
    {
        _web = web;
        _openAccounts = openAccounts;
        Snapshot = web.Snapshot();
    }

    /// <summary>Which button has the highlight: <see cref="ToggleButton"/> or <see cref="AccountsButton"/>.</summary>
    public int Focus { get; private set; }

    /// <summary>While on and running with accounts: the page shows no code.</summary>
    public bool ShowUseAccounts => Snapshot is { On: true, Door: DoorState.Running, UseAccounts: true };

    public string UseAccountsLine => Snapshot.AccountsUnreadable
        ? "The web accounts can't be read. Open Accounts to fix this."
        : "Sign in with a web account username and password.";

    public WebSettingsSnapshot Snapshot { get; private set; }

    public event Action? Changed;

    public bool IsOn => Snapshot.On;

    public bool Busy => _busy || Snapshot.Door == DoorState.Starting;

    public string ButtonText => IsOn ? "Turn off" : "Turn on";

    public string? Error => Snapshot is { On: true, Door: DoorState.Failed } ? Snapshot.Error ?? WebSettingsService.BindFailed : null;

    public bool ShowCode => Snapshot is { On: true, Door: DoorState.Running, Code: not null, UseAccounts: false };

    /// <summary>
    /// The home switch is off but the page is open over Tailscale and there is no account yet: the code is still needed
    /// there for the first visit, so it shows here too.
    /// </summary>
    public bool ShowTailnetCode => Snapshot is { On: false, Tailnet: true, Door: DoorState.Running, Code: not null, UseAccounts: false };

    public string CodeLine => Snapshot.Code is { } code ? code : string.Empty;

    public string TimeLine => "Code ends in " + RemoteMode.FormatLeft(Snapshot.CodeLeft);

    public string AddressLine1 => _web.NameAddress();

    public string? AddressLine2 => Snapshot.Ip is { } ip ? "http://" + ip : null;

    public void Refresh()
    {
        Snapshot = _web.Snapshot();
        Changed?.Invoke();
    }

    public bool Handle(NavCommand command)
    {
        // Up and Down move between the two buttons, Select presses the one with the highlight, Back is the launcher's.
        switch (command)
        {
            case NavCommand.Select:
                Activate(Focus);
                return true;
            case NavCommand.Left:
            case NavCommand.Up:
                Focus = ToggleButton;
                Changed?.Invoke();
                return true;
            case NavCommand.Right:
            case NavCommand.Down:
                Focus = AccountsButton;
                Changed?.Invoke();
                return true;
            default:
                return false;
        }
    }

    /// <summary>Highlight a button and press it (Select, or a click).</summary>
    public void Activate(int button)
    {
        Focus = button;
        if (button == AccountsButton)
        {
            _openAccounts?.Invoke();
        }
        else
        {
            Press();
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
