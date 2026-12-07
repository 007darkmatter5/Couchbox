using Couchbox.Launcher.Pin;

namespace Couchbox.Launcher.Web;

/// <summary>The LAN listener ("the door"): a second web host on the home network, started and stopped as one piece.</summary>
public interface IWebDoor
{
    /// <summary>Start listening. Returns null when it is open, or a short plain sentence when it could not be.</summary>
    Task<string?> StartAsync(int port, WebSettingsService owner);

    /// <summary>Stop listening at once and let go of the port. Safe to call when not started.</summary>
    Task StopAsync();
}

public enum DoorState
{
    Stopped,
    Starting,
    Running,
    Failed,
}

public enum SignInOutcome
{
    Ok,
    Wrong,
    PinLocked,
    PinNotSet,
    PinUnreadable,
    Off,

    /// <summary>Too many TV codes were used up by wrong tries: nothing is tried for a while.</summary>
    Throttled,

    /// <summary>Web accounts exist (or cannot be read): the PIN and TV code do not sign in any more.</summary>
    UseAccount,

    /// <summary>Too many wrong passwords for this name or on the box: see Wait. Same for known and unknown names.</summary>
    AccountLocked,
}

public sealed record SignInResult(SignInOutcome Outcome, string? Token = null, TimeSpan Wait = default, string? Username = null);

public enum FirstAccountOutcome
{
    Ok,

    /// <summary>The session is not a first-visit setup session.</summary>
    NotSetup,

    /// <summary>An account appeared meanwhile: the setup session is ended; sign in with an account.</summary>
    AccountsExist,

    /// <summary>The username or password was not acceptable: see Message.</summary>
    Invalid,
    Off,
    Failed,
}

public sealed record FirstAccountResult(FirstAccountOutcome Outcome, string? Message = null, string? Token = null, string? Username = null);

/// <summary>What the TV page shows. UseAccounts: accounts exist (or cannot be read), so there is no code to show.</summary>
public sealed record WebSettingsSnapshot(
    bool On,
    DoorState Door,
    string? Error,
    string? Code,
    TimeSpan CodeLeft,
    string? Ip,
    bool UseAccounts = false,
    bool AccountsUnreadable = false,
    bool Tailnet = false);

/// <summary>
/// Web settings: the on/off choice (off unless saved as on), the door, the one-time TV code and the computer sign-ins.
/// It never uses <see cref="PinSession"/>: the TV's "PIN was entered" flag has nothing to do with a computer sign-in.
/// </summary>
public sealed class WebSettingsService
{
    /// <summary>Three TV codes burned (15 wrong codes) within this long ...</summary>
    public static readonly TimeSpan BurnWindow = TimeSpan.FromMinutes(15);

    public const int MaxBurned = 3;

    /// <summary>... and web sign-in refuses everything for this long. Memory only: a restart forgets it.</summary>
    public static readonly TimeSpan Lockout = TimeSpan.FromMinutes(15);

    public const string BindFailed = "The web page could not start. Another program may be using the port.";

    private readonly WebSettingsPaths _paths;
    private readonly PinStore _pin;
    private readonly IWebDoor _door;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _signInLock = new();
    private readonly Func<string?> _address;
    private readonly TimeProvider _time;
    private readonly List<DateTimeOffset> _burns = [];
    private DateTimeOffset _lockedUntil;
    private bool _on;
    private DoorState _state = DoorState.Stopped;
    private string? _error;
    private readonly IHostNameSource _hostName;
    private readonly Func<bool> _tailnetWanted;
    private bool _tailnet;

    public WebSettingsService(
        WebSettingsPaths paths,
        PinStore pin,
        IWebDoor door,
        TimeProvider? time = null,
        int? port = null,
        Func<string?>? address = null,
        IHostNameSource? hostName = null,
        WebAccounts? accounts = null,
        Func<bool>? tailnetWanted = null)
    {
        _tailnetWanted = tailnetWanted ?? (() => false);
        _hostName = hostName ?? new HostNameSource();
        _paths = paths;
        _pin = pin;
        _door = door;
        _address = address ?? LanAddress.FindIpv4;
        _time = time ?? TimeProvider.System;
        Port = port ?? PortFromEnvironment();
        Code = new TvCode(time);
        Code.Burned += NoteBurnedCode;
        Sessions = new WebSessions(time);
        Accounts = accounts ?? new WebAccounts(paths, time);
        // Removing an account or changing its password ends its sign-ins; any account ends the first-visit setup sign-ins.
        Accounts.AccountEnded += OnAccountEnded;
        Accounts.Changed += OnAccountsChanged;
        // Changing the PIN, from the TV or from a computer, ends every computer sign-in.
        pin.PinChanged += EndSignIns;
    }

    public int Port { get; }

    public TvCode Code { get; }

    public WebSessions Sessions { get; }

    public WebAccounts Accounts { get; }

    /// <summary>Raised when something the TV page shows changed. May come from any thread.</summary>
    public event Action? Changed;

    /// <summary>The home-network Web settings switch. It never opens the tailnet.</summary>
    public bool IsOn => _on;

    /// <summary>The door is open for someone: the home switch is on, or the Tailscale web switch is on.</summary>
    public bool IsOpen => _on || _tailnet;

    /// <summary>The Tailscale web switch (with Tailscale installed) is what is keeping the door open, as last looked at.</summary>
    public bool TailnetOpen => _tailnet;

    /// <summary>
    /// Who may talk to the page. A tailnet address (100.64.0.0/10, fd7a:115c:a1e0::/48) only while the Tailscale web switch
    /// is on, looked at now; a home address only while the home switch is on. Anything else, never.
    /// </summary>
    public bool Admits(System.Net.IPAddress? remote)
    {
        if (TailnetAddress.IsTailnet(remote))
        {
            return SafeTailnetWanted();
        }

        return _on && PrivateAddress.IsPrivate(remote);
    }

    private bool SafeTailnetWanted()
    {
        try
        {
            return _tailnetWanted();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public DoorState Door => _state;

    public string? Error => _error;

    public static int PortFromEnvironment() =>
        int.TryParse(Environment.GetEnvironmentVariable("COUCHBOX_WEB_PORT"), out var port) && port is > 0 and <= 65535 ? port : 80;

    /// <summary>Missing, unreadable or anything but "on" is off.</summary>
    public bool ReadSavedState()
    {
        try
        {
            return File.Exists(_paths.StateFile) && File.ReadAllText(_paths.StateFile).Trim() == "on";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>At launcher start: open the door if it was left on. Never throws.</summary>
    public async Task StartupAsync()
    {
        _tailnet = SafeTailnetWanted();
        if (ReadSavedState())
        {
            await TurnOnCoreAsync(save: false);
        }
        else if (_tailnet)
        {
            await _gate.WaitAsync();
            try
            {
                await StartListenerAsync();
            }
            finally
            {
                _gate.Release();
            }

            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Looks at the Tailscale web switch again and opens or closes the door for it. Called every couple of seconds by the
    /// launcher and at once when the TV page changes the switch. Closing it ends every sign-in, so a tailnet sign-in
    /// can not come back to life if the door is opened again within the half hour.
    /// </summary>
    public async Task RefreshTailnetAsync()
    {
        var wanted = SafeTailnetWanted();
        if (wanted == _tailnet)
        {
            return;
        }

        await _gate.WaitAsync();
        try
        {
            if (wanted == _tailnet)
            {
                return;
            }

            _tailnet = wanted;
            if (wanted)
            {
                if (_state != DoorState.Running)
                {
                    await StartListenerAsync();
                }
            }
            else
            {
                Sessions.EndAll();
                Code.Discard();
                if (!_on)
                {
                    await StopDoorAsync();
                    _state = DoorState.Stopped;
                    _error = null;
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke();
    }

    // Opens the listener. Held under the gate by the caller.
    private async Task StartListenerAsync()
    {
        _state = DoorState.Starting;
        _error = null;
        Changed?.Invoke();
        string? failure;
        try
        {
            failure = await _door.StartAsync(Port, this);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-launcher: web settings could not start: {e.GetType().Name}: {e.Message}");
            failure = BindFailed;
        }

        if (failure is null)
        {
            _state = DoorState.Running;
        }
        else
        {
            Console.Error.WriteLine($"couchbox-launcher: web settings: {failure}");
            _state = DoorState.Failed;
            _error = failure;
        }
    }

    public Task TurnOnAsync() => TurnOnCoreAsync(save: true);

    private async Task TurnOnCoreAsync(bool save)
    {
        await _gate.WaitAsync();
        try
        {
            if (_on && _state is DoorState.Running)
            {
                return;
            }

            _on = true;
            if (save)
            {
                SaveState("on");
            }

            // Already listening because of the tailnet switch: nothing to restart.
            if (_state != DoorState.Running)
            {
                await StartListenerAsync();
            }
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke();
    }

    /// <summary>Close the port, end every sign-in and throw the code away.</summary>
    public async Task TurnOffAsync()
    {
        // Sign-ins end first, so nobody keeps working while the door closes.
        _on = false;
        Sessions.EndAll();
        Code.Discard();
        await _gate.WaitAsync();
        try
        {
            _on = false;
            SaveState("off");
            if (!_tailnet)
            {
                await StopDoorAsync();
                _state = DoorState.Stopped;
                _error = null;
            }

            Sessions.EndAll();
            Code.Discard();
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke();
    }

    /// <summary>The launcher is closing: let go of the port but keep the saved choice.</summary>
    public async Task ShutdownAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await StopDoorAsync();
            Sessions.EndAll();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task StopDoorAsync()
    {
        try
        {
            await _door.StopAsync();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-launcher: web settings did not stop cleanly: {e.GetType().Name}");
        }
    }

    private void SaveState(string text)
    {
        try
        {
            Directory.CreateDirectory(_paths.Directory);
            var temp = _paths.StateFile + ".tmp";
            File.WriteAllText(temp, text + "\n");
            File.Move(temp, _paths.StateFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("couchbox-launcher: could not save the web settings choice");
        }
    }

    /// <summary>What the TV page shows now. Asking also makes a new code if the old one ran out.</summary>
    public WebSettingsSnapshot Snapshot()
    {
        var accounts = Accounts.State();
        if (!IsOpen)
        {
            return new WebSettingsSnapshot(false, _state, null, null, TimeSpan.Zero, null);
        }

        // The address line is for the home switch; the tailnet switch has its own addresses on the Tailscale page.
        var ip = _on ? _address() : null;
        if (_state != DoorState.Running)
        {
            return new WebSettingsSnapshot(_on, _state, _error, null, TimeSpan.Zero, ip, Tailnet: _tailnet);
        }

        if (accounts != AccountsState.None)
        {
            // No code once there is an account: the people who sign in use a username and password.
            return new WebSettingsSnapshot(_on, _state, null, null, TimeSpan.Zero, ip, true, accounts == AccountsState.Unreadable, _tailnet);
        }

        var (code, left) = Code.Current();
        return new WebSettingsSnapshot(_on, _state, null, code, left, ip, Tailnet: _tailnet);
    }

    public string? Address() => _address();

    /// <summary>"http://name.local" with the name the box really publishes.</summary>
    public string NameAddress() => "http://" + _hostName.Current() + ".local";

    /// <summary>PIN and TV code. The PIN goes through the TV's own <see cref="PinStore.Verify"/> and lockout.</summary>
    public SignInResult SignIn(string? pin, string? code)
    {
        if (!IsOpen || _state != DoorState.Running)
        {
            return new SignInResult(SignInOutcome.Off);
        }

        if (Accounts.State() != AccountsState.None)
        {
            return new SignInResult(SignInOutcome.UseAccount);
        }

        SignInResult result;
        lock (_signInLock)
        {
            // Before anything is looked at, the PIN included: someone who knows the PIN gets no more tries.
            var wait = LockoutLeft();
            result = wait > TimeSpan.Zero ? new SignInResult(SignInOutcome.Throttled, Wait: wait) : SignInCore(pin, code);
        }

        // A used or replaced code shows on the TV at once.
        Changed?.Invoke();
        return result;
    }

    private SignInResult SignInCore(string? pin, string? code)
    {
        var status = _pin.Status();
        switch (status.State)
        {
            case PinState.NotSet:
                return new SignInResult(SignInOutcome.PinNotSet);
            case PinState.Unreadable:
                return new SignInResult(SignInOutcome.PinUnreadable);
            case PinState.Locked:
                return new SignInResult(SignInOutcome.PinLocked, Wait: status.Remaining);
        }

        if (!PinStore.IsValidPin(pin))
        {
            return new SignInResult(SignInOutcome.Wrong);
        }

        switch (_pin.Verify(pin!))
        {
            case PinResult.Correct:
                break;
            case PinResult.Locked:
                return new SignInResult(SignInOutcome.PinLocked, Wait: _pin.Status().Remaining);
            case PinResult.Unreadable:
                return new SignInResult(SignInOutcome.PinUnreadable);
            default:
                return new SignInResult(SignInOutcome.Wrong);
        }

        // The code is only tried once the PIN is right, so a wrong PIN tells nothing about the code.
        if (!Code.Check(code))
        {
            return new SignInResult(SignInOutcome.Wrong);
        }

        // An account may have been made on the TV while the PIN was being checked.
        if (Accounts.State() != AccountsState.None)
        {
            return new SignInResult(SignInOutcome.UseAccount);
        }

        Code.Consume();
        return new SignInResult(SignInOutcome.Ok, Sessions.Create(setup: true));
    }

    /// <summary>Username and password: the only sign-in once any account exists.</summary>
    public SignInResult SignInAccount(string? username, string? password)
    {
        if (!IsOpen || _state != DoorState.Running)
        {
            return new SignInResult(SignInOutcome.Off);
        }

        var verified = Accounts.Verify(username, password);
        switch (verified.Outcome)
        {
            case AccountVerifyOutcome.Ok:
                return new SignInResult(SignInOutcome.Ok, Sessions.Create(verified.Username), Username: verified.Username);
            case AccountVerifyOutcome.Locked:
                Console.WriteLine("couchbox-launcher: web password sign-in refused");
                return new SignInResult(SignInOutcome.AccountLocked, Wait: verified.Wait);
            default:
                Console.WriteLine("couchbox-launcher: web password sign-in refused");
                return new SignInResult(SignInOutcome.Wrong);
        }
    }

    /// <summary>
    /// The one thing a first-visit setup session can do. Works only while there are no accounts; the new account's
    /// session gets a new token and the setup session ends.
    /// </summary>
    public FirstAccountResult CreateFirstAccount(string? setupToken, string? username, string? password)
    {
        if (!IsOpen || _state != DoorState.Running)
        {
            return new FirstAccountResult(FirstAccountOutcome.Off);
        }

        if (Sessions.Get(setupToken) is not { Setup: true })
        {
            return new FirstAccountResult(FirstAccountOutcome.NotSetup);
        }

        var made = Accounts.Create(username, password, onlyFirst: true);
        switch (made.Outcome)
        {
            case AccountCreateOutcome.Ok:
                Sessions.End(setupToken);
                return new FirstAccountResult(FirstAccountOutcome.Ok, Token: Sessions.Create(made.Username), Username: made.Username);
            case AccountCreateOutcome.AccountsExist:
                Sessions.End(setupToken);
                return new FirstAccountResult(FirstAccountOutcome.AccountsExist, made.Message);
            case AccountCreateOutcome.BadUsername:
            case AccountCreateOutcome.BadPassword:
            case AccountCreateOutcome.Duplicate:
                return new FirstAccountResult(FirstAccountOutcome.Invalid, made.Message);
            default:
                return new FirstAccountResult(FirstAccountOutcome.Failed, made.Message);
        }
    }

    private void OnAccountEnded(string? username)
    {
        if (username is null)
        {
            Sessions.EndAll();
        }
        else
        {
            Sessions.EndAccount(username);
        }
    }

    private void OnAccountsChanged()
    {
        if (Accounts.State() != AccountsState.None)
        {
            Sessions.EndSetup();
        }

        Changed?.Invoke();
    }

    /// <summary>How long sign-in is refused for, or zero.</summary>
    public TimeSpan LockoutLeft()
    {
        lock (_burns)
        {
            var left = _lockedUntil - _time.GetUtcNow();
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    private void NoteBurnedCode()
    {
        lock (_burns)
        {
            var now = _time.GetUtcNow();
            _burns.RemoveAll(t => now - t >= BurnWindow);
            _burns.Add(now);
            if (_burns.Count >= MaxBurned)
            {
                _burns.Clear();
                _lockedUntil = now + Lockout;
            }
        }
    }

    private void EndSignIns()
    {
        Sessions.EndAll();
        Changed?.Invoke();
    }
}
