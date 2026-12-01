using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Network;

public enum NetView
{
    /// <summary>One card per connection, with its buttons.</summary>
    Overview,

    /// <summary>Automatic or Manual for one connection.</summary>
    Connection,

    /// <summary>The Manual form.</summary>
    Manual,

    /// <summary>The list of Wi-Fi networks.</summary>
    Wifi,
}

public sealed record NetItem(string Id, string Label);

/// <summary>
/// Everything the Network page does, without any markup, so it can be tested with arrows and Enter.
/// Esc closes the keyboard first, then goes back one view, then leaves the page.
/// </summary>
public sealed class NetworkViewModel : INavPage
{
    public static readonly string[] FieldKeys =
        [ManualValidator.Address, ManualValidator.Mask, ManualValidator.Gateway, ManualValidator.Dns1, ManualValidator.Dns2];

    private const string PasswordTarget = "wifi-password";

    private readonly INetClient _client;
    private string? _focusId;
    private string? _joining;
    private bool _refreshing;

    public NetworkViewModel(INetClient client) => _client = client;

    public event Action? Changed;

    public NetStatus? Status { get; private set; }

    /// <summary>The network service did not answer.</summary>
    public bool Unavailable { get; private set; }

    public NetView View { get; private set; } = NetView.Overview;

    /// <summary>The connection being changed or scanned.</summary>
    public string? CurrentInterface { get; private set; }

    public string? Message { get; private set; }

    public bool MessageIsError { get; private set; }

    public bool Busy { get; private set; }

    public bool Scanning { get; private set; }

    public WifiScan? Scan { get; private set; }

    public KeyboardModel? Keyboard { get; private set; }

    public Dictionary<string, string> Fields { get; } = new();

    public Dictionary<string, string> FieldErrors { get; } = new();

    /// <summary>The last background action. Tests await it.</summary>
    public Task Work { get; private set; } = Task.CompletedTask;

    public string? FocusId => Items.Any(i => i.Id == _focusId) ? _focusId : Items.FirstOrDefault()?.Id;

    public NetInterface? Interface(string? id) => Status?.Interfaces.FirstOrDefault(i => i.Id == id);

    public IReadOnlyList<NetItem> Items => View switch
    {
        NetView.Overview => OverviewItems(),
        NetView.Connection => new List<NetItem>
        {
            new NetItem("auto", "Automatic"),
            new NetItem("manual", "Manual"),
            new NetItem("back", "Back"),
        },
        NetView.Manual => FieldKeys.Select(k => new NetItem("f:" + k, FieldLabel(k)))
            .Append(new NetItem("apply", "Apply"))
            .Append(new NetItem("cancel", "Cancel"))
            .ToList(),
        NetView.Wifi => (Scan?.Networks ?? []).Select((n, i) => new NetItem("net:" + i, n.Ssid))
            .Append(new NetItem("rescan", "Scan again"))
            .Append(new NetItem("back", "Back"))
            .ToList(),
        _ => new List<NetItem>(),
    };

    public static string FieldLabel(string key) => key switch
    {
        ManualValidator.Address => "IP address",
        ManualValidator.Mask => "Subnet mask",
        ManualValidator.Gateway => "Gateway",
        ManualValidator.Dns1 => "DNS 1",
        ManualValidator.Dns2 => "DNS 2 (optional)",
        _ => key,
    };

    // ---- loading ------------------------------------------------------------------------

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (_refreshing)
        {
            return;
        }

        _refreshing = true;
        try
        {
            var status = await _client.GetStatusAsync(ct);
            Unavailable = status is null;
            if (status is not null)
            {
                // The trial ended (kept or put back): "Trying the new settings…" is no longer true.
                if (Status?.Pending is not null && status.Pending is null && Message == TryingMessage)
                {
                    Message = null;
                }

                Status = status;
            }
        }
        finally
        {
            _refreshing = false;
        }

        Changed?.Invoke();
    }

    // ---- input --------------------------------------------------------------------------

    public bool Handle(NavCommand command)
    {
        if (Keyboard is { } keyboard)
        {
            var outcome = keyboard.Apply(command);
            if (outcome != KeyboardOutcome.None)
            {
                CloseKeyboard(keyboard, outcome);
            }

            Changed?.Invoke();
            return true;
        }

        if (Busy)
        {
            // A join or an apply is in progress. Wait for it.
            return true;
        }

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
                Select(FocusId);
                break;
            case NavCommand.Back:
                if (View == NetView.Overview)
                {
                    used = false;
                }
                else
                {
                    Message = null;
                    Show(NetView.Overview);
                }

                break;
        }

        Changed?.Invoke();
        return used;
    }

    public bool HandleText(string key)
    {
        if (Keyboard is null)
        {
            return false;
        }

        var used = Keyboard.TypeFromKeyboard(key);
        Changed?.Invoke();
        return used;
    }

    /// <summary>A mouse click on a button: highlight it and press it.</summary>
    public void Activate(string id)
    {
        if (Keyboard is not null || Busy)
        {
            return;
        }

        _focusId = id;
        Select(id);
        Changed?.Invoke();
    }

    public void ClickKey(int row, int column)
    {
        if (Keyboard is not { } keyboard)
        {
            return;
        }

        var outcome = keyboard.Click(row, column);
        if (outcome != KeyboardOutcome.None)
        {
            CloseKeyboard(keyboard, outcome);
        }

        Changed?.Invoke();
    }

    // ---- actions ------------------------------------------------------------------------

    private void Move(int delta)
    {
        var items = Items;
        if (items.Count == 0)
        {
            return;
        }

        var current = items.ToList().FindIndex(i => i.Id == FocusId);
        _focusId = items[Math.Clamp(current + delta, 0, items.Count - 1)].Id;
    }

    private void Show(NetView view, string? focus = null)
    {
        View = view;
        _focusId = focus;
        if (view == NetView.Overview)
        {
            CurrentInterface = null;
            FieldErrors.Clear();
        }
    }

    private void Select(string? id)
    {
        if (id is null)
        {
            return;
        }

        if (id.StartsWith("settings:", StringComparison.Ordinal))
        {
            CurrentInterface = id["settings:".Length..];
            Message = null;
            Show(NetView.Connection, Interface(CurrentInterface)?.Mode == ConnectionMode.Manual ? "manual" : "auto");
            return;
        }

        if (id.StartsWith("choose:", StringComparison.Ordinal))
        {
            CurrentInterface = id["choose:".Length..];
            Message = null;
            Show(NetView.Wifi);
            StartScan();
            return;
        }

        if (id.StartsWith("forget:", StringComparison.Ordinal))
        {
            var iface = id["forget:".Length..];
            if (Interface(iface)?.Ssid is { } ssid)
            {
                Start(async () =>
                {
                    Message = "Forgetting…";
                    MessageIsError = false;
                    Changed?.Invoke();
                    var result = await _client.ForgetAsync(iface, ssid);
                    Say(result.Ok ? $"Forgot {ssid}." : result.Message ?? "Couldn't do that.", !result.Ok);
                    await RefreshAsync();
                });
            }

            return;
        }

        if (id.StartsWith("net:", StringComparison.Ordinal) && int.TryParse(id["net:".Length..], out var index))
        {
            PickNetwork(index);
            return;
        }

        if (id.StartsWith("f:", StringComparison.Ordinal))
        {
            var key = id["f:".Length..];
            OpenKeyboard(new KeyboardModel(FieldLabel(key), Fields.GetValueOrDefault(key, string.Empty), numeric: true, secret: false), key);
            return;
        }

        switch (id)
        {
            case "keep":
                Start(async () =>
                {
                    var result = await _client.ConfirmAsync();
                    Say(result.Ok ? "Settings kept." : result.Message ?? "Couldn't do that.", !result.Ok);
                    await RefreshAsync();
                });
                break;
            case "retry":
                Start(() => RefreshAsync());
                break;
            case "auto":
                Start(async () =>
                {
                    var result = await _client.SetAsync(CurrentInterface ?? string.Empty, ConnectionMode.Automatic, null);
                    if (result.Ok)
                    {
                        Say("Using automatic settings.", false);
                        Show(NetView.Overview);
                    }
                    else
                    {
                        Say(result.Message ?? "Couldn't do that.", true);
                    }

                    await RefreshAsync();
                });
                break;
            case "manual":
                FillFields();
                FieldErrors.Clear();
                Message = null;
                Show(NetView.Manual, "f:" + ManualValidator.Address);
                break;
            case "apply":
                Apply();
                break;
            case "rescan":
                StartScan();
                break;
            case "back":
            case "cancel":
                Message = null;
                Show(NetView.Overview);
                break;
        }
    }

    private void FillFields()
    {
        Fields.Clear();
        var iface = Interface(CurrentInterface);
        if (iface?.Manual is { } m)
        {
            Fields[ManualValidator.Address] = m.Address ?? string.Empty;
            Fields[ManualValidator.Mask] = m.Mask ?? Ipv4.PrefixToMask(24);
            Fields[ManualValidator.Gateway] = m.Gateway ?? string.Empty;
            Fields[ManualValidator.Dns1] = m.DnsServers.ElementAtOrDefault(0) ?? string.Empty;
            Fields[ManualValidator.Dns2] = m.DnsServers.ElementAtOrDefault(1) ?? string.Empty;
            return;
        }

        // Start from what the connection uses now; that is the likeliest thing to change a little.
        var dns = (iface?.Dns ?? []).Where(d => Ipv4.TryParse(d, out _)).ToArray();
        Fields[ManualValidator.Address] = iface?.Address ?? string.Empty;
        Fields[ManualValidator.Mask] = iface?.SubnetMask ?? Ipv4.PrefixToMask(24);
        Fields[ManualValidator.Gateway] = iface?.Gateway ?? string.Empty;
        Fields[ManualValidator.Dns1] = dns.ElementAtOrDefault(0) ?? string.Empty;
        Fields[ManualValidator.Dns2] = dns.ElementAtOrDefault(1) ?? string.Empty;
    }

    private ManualFields CurrentFields() => new(
        Fields.GetValueOrDefault(ManualValidator.Address),
        Fields.GetValueOrDefault(ManualValidator.Mask),
        Fields.GetValueOrDefault(ManualValidator.Gateway),
        Fields.GetValueOrDefault(ManualValidator.Dns1),
        Fields.GetValueOrDefault(ManualValidator.Dns2));

    private void Apply()
    {
        var fields = CurrentFields();
        var local = ManualValidator.Validate(fields);
        if (!local.Ok)
        {
            ShowFieldErrors(local.Errors);
            return;
        }

        FieldErrors.Clear();
        var iface = CurrentInterface ?? string.Empty;
        Start(async () =>
        {
            var result = await _client.SetAsync(iface, ConnectionMode.Manual, fields);
            if (result.Ok)
            {
                Say(TryingMessage, false);
                Show(NetView.Overview);
                await RefreshAsync();
                _focusId = "keep";
            }
            else if (result.Errors is { Count: > 0 } errors)
            {
                ShowFieldErrors(errors);
            }
            else
            {
                Say(result.Message ?? "Couldn't do that.", true);
            }
        });
    }

    private void ShowFieldErrors(Dictionary<string, string> errors)
    {
        FieldErrors.Clear();
        foreach (var (key, text) in errors)
        {
            FieldErrors[key] = text;
        }

        Say("Check the settings marked below.", true);
        var first = FieldKeys.FirstOrDefault(FieldErrors.ContainsKey);
        if (first is not null)
        {
            _focusId = "f:" + first;
        }
    }

    private void StartScan()
    {
        if (Scanning)
        {
            return;
        }

        // Not Busy: the person can still press Esc while the scan runs.
        Scanning = true;
        Scan = null;
        Message = null;
        Work = ScanAsync();
    }

    private async Task ScanAsync()
    {
        try
        {
            var scan = await _client.ScanAsync(CurrentInterface);
            if (View != NetView.Wifi)
            {
                return;
            }

            Scan = scan;
            if (!scan.Ok)
            {
                Say("Couldn't look for networks right now.", true);
            }
            else if (scan.Networks.Length == 0)
            {
                Say("No networks found. Try scanning again.", false);
            }

            _focusId = scan.Networks.Length > 0 ? "net:0" : "rescan";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Say("Couldn't look for networks right now.", true);
        }
        finally
        {
            Scanning = false;
            Changed?.Invoke();
        }
    }

    private void PickNetwork(int index)
    {
        var network = Scan?.Networks.ElementAtOrDefault(index);
        if (network is null)
        {
            return;
        }

        if (network.Connected)
        {
            Say($"Already connected to {network.Ssid}.", false);
        }
        else if (!network.Supported)
        {
            Say("Couchbox can't join this kind of network.", true);
        }
        else if (network.Secured && !network.Known)
        {
            AskPassword(network.Ssid, string.Empty);
        }
        else
        {
            Join(network.Ssid, null);
        }
    }

    private void AskPassword(string ssid, string initial)
    {
        _joining = ssid;
        OpenKeyboard(new KeyboardModel($"Password for {ssid}", initial, numeric: false, secret: true), PasswordTarget);
    }

    private string _keyboardTarget = string.Empty;

    private void OpenKeyboard(KeyboardModel keyboard, string target)
    {
        _keyboardTarget = target;
        Keyboard = keyboard;
    }

    private void CloseKeyboard(KeyboardModel keyboard, KeyboardOutcome outcome)
    {
        Keyboard = null;
        if (outcome != KeyboardOutcome.Done)
        {
            // Esc: nothing typed is kept; the field and the network stay as they were.
            return;
        }

        if (_keyboardTarget == PasswordTarget)
        {
            if (_joining is { } ssid)
            {
                if (!IwdProfile.ValidPassword(keyboard.Text))
                {
                    Say("Wi-Fi passwords are 8 to 63 characters.", true);
                    AskPassword(ssid, keyboard.Text);
                    return;
                }

                Join(ssid, keyboard.Text);
            }

            return;
        }

        Fields[_keyboardTarget] = keyboard.Text.Trim();
        FieldErrors.Remove(_keyboardTarget);
    }

    private void Join(string ssid, string? password)
    {
        Say("Connecting…", false);
        Start(async () =>
        {
            var result = await _client.ConnectAsync(CurrentInterface, ssid, password);
            if (result.Ok)
            {
                Say("Connected", false);
                Show(NetView.Overview);
                await RefreshAsync();
            }
            else if (result.Code == NetCodes.WrongPassword)
            {
                Say("Wrong password, try again.", true);
                AskPassword(ssid, string.Empty);
            }
            else
            {
                Say(result.Code == NetCodes.CouldNotConnect ? "Couldn't connect." : result.Message ?? "Couldn't connect.", true);
            }
        });
    }

    private const string TryingMessage = "Trying the new settings…";

    private void Say(string text, bool error)
    {
        Message = text;
        MessageIsError = error;
    }

    /// <summary>Runs one action in the background with the page locked, and always tells the page when it ends.</summary>
    private void Start(Func<Task> action)
    {
        Busy = true;
        Changed?.Invoke();
        Work = Run(action);
    }

    private async Task Run(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Say("Something went wrong. Try again.", true);
        }
        finally
        {
            Busy = false;
            Changed?.Invoke();
        }
    }

    private List<NetItem> OverviewItems()
    {
        var items = new List<NetItem>();
        if (Status is null)
        {
            if (Unavailable)
            {
                items.Add(new("retry", "Try again"));
            }

            return items;
        }

        if (Status.Pending is not null)
        {
            items.Add(new("keep", "Keep these settings"));
        }

        foreach (var iface in Status.Interfaces)
        {
            if (iface.Kind == NetKind.Wifi)
            {
                items.Add(new("choose:" + iface.Id, "Choose a Wi-Fi network"));
                if (iface.Ssid is not null)
                {
                    items.Add(new("forget:" + iface.Id, "Forget this network"));
                }
            }

            items.Add(new("settings:" + iface.Id, "Change settings"));
        }

        return items;
    }
}
