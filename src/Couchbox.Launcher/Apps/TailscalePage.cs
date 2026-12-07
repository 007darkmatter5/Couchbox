using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;

namespace Couchbox.Launcher.Apps;

public enum TailscaleView
{
    /// <summary>The card: what Tailscale is doing, and the buttons for it.</summary>
    Main,

    /// <summary>The PIN pad, for the action just chosen.</summary>
    Pin,

    /// <summary>"Sign out of Tailscale?" with Keep it first.</summary>
    ConfirmSignOut,

    /// <summary>The QR code and the web address, until the phone has finished (or it did not work).</summary>
    SignIn,
}

public sealed record TailscaleButton(string Id, string Label);

/// <summary>
/// The Tailscale page in Settings. It shows what the root helper says (never anything else), asks for the parental PIN for
/// every change the way the Store does, and polls the helper every 2 seconds only while the page is open.
/// </summary>
public sealed class TailscalePageModel : INavPage
{
    public const string SignInId = "sign-in";
    public const string ToggleId = "toggle";
    public const string WebDoorId = "web-door";
    public const string SignOutId = "sign-out";
    public const string KeepId = "keep";
    public const string ConfirmSignOutId = "confirm-sign-out";
    public const string CancelId = "cancel";
    public const string DoneId = "done";
    public const string TryAgainId = "try-again";

    public const string NotSignedInText = "Not signed in.";
    public const string NeedsSignInText = "Needs you to sign in again.";
    public const string OfflineText = "Can't reach your Tailscale network right now.";
    public const string DidNotWorkText = "That didn't work. Try again.";
    public const string WaitingText = "Waiting for you to finish signing in on your phone.";
    public const string ScanText = "Scan this with your phone, or type the address. Then sign in to Tailscale.";
    public const string StartingText = "Tailscale is starting…";
    public const string NotRunningText = "Tailscale isn't running right now. Try again in a minute.";
    public const string UnavailableText = "Tailscale isn't available right now.";
    public const string WebDoorHelp = "This is the only switch that opens web settings on your Tailscale network. Signing in there uses your web username and password.";

    private readonly ITailscaleClient _client;
    private readonly PinStore _pins;
    private readonly Func<Task>? _webDoorChanged;
    private string _action = string.Empty;
    private int _focus;
    private bool _failed;
    private bool _busy;

    public TailscalePageModel(ITailscaleClient client, PinStore pins, Func<Task>? webDoorChanged = null)
    {
        _client = client;
        _pins = pins;
        _webDoorChanged = webDoorChanged;
    }

    public event Action? Changed;

    /// <summary>What the helper last said. Null: it has not answered (yet).</summary>
    public TailscaleStatus? Status { get; private set; }

    /// <summary>True once the helper answered at least once, so the page can say "looking" before that.</summary>
    public bool Loaded { get; private set; }

    public TailscaleView View { get; private set; } = TailscaleView.Main;

    public PinFlowModel? Pin { get; private set; }

    /// <summary>A sentence after a change that did not work.</summary>
    public string? Notice { get; private set; }

    public bool Busy => _busy;

    /// <summary>The sign-in did not work (or ran out): the screen says so and offers Try again.</summary>
    public bool Failed => _failed;

    /// <summary>The last request. Tests await it.</summary>
    public Task Work { get; private set; } = Task.CompletedTask;

    private string State => Status?.State ?? string.Empty;

    // ---- what the page says ---------------------------------------------------------------

    public string Heading => View switch
    {
        TailscaleView.SignIn => "Sign in to Tailscale",
        TailscaleView.ConfirmSignOut => "Sign out of Tailscale?",
        _ => "Tailscale",
    };

    /// <summary>The login address without "https://", for big type.</summary>
    public string? LoginAddress => Status?.AuthUrl is { } url ? url.Replace("https://", string.Empty, StringComparison.Ordinal) : null;

    public string? Qr => Status?.Qr;

    /// <summary>The line under the heading on the card, or on the sign-in screen.</summary>
    public string StatusLine
    {
        get
        {
            if (View == TailscaleView.SignIn)
            {
                return _failed ? DidNotWorkText
                    : !Loaded || Status is null ? OfflineText
                    : Status.State == TailscaleStates.CantReach ? OfflineText
                    : WaitingText;
            }

            if (!Loaded)
            {
                return StartingText;
            }

            return State switch
            {
                TailscaleStates.NotSignedIn => NotSignedInText,
                TailscaleStates.NeedsSignInAgain => NeedsSignInText,
                TailscaleStates.CantReach => OfflineText,
                TailscaleStates.Starting => StartingText,
                TailscaleStates.Off => "Tailscale is off.",
                TailscaleStates.SignedIn => "Signed in as " + (Status?.Login ?? "your Tailscale account"),
                TailscaleStates.Waiting => WaitingText,
                TailscaleStates.Error => NotRunningText,
                _ => UnavailableText,
            };
        }
    }

    public bool ShowCard => Loaded && View == TailscaleView.Main && State is TailscaleStates.SignedIn or TailscaleStates.Off or TailscaleStates.CantReach;

    public string? SignedInLine => ShowCard && State != TailscaleStates.SignedIn && Status?.Login is { } login ? "Signed in as " + login : null;

    public string? DeviceLine => ShowCard && Status?.Device is { } device ? "This box is called " + device : null;

    /// <summary>The first address to use from another device: the MagicDNS name, as a link when the web switch is on.</summary>
    public string? NameAddress => ShowCard && Status?.DnsName is { } name ? (Status.WebDoor ? "http://" + name + "/" : name) : null;

    /// <summary>The 100.x number, as a backup.</summary>
    public string? BackupAddress => ShowCard && Status?.Ip4 is { } ip ? (Status.WebDoor ? "http://" + ip + "/" : ip) : null;

    public bool WebDoorOn => Status?.WebDoor == true;

    public string WebDoorLabel => WebDoorOn ? "Reach this page over Tailscale: On" : "Reach this page over Tailscale: Off";

    public string ToggleLabel => State == TailscaleStates.Off ? "Turn on" : "Turn off";

    public string ConfirmText => "This box leaves your Tailscale network. You can sign in again later.";

    public IReadOnlyList<TailscaleButton> Buttons => View switch
    {
        TailscaleView.ConfirmSignOut => [new(KeepId, "Keep it"), new(ConfirmSignOutId, "Sign out")],
        TailscaleView.SignIn when _failed => [new(TryAgainId, "Try again"), new(CancelId, "Cancel")],
        TailscaleView.SignIn => [new(CancelId, "Cancel"), new(DoneId, "Done")],
        TailscaleView.Pin => [],
        _ => MainButtons(),
    };

    private List<TailscaleButton> MainButtons()
    {
        if (!Loaded)
        {
            return [];
        }

        return State switch
        {
            TailscaleStates.NotSignedIn or TailscaleStates.NeedsSignInAgain => [new(SignInId, "Sign in")],
            TailscaleStates.Error => [new(TryAgainId, "Try again")],
            TailscaleStates.Off => [new(ToggleId, ToggleLabel), new(SignOutId, "Sign out")],
            TailscaleStates.SignedIn or TailscaleStates.CantReach => [new(ToggleId, ToggleLabel), new(WebDoorId, WebDoorLabel), new(SignOutId, "Sign out")],
            _ => [],
        };
    }

    public string? FocusId => Buttons.Count == 0 ? null : Buttons[Math.Clamp(_focus, 0, Buttons.Count - 1)].Id;

    // ---- looking at the helper ------------------------------------------------------------

    /// <summary>Called when the page opens and then every 2 seconds, only while the page is showing.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (View == TailscaleView.Pin)
        {
            // The PIN pad is up: nothing redraws under the person's fingers until it is answered or left.
            return;
        }

        var status = await _client.StatusAsync(ct);
        Apply(status);
    }

    private void Apply(TailscaleStatus? status)
    {
        Loaded = true;
        Status = status;
        switch (View)
        {
            case TailscaleView.Main when status?.State == TailscaleStates.Waiting:
                // Opened while a sign-in is on: show it.
                View = TailscaleView.SignIn;
                _failed = false;
                _focus = 0;
                break;
            case TailscaleView.SignIn:
                if (status?.State is TailscaleStates.SignedIn or TailscaleStates.Off or TailscaleStates.CantReach)
                {
                    // Done on the phone: on to the card by itself.
                    View = TailscaleView.Main;
                    _failed = false;
                    _focus = 0;
                }
                else if (status is null or { State: TailscaleStates.NotSignedIn or TailscaleStates.NeedsSignInAgain or TailscaleStates.Error } && !_busy)
                {
                    // The sign-in ended without anyone signing in (the time ran out, or it was stopped),
                    // or Tailscale itself stopped answering.
                    _failed = true;
                    _focus = 0;
                }

                break;
        }

        _focus = Math.Clamp(_focus, 0, Math.Max(0, Buttons.Count - 1));
        Changed?.Invoke();
    }

    // ---- input ----------------------------------------------------------------------------

    public bool Handle(NavCommand command)
    {
        if (View == TailscaleView.Pin && Pin is not null)
        {
            if (command == NavCommand.Back)
            {
                Leave();
                return true;
            }

            return Pin.Handle(command);
        }

        switch (command)
        {
            case NavCommand.Up:
            case NavCommand.Left:
                _focus = Math.Max(0, _focus - 1);
                break;
            case NavCommand.Down:
            case NavCommand.Right:
                _focus = Math.Min(Math.Max(0, Buttons.Count - 1), _focus + 1);
                break;
            case NavCommand.Select:
                if (FocusId is { } id)
                {
                    Press(id);
                }

                break;
            case NavCommand.Back:
                if (View == TailscaleView.ConfirmSignOut)
                {
                    Leave();
                    return true;
                }

                if (View == TailscaleView.SignIn)
                {
                    Press(CancelId);
                    return true;
                }

                // From the card, back to the Settings menu (the launcher's).
                return false;
        }

        Changed?.Invoke();
        return true;
    }

    public bool HandleText(string key) => View == TailscaleView.Pin && Pin?.HandleText(key) == true;

    /// <summary>A mouse click on a button.</summary>
    public void Activate(string id)
    {
        var index = Buttons.ToList().FindIndex(b => b.Id == id);
        if (index >= 0)
        {
            _focus = index;
            Press(id);
            Changed?.Invoke();
        }
    }

    private void Press(string id)
    {
        if (_busy)
        {
            return;
        }

        Notice = null;
        switch (id)
        {
            case SignInId:
            case TryAgainId:
                AskForPin(SignInId, "Enter your PIN to sign in to Tailscale");
                break;
            case ToggleId:
                AskForPin(ToggleId, State == TailscaleStates.Off ? "Enter your PIN to turn Tailscale on" : "Enter your PIN to turn Tailscale off");
                break;
            case WebDoorId:
                AskForPin(WebDoorId, WebDoorOn ? "Enter your PIN to close this page to Tailscale" : "Enter your PIN to open this page over Tailscale");
                break;
            case SignOutId:
                View = TailscaleView.ConfirmSignOut;
                _focus = 0; // Keep it is the safe answer and starts highlighted
                break;
            case ConfirmSignOutId:
                AskForPin(SignOutId, "Enter your PIN to sign out of Tailscale");
                break;
            case KeepId:
                Leave();
                break;
            case CancelId:
                Work = CancelAsync();
                break;
            case DoneId:
                Work = RefreshAsync();
                break;
        }
    }

    private void Leave()
    {
        DropPin();
        View = TailscaleView.Main;
        _focus = 0;
        Changed?.Invoke();
    }

    private void AskForPin(string action, string prompt)
    {
        _action = action;
        DropPin();
        // A session of its own: this PIN check never opens Settings.
        Pin = new PinFlowModel(_pins, new PinSession(), PinFlowMode.Unlock) { EnterPrompt = prompt };
        Pin.Finished += OnPinFinished;
        View = TailscaleView.Pin;
    }

    private void DropPin()
    {
        if (Pin is not null)
        {
            Pin.Finished -= OnPinFinished;
            Pin = null;
        }
    }

    private void OnPinFinished() => Work = RunActionAsync();

    private async Task RunActionAsync()
    {
        var action = _action;
        DropPin();
        _busy = true;
        View = action == SignInId ? TailscaleView.SignIn : TailscaleView.Main;
        _failed = false;
        _focus = 0;
        Changed?.Invoke();
        try
        {
            AppsResult result;
            switch (action)
            {
                case SignInId:
                    result = await _client.SignInAsync();
                    break;
                case ToggleId:
                    result = await _client.SetOnAsync(State == TailscaleStates.Off);
                    break;
                case WebDoorId:
                    result = await _client.SetWebDoorAsync(!WebDoorOn);
                    await TellWebDoorAsync();
                    break;
                default:
                    result = await _client.SignOutAsync();
                    await TellWebDoorAsync();
                    break;
            }

            if (result.Ok && result.Tailscale is { } status)
            {
                Status = status;
                Loaded = true;
                View = action == SignInId && status.State == TailscaleStates.Waiting ? TailscaleView.SignIn : TailscaleView.Main;
                if (action == SignInId && View == TailscaleView.Main)
                {
                    // Already signed in (or not waiting): show the card as it is.
                    _failed = false;
                }
            }
            else if (!result.Ok)
            {
                if (action == SignInId)
                {
                    View = TailscaleView.SignIn;
                    _failed = true;
                }
                else
                {
                    Notice = result.Message ?? TailscaleSentences.DidNotWork;
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            if (action == SignInId)
            {
                _failed = true;
            }
            else
            {
                Notice = TailscaleSentences.DidNotWork;
            }
        }
        finally
        {
            _busy = false;
            _focus = 0;
            Changed?.Invoke();
        }
    }

    // The launcher's door is told at once, so it does not wait for its own look every couple of seconds.
    private async Task TellWebDoorAsync()
    {
        if (_webDoorChanged is null)
        {
            return;
        }

        try
        {
            await _webDoorChanged();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The watcher looks again in a moment.
        }
    }

    private async Task CancelAsync()
    {
        _busy = true;
        try
        {
            var result = await _client.CancelSignInAsync();
            if (result.Tailscale is { } status)
            {
                Status = status;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Back on the card either way.
        }
        finally
        {
            _busy = false;
            View = TailscaleView.Main;
            _failed = false;
            _focus = 0;
            Changed?.Invoke();
        }
    }
}
