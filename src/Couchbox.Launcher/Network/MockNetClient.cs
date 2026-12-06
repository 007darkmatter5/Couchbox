namespace Couchbox.Launcher.Network;

/// <summary>
/// An in-process stand-in for the privileged service, for screenshots and tests without hardware
/// (COUCHBOX_NET_MOCK=1, or =nowifi for a box with no Wi-Fi adapter). It follows the same rules:
/// Manual settings are on trial for a minute and go back unless confirmed.
/// The Wi-Fi password "wrongpass" is
/// refused, "Hallway" never connects, and "Corp (work)" is a network type Couchbox can't join.
/// </summary>
public sealed class MockNetClient : INetClient
{
    private const string ReachableGateway = "192.168.1.1";

    private readonly object _gate = new();
    private readonly TimeProvider _time;
    private readonly bool _wifi;
    private ConnectionConfig _wired = ConnectionConfig.Automatic;
    private ConnectionConfig _wifiConfig = ConnectionConfig.Automatic;
    private string? _ssid;
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private string? _pendingInterface;
    private ConnectionConfig? _previous;
    private long _started;
    private bool _reverted;

    public MockNetClient(TimeProvider? time = null, bool wifi = true, string? connectedSsid = "Home Wi-Fi")
    {
        _time = time ?? TimeProvider.System;
        _wifi = wifi;
        if (wifi && connectedSsid is not null)
        {
            _ssid = connectedSsid;
            _known.Add(connectedSsid);
        }
    }

    /// <summary>How long connect pretends to take.</summary>
    public TimeSpan Delay { get; set; } = TimeSpan.Zero;

    public static MockNetClient FromEnvironment(string? value) =>
        new(wifi: !string.Equals(value, "nowifi", StringComparison.OrdinalIgnoreCase)) { Delay = TimeSpan.FromMilliseconds(900) };

    public Task<NetStatus?> GetStatusAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            Tick();
            var list = new List<NetInterface>
            {
                Describe("eth0", NetKind.Wired, "Wired", _wired, LinkState.Connected, null, 42),
            };
            if (_wifi)
            {
                list.Add(Describe(
                    "wlan0",
                    NetKind.Wifi,
                    "Wi-Fi",
                    _wifiConfig,
                    _ssid is null ? LinkState.NotConnected : LinkState.Connected,
                    _ssid,
                    57));
            }

            PendingChange? pending = _pendingInterface is null
                ? null
                : new PendingChange(_pendingInterface, RevertPolicy.SecondsLeft(_time.GetElapsedTime(_started)));
            return Task.FromResult<NetStatus?>(new NetStatus(list.ToArray(), _wifi, pending, _reverted));
        }
    }

    public async Task<WifiScan> ScanAsync(string? interfaceName, CancellationToken ct = default)
    {
        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, ct);
        }

        if (!_wifi)
        {
            return new WifiScan(false, []);
        }

        lock (_gate)
        {
            WifiNetwork Make(string ssid, int bars, bool secured, bool supported = true) =>
                new(ssid, bars, secured, ssid == _ssid, _known.Contains(ssid), supported);

            return new WifiScan(true,
            [
                Make("Home Wi-Fi", 4, true),
                Make("Neighbor 5G", 3, true),
                Make("CoffeeShop Guest", 2, false),
                Make("Hallway", 1, true),
                Make("Corp (work)", 2, true, supported: false),
            ]);
        }
    }

    public async Task<NetResult> ConnectAsync(string? interfaceName, string ssid, string? password, CancellationToken ct = default)
    {
        if (!_wifi)
        {
            return NetResult.Fail(NetCodes.NoWifi, "This Couchbox has no Wi-Fi.");
        }

        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, ct);
        }

        lock (_gate)
        {
            if (ssid == "Corp (work)")
            {
                return NetResult.Fail(NetCodes.Unsupported, "Couchbox can't join this kind of network.");
            }

            if (ssid == "Hallway")
            {
                return NetResult.Fail(NetCodes.CouldNotConnect, "Couldn't connect.");
            }

            var open = ssid == "CoffeeShop Guest";
            if (!open && !_known.Contains(ssid))
            {
                if (string.IsNullOrEmpty(password))
                {
                    return NetResult.Fail(NetCodes.Invalid, "Enter the Wi-Fi password.");
                }

                if (!IwdProfile.ValidPassword(password))
                {
                    return NetResult.Fail(NetCodes.Invalid, "Wi-Fi passwords are 8 to 63 characters.");
                }

                if (password == "wrongpass")
                {
                    return NetResult.Fail(NetCodes.WrongPassword, "Wrong password, try again.");
                }
            }

            _ssid = ssid;
            _known.Add(ssid);
            return NetResult.Success("Connected");
        }
    }

    public Task<NetResult> ForgetAsync(string? interfaceName, string ssid, CancellationToken ct = default)
    {
        lock (_gate)
        {
            _known.Remove(ssid);
            if (_ssid == ssid)
            {
                _ssid = null;
            }

            return Task.FromResult(NetResult.Success("Forgot this network"));
        }
    }

    public Task<NetResult> SetAsync(string interfaceName, ConnectionMode mode, ManualFields? manual, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (interfaceName is not ("eth0" or "wlan0") || (interfaceName == "wlan0" && !_wifi))
            {
                return Task.FromResult(NetResult.Fail(NetCodes.Invalid, "That connection isn't available."));
            }

            if (mode == ConnectionMode.Automatic)
            {
                _pendingInterface = null;
                _reverted = false;
                Store(interfaceName, ConnectionConfig.Automatic);
                return Task.FromResult(NetResult.Success());
            }

            if (_pendingInterface is not null)
            {
                return Task.FromResult(NetResult.Fail(NetCodes.Busy, "Keep or wait out the last change first."));
            }

            var validated = ManualValidator.Validate(manual ?? new ManualFields(null, null, null, null, null));
            if (validated.Config is not { } config)
            {
                return Task.FromResult(NetResult.Fail(NetCodes.Invalid, "Check the settings marked below.", validated.Errors));
            }

            _previous = Read(interfaceName);
            _pendingInterface = interfaceName;
            _started = _time.GetTimestamp();
            _reverted = false;
            Store(interfaceName, config);
            return Task.FromResult(NetResult.Success());
        }
    }

    public Task<NetResult> ConfirmAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            _pendingInterface = null;
            return Task.FromResult(NetResult.Success());
        }
    }

    private void Tick()
    {
        if (_pendingInterface is null)
        {
            return;
        }

        var elapsed = _time.GetElapsedTime(_started);
        if (RevertPolicy.Decide(false, elapsed) == RevertDecision.Revert)
        {
            Store(_pendingInterface, _previous ?? ConnectionConfig.Automatic);
            _pendingInterface = null;
            _reverted = true;
        }
    }

    private ConnectionConfig Read(string name) => name == "eth0" ? _wired : _wifiConfig;

    private void Store(string name, ConnectionConfig config)
    {
        if (name == "eth0")
        {
            _wired = config;
        }
        else
        {
            _wifiConfig = config;
        }
    }

    private static NetInterface Describe(string id, NetKind kind, string name, ConnectionConfig config, LinkState state, string? ssid, int host)
    {
        var connected = state == LinkState.Connected;
        var manual = config.Mode == ConnectionMode.Manual;
        return new NetInterface(
            id,
            kind,
            name,
            state,
            ssid,
            connected ? (manual ? config.Address : $"192.168.1.{host}") : null,
            connected ? (manual ? config.Mask : "255.255.255.0") : null,
            connected ? (manual ? config.Gateway : ReachableGateway) : null,
            connected ? (manual ? config.DnsServers : new[] { "192.168.1.1", "1.1.1.1" }) : Array.Empty<string>(),
            config.Mode,
            manual ? config : null);
    }
}
