using System.Diagnostics;

namespace Couchbox.Launcher.Network;

/// <summary>
/// The privileged half of Settings > Network. It runs as root in <c>Couchbox.Launcher --netd</c>.
/// It exposes only: status, scan, connect, forget, set, confirm. Every input is checked again here.
/// Wi-Fi passwords go into a root-only file that iwd reads; they are never put on a command line or logged.
/// </summary>
public sealed class NetCore
{
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan NoticeLife = TimeSpan.FromMinutes(10);

    private readonly ICommandRunner _run;
    private readonly NetPaths _paths;
    private readonly NetStore _store;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private PendingState? _pending;

    private sealed record PendingState(string Interface, ConnectionConfig Previous, long Started);

    public NetCore(ICommandRunner run, NetPaths paths, TimeProvider? time = null)
    {
        _run = run;
        _paths = paths;
        _store = new NetStore(paths);
        _time = time ?? TimeProvider.System;
    }

    /// <summary>After a restart of this service: an unconfirmed change gets a fresh window.</summary>
    public void ResumePending()
    {
        if (_store.LoadPending() is { } p)
        {
            _pending = new PendingState(p.Interface, p.Previous, _time.GetTimestamp());
        }
    }

    // ---- status -------------------------------------------------------------------------

    public async Task<NetStatus> StatusAsync(CancellationToken ct = default)
    {
        var links = await LinksAsync(ct);
        var gateways = SystemParsers.ParseDefaultGateways(
            (await _run.RunAsync("ip", ["-j", "-4", "route", "show", "default"], Short, ct)).Output);
        var dns = SystemParsers.ParseResolvectlDns(
            (await _run.RunAsync("resolvectl", ["dns"], Short, ct)).Output);
        var configs = _store.Load();
        var eligible = Eligible(links);
        var iwd = eligible.Any(e => e.Kind == NetKind.Wifi) ? await IwdAsync(ct) : IwdState.Empty;

        var interfaces = new List<NetInterface>();
        var wired = 0;
        var wifi = 0;
        foreach (var (link, kind) in eligible.OrderBy(e => e.Kind))
        {
            var v4 = link.V4.FirstOrDefault();
            var hasIp = v4.Address is not null;
            string? ssid = null;
            LinkState state;
            if (kind == NetKind.Wired)
            {
                state = !link.Carrier ? LinkState.NoCable : hasIp ? LinkState.Connected : LinkState.Connecting;
            }
            else
            {
                var station = iwd.Stations.FirstOrDefault(s => s.DeviceName == link.Name);
                switch (station?.State)
                {
                    case "connected":
                        ssid = iwd.Networks.FirstOrDefault(n => n.Path == station.ConnectedNetworkPath)?.Name;
                        state = hasIp ? LinkState.Connected : LinkState.Connecting;
                        break;
                    case "connecting" or "roaming":
                        state = LinkState.Connecting;
                        break;
                    default:
                        state = LinkState.NotConnected;
                        break;
                }
            }

            var name = kind == NetKind.Wired
                ? (++wired == 1 ? "Wired" : $"Wired {wired}")
                : (++wifi == 1 ? "Wi-Fi" : $"Wi-Fi {wifi}");
            var config = configs.GetValueOrDefault(link.Name) ?? ConnectionConfig.Automatic;
            var connected = state is LinkState.Connected or LinkState.Connecting && hasIp;
            interfaces.Add(new NetInterface(
                link.Name,
                kind,
                name,
                state,
                ssid,
                connected ? v4.Address : null,
                connected ? Ipv4.PrefixToMask(v4.Prefix) : null,
                connected ? gateways.GetValueOrDefault(link.Name) : null,
                connected ? dns.GetValueOrDefault(link.Name) ?? Array.Empty<string>() : Array.Empty<string>(),
                config.Mode,
                config.Mode == ConnectionMode.Manual ? config : null));
        }

        PendingChange? pending = null;
        if (_pending is { } p)
        {
            pending = new PendingChange(p.Interface, RevertPolicy.SecondsLeft(_time.GetElapsedTime(p.Started)));
        }

        return new NetStatus(interfaces.ToArray(), interfaces.Any(i => i.Kind == NetKind.Wifi), pending, RecentlyReverted());
    }

    private bool RecentlyReverted()
    {
        try
        {
            return File.Exists(_paths.NoticeFile)
                   && DateTime.UtcNow - File.GetLastWriteTimeUtc(_paths.NoticeFile) < NoticeLife;
        }
        catch (IOException)
        {
            return false;
        }
    }

    // ---- Wi-Fi --------------------------------------------------------------------------

    public async Task<WifiScan> ScanAsync(string? interfaceName, CancellationToken ct = default)
    {
        var iwd = await IwdAsync(ct);
        var station = PickStation(iwd, interfaceName);
        if (station is null)
        {
            return new WifiScan(false, []);
        }

        await Busctl(ct, "call", "net.connman.iwd", station.Path, "net.connman.iwd.Station", "Scan");
        for (var i = 0; i < 12; i++)
        {
            await Task.Delay(500, ct);
            var scanning = await Busctl(ct, "get-property", "net.connman.iwd", station.Path, "net.connman.iwd.Station", "Scanning");
            if (scanning.Ok && SystemParsers.ParseSimpleValue(scanning.Output) == "false")
            {
                break;
            }
        }

        iwd = await IwdAsync(ct);
        var ordered = SystemParsers.ParseOrderedNetworks(
            (await Busctl(ct, "call", "net.connman.iwd", station.Path, "net.connman.iwd.Station", "GetOrderedNetworks")).Output);
        var seen = new HashSet<string>();
        var list = new List<WifiNetwork>();
        foreach (var (path, signal) in ordered)
        {
            var network = iwd.Networks.FirstOrDefault(n => n.Path == path);
            if (network is null || network.Name.Length == 0 || !seen.Add(network.Name))
            {
                continue;
            }

            list.Add(new WifiNetwork(
                network.Name,
                SignalBars.FromIwd(signal),
                network.Type != "open",
                network.Connected,
                !string.IsNullOrEmpty(network.KnownPath) && network.KnownPath != "/",
                network.Type is "open" or "psk"));
        }

        return new WifiScan(true, list.ToArray());
    }

    public async Task<NetResult> ConnectAsync(string? interfaceName, string? ssid, string? password, CancellationToken ct = default)
    {
        if (!IwdProfile.ValidSsid(ssid))
        {
            return NetResult.Fail(NetCodes.Invalid, "That network name isn't valid.");
        }

        await _gate.WaitAsync(ct);
        try
        {
            var iwd = await IwdAsync(ct);
            var station = PickStation(iwd, interfaceName);
            if (station is null)
            {
                return NetResult.Fail(NetCodes.NoWifi, "This Couchbox has no Wi-Fi.");
            }

            var network = iwd.Networks.FirstOrDefault(n => n.StationPath == station.Path && n.Name == ssid);
            if (network is null)
            {
                return NetResult.Fail(NetCodes.CouldNotConnect, "Couldn't connect. That network isn't in range right now.");
            }

            if (network.Type is not ("open" or "psk"))
            {
                return NetResult.Fail(NetCodes.Unsupported, "Couchbox can't join this kind of network.");
            }

            var known = !string.IsNullOrEmpty(network.KnownPath) && network.KnownPath != "/";
            string? profile = null;
            string? backup = null;
            if (network.Type == "psk" && !string.IsNullOrEmpty(password))
            {
                if (!IwdProfile.ValidPassword(password))
                {
                    return NetResult.Fail(NetCodes.Invalid, "Wi-Fi passwords are 8 to 63 characters.");
                }

                Directory.CreateDirectory(_paths.IwdStateDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                profile = Path.Combine(_paths.IwdStateDir, IwdProfile.FileName(ssid!, ".psk"));
                backup = File.Exists(profile) ? File.ReadAllText(profile) : null;
                AtomicFile.Write(profile, IwdProfile.PskFile(password), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            else if (network.Type == "psk" && !known)
            {
                return NetResult.Fail(NetCodes.Invalid, "Enter the Wi-Fi password.");
            }

            CommandResult result = new(1, string.Empty, string.Empty);
            for (var attempt = 0; attempt < 4; attempt++)
            {
                result = await Busctl(
                    ct, TimeSpan.FromSeconds(45), "--timeout=40", "call", "net.connman.iwd", network.Path, "net.connman.iwd.Network", "Connect");
                var text = result.Error.ToLowerInvariant();
                if (result.Ok || !(text.Contains("no agent") || text.Contains("not configured")))
                {
                    break;
                }

                // iwd has not noticed the new file yet.
                await Task.Delay(500, ct);
            }

            if (result.Ok)
            {
                return NetResult.Success("Connected");
            }

            if (profile is not null)
            {
                if (backup is not null)
                {
                    AtomicFile.Write(profile, backup, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                else
                {
                    File.Delete(profile);
                }
            }

            var code = SystemParsers.ClassifyConnectFailure(network.Type, result.Error);
            return code == NetCodes.WrongPassword
                ? NetResult.Fail(code, "Wrong password, try again.")
                : NetResult.Fail(code, "Couldn't connect.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<NetResult> ForgetAsync(string? interfaceName, string? ssid, CancellationToken ct = default)
    {
        if (!IwdProfile.ValidSsid(ssid))
        {
            return NetResult.Fail(NetCodes.Invalid, "That network name isn't valid.");
        }

        await _gate.WaitAsync(ct);
        try
        {
            var iwd = await IwdAsync(ct);
            var station = PickStation(iwd, interfaceName);
            if (station is not null && iwd.Networks.Any(n => n.Path == station.ConnectedNetworkPath && n.Name == ssid))
            {
                await Busctl(ct, "call", "net.connman.iwd", station.Path, "net.connman.iwd.Station", "Disconnect");
            }

            foreach (var known in iwd.Known.Where(k => k.Name == ssid))
            {
                await Busctl(ct, "call", "net.connman.iwd", known.Path, "net.connman.iwd.KnownNetwork", "Forget");
            }

            // If iwd was not running, or has not noticed the file, remove it ourselves.
            foreach (var extension in IwdProfile.Extensions)
            {
                var file = Path.Combine(_paths.IwdStateDir, IwdProfile.FileName(ssid!, extension));
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }

            return NetResult.Success("Forgot this network");
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---- addressing ---------------------------------------------------------------------

    public async Task<NetResult> SetAsync(NetRequest request, CancellationToken ct = default)
    {
        var name = request.Interface;
        if (!NetworkdFile.ValidInterfaceName(name))
        {
            return NetResult.Fail(NetCodes.Invalid, "That connection isn't available.");
        }

        if (!string.Equals(request.Mode, "automatic", StringComparison.Ordinal)
            && !string.Equals(request.Mode, "manual", StringComparison.Ordinal))
        {
            return NetResult.Fail(NetCodes.Invalid, "Choose Automatic or Manual.");
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (Eligible(await LinksAsync(ct)).All(e => e.Link.Name != name))
            {
                return NetResult.Fail(NetCodes.Invalid, "That connection isn't available.");
            }

            if (request.Mode == "automatic")
            {
                // Always possible, even while a change is on trial: it replaces that change.
                _pending = null;
                _store.ClearPending();
                _store.Set(name!, ConnectionConfig.Automatic);
                ClearNotice();
                await ApplyAsync(name!, ConnectionConfig.Automatic, ct);
                return NetResult.Success();
            }

            if (_pending is not null)
            {
                return NetResult.Fail(NetCodes.Busy, "Keep or wait out the last change first.");
            }

            var validated = ManualValidator.Validate(new ManualFields(
                request.Address, request.Mask, request.Gateway, request.Dns1, request.Dns2));
            if (validated.Config is not { } config)
            {
                return NetResult.Fail(NetCodes.Invalid, "Check the settings marked below.", validated.Errors);
            }

            var previous = _store.Get(name!);
            if (previous.SameAs(config))
            {
                return NetResult.Success();
            }

            _store.SavePending(new PendingRecord(name!, previous));
            _pending = new PendingState(name!, previous, _time.GetTimestamp());
            _store.Set(name!, config);
            ClearNotice();
            await ApplyAsync(name!, config, ct);
            return NetResult.Success();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<NetResult> ConfirmAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _pending = null;
            _store.ClearPending();
            return NetResult.Success();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Called every couple of seconds by the service. Reverts a change nobody kept within the window.</summary>
    public async Task TickAsync(CancellationToken ct = default)
    {
        var p = _pending;
        if (p is null)
        {
            return;
        }

        var elapsed = _time.GetElapsedTime(p.Started);
        if (RevertPolicy.Decide(false, elapsed) != RevertDecision.Revert)
        {
            return;
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (ReferenceEquals(_pending, p))
            {
                await RevertAsync(p, ct);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RevertAsync(PendingState p, CancellationToken ct)
    {
        _store.Set(p.Interface, p.Previous);
        _store.ClearPending();
        _pending = null;
        WriteNotice();
        await ApplyAsync(p.Interface, p.Previous, ct);
    }

    private async Task ApplyAsync(string interfaceName, ConnectionConfig config, CancellationToken ct)
    {
        WriteNetworkdFile(_paths, interfaceName, config);
        await _run.RunAsync("networkctl", ["reload"], Short, ct);
        await _run.RunAsync("networkctl", ["reconfigure", interfaceName], Short, ct);
    }

    public static void WriteNetworkdFile(NetPaths paths, string interfaceName, ConnectionConfig config)
    {
        var path = Path.Combine(paths.NetworkdDir, NetworkdFile.FileName(interfaceName));
        var text = NetworkdFile.Generate(interfaceName, config);
        if (text is null)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        else
        {
            AtomicFile.Write(path, text);
        }
    }

    private void WriteNotice()
    {
        try
        {
            Directory.CreateDirectory(_paths.SocketDir);
            File.WriteAllText(_paths.NoticeFile, "reverted\n");
            File.SetLastWriteTimeUtc(_paths.NoticeFile, DateTime.UtcNow);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void ClearNotice()
    {
        try
        {
            File.Delete(_paths.NoticeFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    // ---- boot ---------------------------------------------------------------------------

    /// <summary>
    /// Runs before systemd-networkd at every boot (<c>--netd apply</c>). A change that was never
    /// confirmed before the box went down is put back, then the Manual connections are written out.
    /// </summary>
    public static void ApplyAtBoot(NetPaths paths)
    {
        Directory.CreateDirectory(paths.DataDir);
        // iwd keeps its saved networks here. It must exist and be root-only on a first boot.
        Directory.CreateDirectory(paths.IwdStateDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.CreateDirectory(paths.NetworkdDir);
        var store = new NetStore(paths);

        if (store.LoadPending() is { } pending)
        {
            store.Set(pending.Interface, pending.Previous);
            store.ClearPending();
            Directory.CreateDirectory(paths.SocketDir);
            File.WriteAllText(paths.NoticeFile, "reverted\n");
        }
        else if (File.Exists(paths.PendingFile))
        {
            // Unreadable record: do not leave a half-applied change behind.
            store.ClearPending();
        }

        foreach (var old in Directory.GetFiles(paths.NetworkdDir, NetworkdFile.FilePrefix + "*.network"))
        {
            File.Delete(old);
        }

        foreach (var (name, config) in store.Load())
        {
            WriteNetworkdFile(paths, name, config);
        }
    }

    // ---- helpers ------------------------------------------------------------------------

    private async Task<List<LinkInfo>> LinksAsync(CancellationToken ct) =>
        SystemParsers.ParseLinks((await _run.RunAsync("ip", ["-j", "-d", "addr", "show"], Short, ct)).Output);

    private List<(LinkInfo Link, NetKind Kind)> Eligible(List<LinkInfo> links)
    {
        var result = new List<(LinkInfo, NetKind)>();
        foreach (var link in links)
        {
            if (link.Name == "lo" || link.LinkType != "ether" || link.Kind is not null
                || !NetworkdFile.ValidInterfaceName(link.Name))
            {
                continue;
            }

            var sys = Path.Combine(_paths.SysClassNet, link.Name);
            if (!Directory.Exists(Path.Combine(sys, "device")))
            {
                continue;
            }

            var wireless = Directory.Exists(Path.Combine(sys, "wireless")) || Directory.Exists(Path.Combine(sys, "phy80211"));
            result.Add((link, wireless ? NetKind.Wifi : NetKind.Wired));
        }

        return result;
    }

    private async Task<IwdState> IwdAsync(CancellationToken ct) =>
        SystemParsers.ParseIwdObjects(
            (await Busctl(ct, "call", "net.connman.iwd", "/", "org.freedesktop.DBus.ObjectManager", "GetManagedObjects")).Output);

    private static IwdStation? PickStation(IwdState iwd, string? interfaceName) =>
        string.IsNullOrEmpty(interfaceName)
            ? iwd.Stations.FirstOrDefault()
            : iwd.Stations.FirstOrDefault(s => s.DeviceName == interfaceName);

    private Task<CommandResult> Busctl(CancellationToken ct, params string[] args) =>
        Busctl(ct, Short, args);

    private Task<CommandResult> Busctl(CancellationToken ct, TimeSpan timeout, params string[] args) =>
        _run.RunAsync("busctl", ["--json=short", .. args], timeout, ct);
}
