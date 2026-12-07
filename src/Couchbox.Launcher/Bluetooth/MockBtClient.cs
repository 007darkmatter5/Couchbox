namespace Couchbox.Launcher.Bluetooth;

/// <summary>
/// COUCHBOX_BT_MOCK=1 (a radio with three paired devices, and a scripted set of nearby ones) or =noradio.
/// Time is counted in polls, one per page tick, so tests need no clock: devices show up over the first few
/// polls, the keyboard asks for a typed code, the speaker asks "Does the device show this number?", the
/// pad fails, and a session that is never finished times out after <see cref="SessionPolls"/> polls (120 s
/// on the page; tests lower it).
/// </summary>
public sealed class MockBtClient : IBtClient
{
    public const string Keyboard = "mock-keyboard";
    public const string Speaker = "mock-speaker";
    public const string Headphones = "mock-headphones";
    public const string Remote = "mock-remote";
    public const string BadPad = "mock-pad";

    private readonly object _gate = new();
    private readonly bool _radio;
    private readonly List<BtListItem> _known = [];
    private readonly List<BtFound> _nearby;
    private bool _active;
    private int _polls;
    private BtPairingState? _terminal;
    private BtFound? _pairing;
    private int _pairingPolls;
    private bool _awaitingConfirm;

    public MockBtClient(bool radio = true)
    {
        _radio = radio;
        if (radio)
        {
            _known.Add(new BtListItem("mock-xbox", "Xbox Wireless Controller", BtKind.Controller, true, 80));
            _known.Add(new BtListItem("mock-dualsense", "DualSense Wireless Controller", BtKind.Controller, true, 40));
            _known.Add(new BtListItem("mock-k380", "Logitech K380", BtKind.Keyboard, false, null));
        }

        _nearby =
        [
            new BtFound(Keyboard, "Wireless Keyboard", BtKind.Keyboard),
            new BtFound(Headphones, "Sony WH-1000XM5", BtKind.Headphones),
            new BtFound(Remote, "Smart TV Remote", BtKind.Remote),
            new BtFound(Speaker, "Kitchen Speaker", BtKind.Speaker),
            new BtFound(BadPad, "Game Pad", BtKind.Controller),
        ];
    }

    /// <summary>The mock for COUCHBOX_BT_MOCK: "noradio" has no Bluetooth, anything else has a radio.</summary>
    public static MockBtClient FromEnvironment(string? value) =>
        new(!string.Equals(value, "noradio", StringComparison.OrdinalIgnoreCase));

    public bool Unreachable { get; set; }

    /// <summary>Whether Done says sound is installed. Off, like the first milestone.</summary>
    public bool AudioReady { get; set; }

    /// <summary>How many polls a session lasts before it times out. 120 = two minutes at one poll a second.</summary>
    public int SessionPolls { get; set; } = 120;

    /// <summary>Polls before the next nearby device shows up (one device per poll, the first after one).</summary>
    public int PollsPerDevice { get; set; } = 1;

    public string TypedCode { get; set; } = "482913";

    public string ConfirmCode { get; set; } = "730264";

    /// <summary>What was asked, in order, for tests: "start", "cancel", "pair:x", "confirm:yes", "forget:x".</summary>
    public List<string> Calls { get; } = [];

    public bool SessionActive
    {
        get { lock (_gate) { return _active; } }
    }

    public Task<BtStatusInfo?> StatusAsync(CancellationToken ct = default) =>
        Task.FromResult<BtStatusInfo?>(Unreachable ? null : new BtStatusInfo(_radio, _radio, AudioReady));

    public Task<BtList?> ListAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            return Task.FromResult<BtList?>(Unreachable ? null : new BtList(_radio, AudioReady, _known.ToArray()));
        }
    }

    public Task<BtPairingState?> StartPairingAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            Calls.Add("start");
            if (Unreachable)
            {
                return Task.FromResult<BtPairingState?>(null);
            }

            if (!_radio)
            {
                return Task.FromResult<BtPairingState?>(new BtPairingState(BtPhase.Failed, Reason: BtFailReason.NoRadio));
            }

            _active = true;
            _polls = 0;
            _terminal = null;
            _pairing = null;
            _awaitingConfirm = false;
            return Task.FromResult<BtPairingState?>(Looking());
        }
    }

    public Task<BtPairingState?> PairingStatusAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (Unreachable)
            {
                return Task.FromResult<BtPairingState?>(null);
            }

            if (!_active)
            {
                return Task.FromResult<BtPairingState?>(_terminal ?? BtPairingState.Idle);
            }

            _polls++;
            if (_pairing is { } pairing)
            {
                return Task.FromResult<BtPairingState?>(StepPairing(pairing));
            }

            if (_polls >= SessionPolls)
            {
                return Task.FromResult<BtPairingState?>(Finish(new BtPairingState(BtPhase.Failed, Reason: BtFailReason.Timeout)));
            }

            return Task.FromResult<BtPairingState?>(Looking());
        }
    }

    public Task<BtPairingState?> PairAsync(string id, CancellationToken ct = default)
    {
        lock (_gate)
        {
            Calls.Add("pair:" + id);
            var device = _nearby.FirstOrDefault(d => d.Id == id);
            if (Unreachable || !_active || _pairing is not null || device is null || !Visible().Contains(device))
            {
                return Task.FromResult<BtPairingState?>(null);
            }

            _pairing = device;
            _pairingPolls = 0;
            _awaitingConfirm = false;
            return Task.FromResult<BtPairingState?>(new BtPairingState(BtPhase.Pairing, DeviceId: device.Id, Name: device.Name, Kind: device.Kind));
        }
    }

    public Task<BtPairingState?> ConfirmAsync(bool yes, CancellationToken ct = default)
    {
        lock (_gate)
        {
            Calls.Add("confirm:" + (yes ? "yes" : "no"));
            if (_pairing is not { } pairing || !_awaitingConfirm)
            {
                return Task.FromResult<BtPairingState?>(null);
            }

            _awaitingConfirm = false;
            return Task.FromResult<BtPairingState?>(yes
                ? Succeed(pairing)
                : Finish(new BtPairingState(BtPhase.Failed, Reason: BtFailReason.Refused)));
        }
    }

    public Task<BtPairingState?> CancelAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            Calls.Add("cancel");
            _active = false;
            _pairing = null;
            _terminal = null;
            _awaitingConfirm = false;
            return Task.FromResult<BtPairingState?>(Unreachable ? null : BtPairingState.Idle);
        }
    }

    public Task<bool> ForgetAsync(string id, CancellationToken ct = default)
    {
        lock (_gate)
        {
            Calls.Add("forget:" + id);
            return Task.FromResult(!Unreachable && _known.RemoveAll(d => d.Id == id) > 0);
        }
    }

    private IReadOnlyList<BtFound> Visible()
    {
        var count = Math.Min(_nearby.Count, Math.Max(0, _polls / Math.Max(1, PollsPerDevice)));
        return _nearby.Where(d => _known.All(k => k.Id != d.Id)).Take(count).ToArray();
    }

    private BtPairingState Looking() =>
        new(BtPhase.Looking, SecondsLeft: Math.Max(0, SessionPolls - _polls), Found: Visible());

    private BtPairingState Finish(BtPairingState terminal)
    {
        _active = false;
        _pairing = null;
        _terminal = terminal;
        return terminal;
    }

    private BtPairingState Succeed(BtFound device)
    {
        _known.Add(new BtListItem(device.Id, device.Name, device.Kind, true, null));
        return Finish(new BtPairingState(BtPhase.Done, DeviceId: device.Id, Name: device.Name, Kind: device.Kind, AudioReady: AudioReady));
    }

    private BtPairingState StepPairing(BtFound device)
    {
        _pairingPolls++;
        var pairing = new BtPairingState(BtPhase.Pairing, DeviceId: device.Id, Name: device.Name, Kind: device.Kind);
        switch (device.Id)
        {
            case BadPad:
                return _pairingPolls < 2 ? pairing : Finish(new BtPairingState(BtPhase.Failed, Reason: BtFailReason.Failed));
            case Keyboard:
                // Asks for a typed code for two polls, then the "keyboard" gets it right.
                if (_pairingPolls == 1)
                {
                    return pairing;
                }

                return _pairingPolls <= 3
                    ? new BtPairingState(BtPhase.Code, DeviceId: device.Id, Name: device.Name, Kind: device.Kind, CodeKind: BtCodeKind.TypeOnKeyboard, Code: TypedCode)
                    : Succeed(device);
            case Speaker:
                if (_pairingPolls == 1)
                {
                    return pairing;
                }

                _awaitingConfirm = true;
                return new BtPairingState(BtPhase.Code, DeviceId: device.Id, Name: device.Name, Kind: device.Kind, CodeKind: BtCodeKind.Confirm, Code: ConfirmCode);
            default:
                return _pairingPolls < 2 ? pairing : Succeed(device);
        }
    }
}
