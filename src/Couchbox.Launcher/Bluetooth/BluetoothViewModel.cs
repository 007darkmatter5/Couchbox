using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Network;

namespace Couchbox.Launcher.Bluetooth;

public enum BluetoothView
{
    /// <summary>Asking the helper for the first time.</summary>
    Loading,

    /// <summary>No radio, or it isn't ready. Back only.</summary>
    NoRadio,

    /// <summary>Add a device, then one row per remembered device.</summary>
    List,

    /// <summary>"Forget this device?"</summary>
    Forget,

    /// <summary>Looking for devices; the ones found are rows.</summary>
    Add,

    Pairing,

    /// <summary>A number to type on the keyboard, or "Does the device show this number?".</summary>
    Code,

    Done,
    Failed,
}

/// <summary>
/// Everything the Bluetooth page does, without any markup, so it can be tested with arrows and Enter.
/// There is no PIN here: Settings asked for it once, on the way in. Pairing mode only exists while the
/// page is adding; <see cref="Leave"/> (Back, Home, dispose, circuit end) ends it. Time comes from the
/// page, which calls <see cref="TickAsync"/> about once a second.
/// </summary>
public sealed class BluetoothViewModel : INavPage
{
    public const string AddId = "add";
    public const string CancelId = "cancel";
    public const string BackId = "back";
    public const string OkId = "ok";
    public const string RetryId = "retry";
    public const string YesId = "yes";
    public const string NoId = "no";
    public const string ForgetId = "forget";
    public const string KeepId = "keep";
    public const string DevicePrefix = "dev:";
    public const string FoundPrefix = "found:";

    public const string NoRadioText = "This box has no Bluetooth, or it isn't ready.";
    public const string NoRadioHelp = "Wired controllers and USB receivers still work.";
    public const string EmptyText = "No devices yet. Choose Add a device.";
    public const string LagText = "Bluetooth sound can lag in games. For play, a cable or the TV speakers is better.";
    public const string NoSoundText = "Sound over Bluetooth isn't ready on this box yet.";
    public const string AddText = "Put your device in pairing mode, then wait. This box is looking for devices.";
    public const string AddHelp = "Xbox: hold the pairing button on the front until the light blinks fast. PlayStation: hold the PlayStation and Share buttons together. 8BitDo and others: use the device's own pairing switch.";
    public const string LookingText = "Looking for devices…";
    public const string TypeCodeText = "Type this number on the keyboard, then press Enter.";
    public const string ConfirmCodeText = "Does the device show this number?";
    public const string DoneText = "Paired. You can use it now.";
    public const string FailedText = "Couldn't pair. Move the device closer and try again.";
    public const string ForgetQuestion = "Forget this device?";
    public const string ForgottenText = "Forgotten.";
    public const string ForgetFailedText = "Couldn't forget it. Try again.";

    /// <summary>The list is asked for this often (in ticks of about a second) while it is showing.</summary>
    public const int ListEveryTicks = 3;

    private readonly IBtClient _client;
    private string? _focusId;
    private int _ticks;
    private int _epoch;
    private bool _sessionOpen;
    private BtFound? _chosen;
    private BtListItem? _forgetting;
    private BtPairingState _state = BtPairingState.Idle;
    private bool _stopped;

    public BluetoothViewModel(IBtClient client) => _client = client;

    public event Action? Changed;

    public BluetoothView View { get; private set; } = BluetoothView.Loading;

    public IReadOnlyList<BtListItem> Devices { get; private set; } = [];

    public bool AudioReady { get; private set; }

    public string? Message { get; private set; }

    public bool MessageIsError { get; private set; }

    /// <summary>The last background action. Tests await it.</summary>
    public Task Work { get; private set; } = Task.CompletedTask;

    public IReadOnlyList<BtFound> Found => _state.Phase == BtPhase.Looking ? _state.Found ?? [] : [];

    public BtListItem? Forgetting => _forgetting;

    /// <summary>The name shown while pairing and after: what the person chose, or what the helper said.</summary>
    public string PairingName => _chosen?.Name ?? _state.Name ?? "the device";

    public string? Code => _state.Phase == BtPhase.Code ? _state.Code : null;

    public BtCodeKind? CodeKind => _state.Phase == BtPhase.Code ? _state.CodeKind : null;

    public BtKind? DoneKind => View == BluetoothView.Done ? _state.Kind ?? _chosen?.Kind : null;

    public bool IsAudio(BtKind? kind) => kind is BtKind.Headphones or BtKind.Speaker;

    /// <summary>The list screen warns once there is a headphone or speaker on it.</summary>
    public bool ShowListLagWarning => View == BluetoothView.List && Devices.Any(d => IsAudio(d.Kind));

    /// <summary>The Done screen warns for headphones and speakers only.</summary>
    public bool ShowDoneLagWarning => IsAudio(DoneKind);

    /// <summary>On Done: sound isn't installed yet (only for audio devices), so don't claim it works.</summary>
    public bool ShowNoSoundNote => ShowDoneLagWarning && _state.AudioReady != true;

    /// <summary>A search, a pairing or a code is on: the page polls once a second.</summary>
    public bool Adding => View is BluetoothView.Add or BluetoothView.Pairing or BluetoothView.Code;

    public string? FocusId => Items.Any(i => i.Id == _focusId) ? _focusId : DefaultFocus();

    public IReadOnlyList<NetItem> Items => View switch
    {
        BluetoothView.NoRadio => [new NetItem(BackId, "Back")],
        BluetoothView.List => ListItems(),
        BluetoothView.Forget => [new NetItem(ForgetId, "Forget"), new NetItem(KeepId, "Keep")],
        BluetoothView.Add => Found.Select(f => new NetItem(FoundPrefix + f.Id, f.Name)).Append(new NetItem(CancelId, "Cancel")).ToList(),
        BluetoothView.Pairing => [new NetItem(CancelId, "Cancel")],
        BluetoothView.Code when CodeKind == BtCodeKind.Confirm => [new NetItem(YesId, "Yes"), new NetItem(NoId, "No")],
        BluetoothView.Code => [new NetItem(CancelId, "Cancel")],
        BluetoothView.Done => [new NetItem(OkId, "OK")],
        BluetoothView.Failed => [new NetItem(RetryId, "Try again"), new NetItem(BackId, "Back")],
        _ => [],
    };

    private string? DefaultFocus() => View switch
    {
        BluetoothView.Forget => KeepId,
        _ => Items.FirstOrDefault()?.Id,
    };

    private List<NetItem> ListItems() =>
        Devices.Select(d => new NetItem(DevicePrefix + d.Id, d.Name)).Prepend(new NetItem(AddId, "Add a device")).ToList();

    public BtFound? FoundFor(string itemId) =>
        itemId.StartsWith(FoundPrefix, StringComparison.Ordinal) ? Found.FirstOrDefault(f => FoundPrefix + f.Id == itemId) : null;

    public BtListItem? DeviceFor(string itemId) =>
        itemId.StartsWith(DevicePrefix, StringComparison.Ordinal) ? Devices.FirstOrDefault(d => DevicePrefix + d.Id == itemId) : null;

    /// <summary>"controller · Connected · Battery 40%": what a device row says under its name. Never an address.</summary>
    public static string KindWord(BtKind kind) => BtNames.KindWord(kind);

    public static string ConnectedWord(bool connected) => connected ? "Connected" : "Not connected";

    public static string? BatteryWord(int? battery) => battery is { } b and >= 0 and <= 100 ? $"Battery {b}%" : null;

    // ---- Polling

    /// <summary>Asks the helper once. The first call is the first look; later ones are the page's one-second ticks.</summary>
    public async Task TickAsync(CancellationToken ct = default)
    {
        if (_stopped)
        {
            return;
        }

        var epoch = _epoch;
        if (Adding)
        {
            var state = await _client.PairingStatusAsync(ct);
            if (epoch == _epoch && !_stopped && Adding)
            {
                ApplyState(state);
            }

            return;
        }

        if (View is BluetoothView.Loading || (View is BluetoothView.List or BluetoothView.NoRadio && _ticks++ % ListEveryTicks == 0))
        {
            await RefreshAsync(ct);
        }
    }

    /// <summary>Reads the device list and decides between the list and the "no radio" message.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var epoch = _epoch;
        var list = await _client.ListAsync(ct);
        if (epoch != _epoch || _stopped || View is not (BluetoothView.Loading or BluetoothView.List or BluetoothView.NoRadio))
        {
            return;
        }

        if (list is null || !list.AdapterReady)
        {
            Devices = [];
            View = BluetoothView.NoRadio;
        }
        else
        {
            Devices = list.Devices;
            AudioReady = list.AudioReady;
            if (View is BluetoothView.Loading or BluetoothView.NoRadio)
            {
                View = BluetoothView.List;
            }
        }

        Changed?.Invoke();
    }

    private void ApplyState(BtPairingState? state)
    {
        _state = state ?? BtPairingState.Idle;
        var before = View;
        switch (_state.Phase)
        {
            case BtPhase.Looking:
                View = BluetoothView.Add;
                break;
            case BtPhase.Pairing:
                View = BluetoothView.Pairing;
                break;
            case BtPhase.Code:
                View = BluetoothView.Code;
                break;
            case BtPhase.Done:
                View = BluetoothView.Done;
                break;
            case BtPhase.Failed when _state.Reason == BtFailReason.NoRadio:
                View = BluetoothView.NoRadio;
                break;
            default:
                // Failed, or the helper no longer knows the session (it dropped it, or can't be reached).
                // The session stays "open" until OK, Back or leaving, which send cancel to clear it.
                View = BluetoothView.Failed;
                break;
        }

        // The highlight stays where the person put it while devices keep turning up; a new screen starts fresh.
        if (View != before)
        {
            _focusId = null;
        }

        Changed?.Invoke();
    }

    // ---- Keys

    public bool Handle(NavCommand command)
    {
        var used = true;
        switch (command)
        {
            case NavCommand.Up:
            case NavCommand.Left:
                Move(-1);
                break;
            case NavCommand.Down:
            case NavCommand.Right:
                Move(1);
                break;
            case NavCommand.Select:
                if (FocusId is { } id)
                {
                    Select(id);
                }

                break;
            case NavCommand.Back:
                used = GoBack();
                break;
        }

        Changed?.Invoke();
        return used;
    }

    public bool HandleText(string key) => false;

    /// <summary>A mouse click on a row or button: highlight it and press it.</summary>
    public void Activate(string id)
    {
        _focusId = id;
        Select(id);
        Changed?.Invoke();
    }

    private void Move(int step)
    {
        var items = Items;
        if (items.Count == 0)
        {
            return;
        }

        var at = items.ToList().FindIndex(i => i.Id == FocusId);
        _focusId = items[Math.Clamp(at + step, 0, items.Count - 1)].Id;
    }

    /// <summary>Back goes one step; false means "leave the page" (the list, the no-radio message).</summary>
    private bool GoBack()
    {
        switch (View)
        {
            case BluetoothView.Add:
            case BluetoothView.Pairing:
            case BluetoothView.Code:
                CancelSession();
                return true;
            case BluetoothView.Forget:
            case BluetoothView.Failed:
            case BluetoothView.Done:
                ToList();
                return true;
            default:
                return false;
        }
    }

    private void Select(string id)
    {
        switch (View)
        {
            case BluetoothView.NoRadio when id == BackId:
                // Same as Esc: the navigation goes back to Settings when it sees this.
                LeaveRequested = true;
                break;
            case BluetoothView.List when id == AddId:
                Work = StartAsync();
                break;
            case BluetoothView.List when DeviceFor(id) is { } device:
                _forgetting = device;
                View = BluetoothView.Forget;
                _focusId = null;
                break;
            case BluetoothView.Forget when id == ForgetId:
                Work = ForgetAsync();
                break;
            case BluetoothView.Forget when id == KeepId:
                ToList();
                break;
            case BluetoothView.Add when FoundFor(id) is { } found:
                Work = PairAsync(found);
                break;
            case BluetoothView.Add or BluetoothView.Pairing or BluetoothView.Code when id == CancelId:
                CancelSession();
                break;
            case BluetoothView.Code when id is YesId or NoId:
                Work = ConfirmAsync(id == YesId);
                break;
            case BluetoothView.Done when id == OkId:
                ToList();
                break;
            case BluetoothView.Failed when id == RetryId:
                Work = StartAsync();
                break;
            case BluetoothView.Failed when id == BackId:
                ToList();
                break;
        }
    }

    /// <summary>Set when the person chose Back on the "no radio" screen: the page should go back to Settings.</summary>
    public bool LeaveRequested { get; private set; }

    // ---- Actions

    private async Task StartAsync()
    {
        _epoch++;
        Message = null;
        _chosen = null;
        _sessionOpen = true;
        View = BluetoothView.Add;
        _state = new BtPairingState(BtPhase.Looking, Found: []);
        _focusId = null;
        Changed?.Invoke();
        var state = await _client.StartPairingAsync();
        if (!_stopped && View == BluetoothView.Add)
        {
            ApplyState(state);
        }
    }

    private async Task PairAsync(BtFound found)
    {
        _epoch++;
        _chosen = found;
        View = BluetoothView.Pairing;
        _state = new BtPairingState(BtPhase.Pairing, DeviceId: found.Id, Name: found.Name, Kind: found.Kind);
        _focusId = null;
        Changed?.Invoke();
        var state = await _client.PairAsync(found.Id);
        if (!_stopped && View == BluetoothView.Pairing)
        {
            ApplyState(state);
        }
    }

    private async Task ConfirmAsync(bool yes)
    {
        _epoch++;
        View = BluetoothView.Pairing;
        _focusId = null;
        Changed?.Invoke();
        var state = await _client.ConfirmAsync(yes);
        if (!_stopped && View == BluetoothView.Pairing)
        {
            ApplyState(state);
        }
    }

    private async Task ForgetAsync()
    {
        _epoch++;
        var device = _forgetting;
        _forgetting = null;
        View = BluetoothView.List;
        _focusId = null;
        if (device is null)
        {
            return;
        }

        var ok = await _client.ForgetAsync(device.Id);
        Message = ok ? ForgottenText : ForgetFailedText;
        MessageIsError = !ok;
        _focusId = AddId;
        Changed?.Invoke();
        await RefreshAsync();
    }

    /// <summary>Ends pairing mode and goes back to the list. Sent the moment it is chosen; no waiting.</summary>
    private void CancelSession()
    {
        ToList();
    }

    private void SendCancel()
    {
        if (!_sessionOpen)
        {
            return;
        }

        _sessionOpen = false;
        _ = SafeCancelAsync();
    }

    private async Task SafeCancelAsync()
    {
        try
        {
            await _client.CancelAsync();
        }
        catch (Exception)
        {
            // The helper also ends the session by itself when nobody asks about it.
        }
    }

    private void ToList()
    {
        _epoch++;
        SendCancel();
        _state = BtPairingState.Idle;
        _chosen = null;
        _forgetting = null;
        View = BluetoothView.List;
        _focusId = null;
        Work = RefreshAsync();
    }

    /// <summary>The person is leaving the page (Back, Home, dispose, circuit closed): pairing mode ends now.</summary>
    public void Leave()
    {
        _stopped = true;
        _epoch++;
        SendCancel();
    }
}
