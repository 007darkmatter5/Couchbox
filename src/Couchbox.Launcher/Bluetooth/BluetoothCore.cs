using System.Security.Cryptography;

namespace Couchbox.Launcher.Bluetooth;

public sealed record BtStatusInfo(bool Present, bool Ready, bool AudioReady);

public sealed record BtList(bool AdapterReady, bool AudioReady, IReadOnlyList<BtListItem> Devices);

/// <summary>
/// The pairing session on top of <see cref="IBtAdapter"/>. The helper's rules live here and nowhere else:
/// pairing mode (pairable + discoverable + discovery) exists only inside a session, a session lasts 120 s at
/// most, ends when the launcher stops asking, and anything half-paired is removed. Time comes from
/// <see cref="IBtClock"/>; <see cref="TickAsync"/> is what notices it passing (the daemon calls it every second).
/// Nothing here logs names, addresses or codes.
/// </summary>
public sealed class BluetoothCore : IBtAgent
{
    public const string SteamOnlyPipeWireMarker = "/etc/wireplumber/wireplumber.conf.d/50-couchbox-no-alsa-monitor.conf";

    public static readonly TimeSpan SessionTimeout = TimeSpan.FromSeconds(120);
    public static readonly TimeSpan PollDrop = TimeSpan.FromSeconds(15);
    public const int MaxFound = 12;

    private readonly IBtAdapter _adapter;
    private readonly IBtClock _clock;
    private readonly Func<bool> _audioInstalled;
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _op = new(1, 1);

    private Session? _session;
    private BtPairingState _terminal = BtPairingState.Idle;
    private bool _wasPresent;
    private Task _pairTask = Task.CompletedTask;

    public BluetoothCore(IBtAdapter adapter, IBtClock? clock = null, Func<bool>? audioInstalled = null, Action<string>? log = null)
    {
        _adapter = adapter;
        _clock = clock ?? new SystemBtClock();
        // 0.6.65: the PC image has PipeWire for Steam only, with WirePlumber's Bluetooth and sound-card handling switched off (Couchbox's own
        // dmix is its one output). That is not Bluetooth sound, so the check also needs that switch-off file to be absent.
        _audioInstalled = audioInstalled ?? (() => File.Exists("/usr/bin/pipewire") && !File.Exists(SteamOnlyPipeWireMarker));
        _log = log ?? (line => Console.Error.WriteLine(line));
        _adapter.SetAgent(this);
    }

    /// <summary>The background pairing started by the last <see cref="PairAsync"/> (tests wait on it).</summary>
    public Task PairTask => _pairTask;

    // ---- Boot and time ----------------------------------------------------------------------------

    /// <summary>At helper start: radio on, never discoverable, never pairable, not scanning.</summary>
    public async Task BootAsync(CancellationToken ct = default)
    {
        await _op.WaitAsync(ct);
        try
        {
            var info = await InfoAsync();
            _wasPresent = info.Present;
            if (info.Present)
            {
                await ResetLockedAsync();
            }
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>The helper is stopping: end any session and leave the radio on with pairing mode off.</summary>
    public async Task ShutdownAsync(CancellationToken ct = default)
    {
        await _op.WaitAsync(ct);
        try
        {
            if (_session is { } s)
            {
                await EndAsync(s, BtPairingState.Idle);
            }

            if ((await InfoAsync()).Present)
            {
                await ResetLockedAsync();
            }
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>
    /// bluetoothd restarted: it forgot our pairing mode and our agent. Reapply the boot reset unless a session is
    /// running (that session ends normally and turns the mode off).
    /// </summary>
    public async Task RadioRestartedAsync(CancellationToken ct = default)
    {
        await _op.WaitAsync(ct);
        try
        {
            var info = await InfoAsync();

            // BlueZ may not have exported the adapter yet: then the next tick that sees it does the reset.
            _wasPresent = false;
            if (info.Present && _session is null)
            {
                await ResetLockedAsync();
                _wasPresent = true;
            }
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>Called about once a second: enforces the timeout and the poll-drop, and resets a radio that just appeared.</summary>
    public async Task TickAsync(CancellationToken ct = default)
    {
        await _op.WaitAsync(ct);
        try
        {
            var info = await InfoAsync();
            if (info.Present && !_wasPresent && _session is null)
            {
                await ResetLockedAsync();
            }

            _wasPresent = info.Present;
            if (_session is { } s && !info.Ready)
            {
                await EndAsync(s, new BtPairingState(BtPhase.Failed, Reason: BtFailReason.NoRadio));
                return;
            }

            await EnforceAsync();
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>Boot, then tick until cancelled. <paramref name="delay"/> is replaceable so tests never sleep.</summary>
    public async Task RunAsync(CancellationToken ct, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        delay ??= Task.Delay;
        try
        {
            await BootAsync(ct);
            while (!ct.IsCancellationRequested)
            {
                await delay(TimeSpan.FromSeconds(1), ct);
                try
                {
                    await TickAsync(ct);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _log($"couchbox-bt: tick failed: {e.GetType().Name}");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // ---- Ops ----------------------------------------------------------------------------------------

    public async Task<BtStatusInfo> StatusAsync(CancellationToken ct = default)
    {
        var info = await _adapter.GetInfoAsync(ct);
        return new BtStatusInfo(info.Present, info.Ready, _audioInstalled());
    }

    public async Task<BtList> ListAsync(CancellationToken ct = default)
    {
        var info = await _adapter.GetInfoAsync(ct);
        var items = new List<BtListItem>();
        if (info.Present)
        {
            foreach (var d in await _adapter.ListDevicesAsync(ct))
            {
                if (!d.Known)
                {
                    continue;
                }

                var kind = BtClassifier.Classify(d);
                items.Add(new BtListItem(d.Id, BtNames.Friendly(d.Name, kind), kind, d.Connected, d.Battery is >= 0 and <= 100 ? d.Battery : null));
            }
        }

        return new BtList(info.Ready, _audioInstalled(), items);
    }

    public async Task<BtPairingState> StartPairingAsync(CancellationToken ct = default)
    {
        await _op.WaitAsync(ct);
        try
        {
            await EnforceAsync();
            if (_session is { } running)
            {
                running.LastPoll = _clock.Now;
                return Build(running);
            }

            var info = await InfoAsync();
            if (!info.Ready)
            {
                return _terminal = new BtPairingState(BtPhase.Failed, Reason: BtFailReason.NoRadio);
            }

            var now = _clock.Now;
            var s = new Session { Deadline = now + SessionTimeout, LastPoll = now };
            _session = s;
            try
            {
                await _adapter.SetPairableAsync(true, ct);
                await _adapter.SetDiscoverableAsync(true, ct);
                await _adapter.SetDiscoveringAsync(true, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _log($"couchbox-bt: startPairing failed: {e.GetType().Name}");
                await EndAsync(s, new BtPairingState(BtPhase.Failed, Reason: BtFailReason.Failed));
                return _terminal;
            }

            return Build(s);
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>What the launcher polls. Also proves the launcher is still there.</summary>
    public async Task<BtPairingState> PairingStatusAsync(CancellationToken ct = default)
    {
        await _op.WaitAsync(ct);
        try
        {
            await EnforceAsync();
            if (_session is not { } s)
            {
                return _terminal;
            }

            s.LastPoll = _clock.Now;
            if (s.Phase == BtPhase.Looking)
            {
                await RefreshFoundAsync(s);
            }

            return Build(s);
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>Starts pairing with one of the found devices. Null when there is no session looking for devices.</summary>
    public async Task<BtPairingState?> PairAsync(string id, CancellationToken ct = default)
    {
        await _op.WaitAsync(ct);
        try
        {
            await EnforceAsync();
            if (_session is not { Phase: BtPhase.Looking } s)
            {
                return null;
            }

            s.LastPoll = _clock.Now;
            BtDevice? device = null;
            try
            {
                device = (await _adapter.ListDevicesAsync(ct)).FirstOrDefault(d => d.Id == id && !d.Paired);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _log($"couchbox-bt: pair failed: {BtLogText.Describe(e)}");
            }

            if (device is null)
            {
                await EndAsync(s, new BtPairingState(BtPhase.Failed, Reason: BtFailReason.NotFound));
                return _terminal;
            }

            s.PairId = id;
            s.Kind = BtClassifier.Classify(device);
            s.Name = BtNames.Friendly(device.Name, s.Kind);
            s.Phase = BtPhase.Pairing;
            s.PairPending = true;
            await Try("stop discovery", () => _adapter.SetDiscoveringAsync(false, ct));
            _pairTask = RunPairAsync(s, id);
            return Build(s);
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>Answers "Does the device show this number?". Null when nothing is waiting for an answer.</summary>
    public async Task<BtPairingState?> ConfirmAsync(bool yes, CancellationToken ct = default)
    {
        await _op.WaitAsync(ct);
        try
        {
            await EnforceAsync();
            if (_session is not { Phase: BtPhase.Code, CodeKind: BtCodeKind.Confirm, Confirm: { } tcs } s)
            {
                return null;
            }

            s.LastPoll = _clock.Now;
            s.Confirm = null;
            s.Phase = BtPhase.Pairing;
            s.CodeKind = null;
            s.Code = null;
            tcs.TrySetResult(yes);
            return Build(s);
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>Ends any session (and clears a finished one): pairing mode off, half-paired device removed.</summary>
    public async Task<BtPairingState> CancelAsync(CancellationToken ct = default)
    {
        await _op.WaitAsync(ct);
        try
        {
            if (_session is { } s)
            {
                await EndAsync(s, BtPairingState.Idle);
            }

            return _terminal = BtPairingState.Idle;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>Forgets a device. Works any time; the PIN is the launcher's job.</summary>
    public Task ForgetAsync(string id, CancellationToken ct = default) => _adapter.RemoveAsync(id, ct);

    // ---- The agent: refuses everything outside a session -----------------------------------------------

    public async Task<string?> RequestPinCodeAsync(string id)
    {
        await _op.WaitAsync();
        try
        {
            if (ActiveFor(id) is not { } s)
            {
                return null;
            }

            if (s.Kind != BtKind.Keyboard)
            {
                return "0000";
            }

            var pin = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6");
            ShowCode(s, BtCodeKind.TypeOnKeyboard, pin);
            return pin;
        }
        finally
        {
            _op.Release();
        }
    }

    public Task<uint?> RequestPasskeyAsync(string id) => Task.FromResult<uint?>(null);

    public async Task DisplayPinCodeAsync(string id, string pin)
    {
        await _op.WaitAsync();
        try
        {
            if (ActiveFor(id) is { } s)
            {
                ShowCode(s, BtCodeKind.TypeOnKeyboard, pin);
            }
        }
        finally
        {
            _op.Release();
        }
    }

    public async Task DisplayPasskeyAsync(string id, uint passkey, ushort entered)
    {
        await _op.WaitAsync();
        try
        {
            if (ActiveFor(id) is { } s)
            {
                ShowCode(s, BtCodeKind.TypeOnKeyboard, (passkey % 1_000_000).ToString("D6"));
            }
        }
        finally
        {
            _op.Release();
        }
    }

    public async Task<bool> RequestConfirmationAsync(string id, uint passkey)
    {
        TaskCompletionSource<bool> tcs;
        Session s;
        await _op.WaitAsync();
        try
        {
            if (ActiveFor(id) is not { } active)
            {
                return false;
            }

            s = active;
            tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            s.Confirm = tcs;
            ShowCode(s, BtCodeKind.Confirm, (passkey % 1_000_000).ToString("D6"));
        }
        finally
        {
            _op.Release();
        }

        return await tcs.Task;
    }

    public async Task<bool> RequestAuthorizationAsync(string id)
    {
        await _op.WaitAsync();
        try
        {
            return ActiveFor(id) is not null;
        }
        finally
        {
            _op.Release();
        }
    }

    /// <summary>The one thing allowed outside a session: a device we already trust using a service it paired for.</summary>
    public async Task<bool> AuthorizeServiceAsync(string id, string uuid)
    {
        try
        {
            return (await _adapter.ListDevicesAsync()).Any(d => d.Id == id && d.Trusted);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-bt: authorize failed: {e.GetType().Name}");
            return false;
        }
    }

    // ---- Internals (the gate _op is held) ----------------------------------------------------------------

    private sealed class Session
    {
        public TimeSpan Deadline;
        public TimeSpan LastPoll;
        public BtPhase Phase = BtPhase.Looking;
        public IReadOnlyList<BtFound> Found = [];
        public readonly Dictionary<string, int> Seen = [];
        public string? PairId;
        public string? Name;
        public BtKind Kind;
        public bool PairPending;
        public BtCodeKind? CodeKind;
        public string? Code;
        public TaskCompletionSource<bool>? Confirm;
        public readonly CancellationTokenSource Cts = new();
    }

    private Session? ActiveFor(string id) =>
        _session is { Phase: BtPhase.Pairing or BtPhase.Code, PairId: { } p } s && p == id ? s : null;

    private static void ShowCode(Session s, BtCodeKind kind, string code)
    {
        s.Phase = BtPhase.Code;
        s.CodeKind = kind;
        s.Code = code;
    }

    private BtPairingState Build(Session s)
    {
        var left = (int)Math.Max(0, Math.Ceiling((s.Deadline - _clock.Now).TotalSeconds));
        return s.Phase switch
        {
            BtPhase.Looking => new BtPairingState(BtPhase.Looking, left, s.Found),
            BtPhase.Pairing => new BtPairingState(BtPhase.Pairing, left, DeviceId: s.PairId, Name: s.Name, Kind: s.Kind),
            _ => new BtPairingState(BtPhase.Code, left, DeviceId: s.PairId, Name: s.Name, Kind: s.Kind, CodeKind: s.CodeKind, Code: s.Code),
        };
    }

    private async Task<BtAdapterInfo> InfoAsync()
    {
        try
        {
            return await _adapter.GetInfoAsync();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-bt: adapter info failed: {e.GetType().Name}");
            return new BtAdapterInfo(false, false, false, false, false);
        }
    }

    private async Task Try(string what, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-bt: {what} failed: {BtLogText.Describe(e)}");
        }
    }

    private async Task ResetLockedAsync()
    {
        await Try("power on", () => _adapter.PowerOnAsync());
        await PairingModeOffAsync();
    }

    private async Task PairingModeOffAsync()
    {
        await Try("discovery off", () => _adapter.SetDiscoveringAsync(false));
        await Try("discoverable off", () => _adapter.SetDiscoverableAsync(false));
        await Try("pairable off", () => _adapter.SetPairableAsync(false));
    }

    private async Task EnforceAsync()
    {
        if (_session is not { } s)
        {
            return;
        }

        var now = _clock.Now;
        if (now >= s.Deadline)
        {
            await EndAsync(s, new BtPairingState(BtPhase.Failed, Reason: BtFailReason.Timeout));
        }
        else if (now - s.LastPoll >= PollDrop)
        {
            await EndAsync(s, BtPairingState.Idle);
        }
    }

    /// <summary>Ends the session for any reason: cancel a pairing in flight, remove what is half-paired, mode off.</summary>
    private async Task EndAsync(Session s, BtPairingState terminal)
    {
        if (_session != s)
        {
            return;
        }

        _session = null;
        _terminal = terminal;
        s.Cts.Cancel();
        s.Confirm?.TrySetResult(false);
        if (s.PairId is { } id && terminal.Phase != BtPhase.Done)
        {
            if (s.PairPending)
            {
                await Try("cancel pairing", () => _adapter.CancelPairingAsync(id));
            }

            await Try("remove", () => _adapter.RemoveAsync(id));
        }

        await PairingModeOffAsync();
    }

    private async Task RefreshFoundAsync(Session s)
    {
        IReadOnlyList<BtDevice> devices;
        try
        {
            devices = await _adapter.ListDevicesAsync();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-bt: list failed: {e.GetType().Name}");
            return;
        }

        var rows = new List<(BtFound Found, int Seq, bool Known)>();
        foreach (var d in devices)
        {
            if (d.Paired)
            {
                continue;
            }

            var kind = BtClassifier.Classify(d);
            if (kind == BtKind.Other && !BtNames.HasRealName(d.Name))
            {
                continue;
            }

            if (!s.Seen.TryGetValue(d.Id, out var seq))
            {
                seq = s.Seen.Count;
                s.Seen[d.Id] = seq;
            }

            rows.Add((new BtFound(d.Id, BtNames.Friendly(d.Name, kind), kind), seq, kind != BtKind.Other));
        }

        s.Found = rows
            .OrderBy(r => r.Known ? 0 : 1)
            .ThenBy(r => r.Seq)
            .Take(MaxFound)
            .Select(r => r.Found)
            .ToList();
    }

    private static BtFailReason ReasonFor(BtPairOutcome outcome) => outcome switch
    {
        BtPairOutcome.Refused => BtFailReason.Refused,
        BtPairOutcome.TimedOut => BtFailReason.Timeout,
        BtPairOutcome.NotFound => BtFailReason.NotFound,
        BtPairOutcome.NoRadio => BtFailReason.NoRadio,
        _ => BtFailReason.Failed,
    };

    private async Task RunPairAsync(Session s, string id)
    {
        var outcome = BtPairOutcome.Failed;
        try
        {
            outcome = await _adapter.PairAsync(id, s.Cts.Token);
        }
        catch (OperationCanceledException)
        {
            return; // the session ended and cleaned up
        }
        catch (Exception e)
        {
            _log($"couchbox-bt: pair failed: {BtLogText.Describe(e)}");
        }

        await _op.WaitAsync();
        try
        {
            if (_session != s)
            {
                return;
            }

            s.PairPending = false;
            if (outcome != BtPairOutcome.Paired)
            {
                await EndAsync(s, new BtPairingState(BtPhase.Failed, Reason: ReasonFor(outcome)));
                return;
            }

            try
            {
                await _adapter.TrustAsync(id);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _log($"couchbox-bt: trust failed: {BtLogText.Describe(e)}");
                await EndAsync(s, new BtPairingState(BtPhase.Failed, Reason: BtFailReason.Failed));
                return;
            }

            try
            {
                await _adapter.ConnectAsync(id);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Pads, keyboards, mice and remotes reconnect when woken, so a missed connect is fine for them.
                _log($"couchbox-bt: connect failed: {BtLogText.Describe(e)}");
                if (s.Kind is BtKind.Headphones or BtKind.Speaker or BtKind.Other)
                {
                    await EndAsync(s, new BtPairingState(BtPhase.Failed, Reason: BtFailReason.Failed));
                    return;
                }
            }

            _session = null;
            s.Cts.Cancel();
            _terminal = new BtPairingState(BtPhase.Done, DeviceId: id, Name: s.Name, Kind: s.Kind, AudioReady: _audioInstalled());
            await PairingModeOffAsync();
        }
        finally
        {
            _op.Release();
        }
    }
}
