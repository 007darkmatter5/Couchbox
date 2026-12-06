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
}

public sealed record SignInResult(SignInOutcome Outcome, string? Token = null, TimeSpan Wait = default);

/// <summary>What the TV page shows.</summary>
public sealed record WebSettingsSnapshot(bool On, DoorState Door, string? Error, string? Code, TimeSpan CodeLeft, string? Ip);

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

    public WebSettingsService(
        WebSettingsPaths paths,
        PinStore pin,
        IWebDoor door,
        TimeProvider? time = null,
        int? port = null,
        Func<string?>? address = null,
        IHostNameSource? hostName = null)
    {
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
        // Changing the PIN, from the TV or from a computer, ends every computer sign-in.
        pin.PinChanged += EndSignIns;
    }

    public int Port { get; }

    public TvCode Code { get; }

    public WebSessions Sessions { get; }

    /// <summary>Raised when something the TV page shows changed. May come from any thread.</summary>
    public event Action? Changed;

    public bool IsOn => _on;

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
        if (ReadSavedState())
        {
            await TurnOnCoreAsync(save: false);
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
            await StopDoorAsync();
            _state = DoorState.Stopped;
            _error = null;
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
        if (!_on)
        {
            return new WebSettingsSnapshot(false, _state, null, null, TimeSpan.Zero, null);
        }

        if (_state != DoorState.Running)
        {
            return new WebSettingsSnapshot(true, _state, _error, null, TimeSpan.Zero, _address());
        }

        var (code, left) = Code.Current();
        return new WebSettingsSnapshot(true, _state, null, code, left, _address());
    }

    public string? Address() => _address();

    /// <summary>"http://name.local" with the name the box really publishes.</summary>
    public string NameAddress() => "http://" + _hostName.Current() + ".local";

    /// <summary>PIN and TV code. The PIN goes through the TV's own <see cref="PinStore.Verify"/> and lockout.</summary>
    public SignInResult SignIn(string? pin, string? code)
    {
        if (!_on || _state != DoorState.Running)
        {
            return new SignInResult(SignInOutcome.Off);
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

        Code.Consume();
        return new SignInResult(SignInOutcome.Ok, Sessions.Create());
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
