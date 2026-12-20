using System.Text.Json.Nodes;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;

namespace Couchbox.Apps.Home;

public enum HomeMode
{
    Tiles,
    LightCard,
    Thermostat,
    Camera,
}

public enum HomeZone
{
    Top,
    Body,
}

/// <summary>One line of tiles, with the room's name above it when it is the room's first line.</summary>
public sealed record HomeRow(string? Heading, IReadOnlyList<HaItem> Items);

/// <summary>
/// The Home dashboard on the TV: the tab bar, the tiles, the light and thermostat cards, the full-screen camera, and the PIN pad for locks, garage doors and the alarm.
/// Remote and controller only. Back goes back one level (card, then tiles, then the tab bar, then Couchbox Home); Home and Guide always go to Couchbox Home.
/// </summary>
public sealed class HomeViewModel : INavPage, IClosablePage, IDisposable
{
    public const int GearIndex = 5;
    public const string DoneText = "Done";
    public const string FailedText = "That didn't work";
    public const string UnavailableText = "Unavailable";

    public const string NotSetUpTitle = "Home isn't set up yet";
    public const string CantReachTitle = "Can't reach Home Assistant";
    public const string TokenRejectedTitle = "Home Assistant didn't accept the sign-in";
    public const string ConnectingTitle = "Connecting to Home Assistant…";
    public const string TokenRejectedText = "Enter a new token on the Couchbox web page (Settings, Home Assistant).";
    public const string CantReachText = "Trying again. Check that Home Assistant is on and that this box is on the same network.";
    public const string CameraUnavailableText = "Camera unavailable";

    private static readonly TimeSpan FlashFor = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan TargetHold = TimeSpan.FromSeconds(4);

    private readonly HomeServices _home;
    private readonly PinStore _pins;
    private readonly Func<IReadOnlyList<string>> _webAddresses;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly Dictionary<string, (string Text, DateTimeOffset Until)> _flashes = [];
    private readonly Dictionary<string, (double Value, DateTimeOffset Until)> _targets = [];
    private HaDashboard _dashboard = new();
    private HashSet<string> _shown = [];
    private bool _dirty = true;
    private IReadOnlyList<HomeRow>? _rows;
    private HaTab? _rowsTab;
    private int _row;
    private int _col;
    private int _sub;

    public HomeViewModel(HomeServices home, PinStore pins, Func<IReadOnlyList<string>>? webAddresses = null, TimeProvider? time = null)
    {
        _home = home;
        _pins = pins;
        _webAddresses = webAddresses ?? (() => []);
        _time = time ?? TimeProvider.System;
        home.Client.Changed += OnClientChanged;
        home.Client.StateChanged += OnState;
        home.Client.RegistryChanged += OnStructure;
        home.Files.SettingsChanged += OnStructure;
        home.Notices.OpenRequested += OnOpenRequested;
        TakePendingOpen();
    }

    public HomeMode Mode { get; private set; }

    public HomeZone Zone { get; private set; } = HomeZone.Top;

    public HaTab Tab { get; private set; } = HaTab.Lights;

    public int TopIndex { get; private set; }

    public string? CameraId { get; private set; }

    /// <summary>The picture in the full-screen camera switched to fast stills (the moving picture would not start).</summary>
    public bool LiveStills { get; set; }

    public PinFlowModel? Pin { get; private set; }

    public string? PinCaption { get; private set; }

    /// <summary>The last action sent. Tests await it.</summary>
    public Task Work { get; private set; } = Task.CompletedTask;

    public event Action? Changed;

    /// <summary>The gear was pressed: open Home's settings (the page asks for the PIN).</summary>
    public event Action? SettingsRequested;

    public HaClient Client => _home.Client;

    public string TemperatureUnit => _home.Client.TemperatureUnit;

    // ---- what to draw ------------------------------------------------------------------------------------------------

    /// <summary>The headline of the one-screen failure states, or null when the dashboard shows.</summary>
    public string? ProblemTitle
    {
        get
        {
            if (!_home.Files.HasConnection || _home.Client.Status == HaStatus.NotSetUp)
            {
                return NotSetUpTitle;
            }

            if (_home.Client.Status == HaStatus.TokenRejected)
            {
                return TokenRejectedTitle;
            }

            if (!_home.Client.Loaded)
            {
                return _home.Client.Status == HaStatus.CantReach ? CantReachTitle : ConnectingTitle;
            }

            return null;
        }
    }

    public string? ProblemText => ProblemTitle switch
    {
        NotSetUpTitle => "On a computer on your home network, open the address below, sign in, then choose Settings and Home Assistant. Type the address of Home Assistant and paste a long-lived access token.",
        TokenRejectedTitle => TokenRejectedText,
        CantReachTitle => CantReachText,
        _ => null,
    };

    /// <summary>The Couchbox web page addresses to show with the not-set-up screen.</summary>
    public IReadOnlyList<string> WebAddresses => _webAddresses();

    /// <summary>Connected before but not right now: the tiles stay (greyed) with a line at the top.</summary>
    public string? StaleLine => ProblemTitle is not null ? null : _home.Client.Status switch
    {
        HaStatus.CantReach => "Can't reach Home Assistant. Showing the last known state. Trying again…",
        HaStatus.TokenRejected => TokenRejectedTitle + ". " + TokenRejectedText,
        _ => null,
    };

    public bool Stale => StaleLine is not null;

    public HaDashboard Dashboard
    {
        get
        {
            Refresh();
            return _dashboard;
        }
    }

    private void Refresh()
    {
        if (!_dirty)
        {
            return;
        }

        _dirty = false;
        _dashboard = HaDashboard.Build(_home.Client.States, _home.Client.Registry, _home.Files.LoadSettings());
        _shown = _dashboard.ByTab.Values.SelectMany(r => r).SelectMany(r => r.Items).Select(i => i.EntityId).ToHashSet();
        _rows = null;
    }

    public static int Columns(HaTab tab) => tab switch
    {
        HaTab.Climate => 3,
        HaTab.Cameras => 3,
        _ => 4,
    };

    public IReadOnlyList<HomeRow> Rows
    {
        get
        {
            Refresh();
            if (_rows is null || _rowsTab != Tab)
            {
                var rows = new List<HomeRow>();
                var width = Columns(Tab);
                foreach (var room in _dashboard.Rooms(Tab))
                {
                    var heading = _dashboard.Grouped ? room.Name : null;
                    for (var i = 0; i < room.Items.Count; i += width)
                    {
                        rows.Add(new HomeRow(i == 0 ? heading : null, room.Items.Skip(i).Take(width).ToList()));
                    }
                }

                _rows = rows;
                _rowsTab = Tab;
            }

            return _rows;
        }
    }

    public HaItem? Focused => Zone == HomeZone.Body && _row < Rows.Count && _col < Rows[_row].Items.Count ? Rows[_row].Items[_col] : null;

    public bool IsFocused(int row, int col, int sub) => Mode == HomeMode.Tiles && Zone == HomeZone.Body && row == _row && col == _col && sub == _sub;

    public HaState? StateOf(string entityId) => _home.Client.Get(entityId);

    public string TabName(HaTab tab) => HaDashboard.TabName(tab);

    public string EmptyText(HaTab tab) => tab switch
    {
        HaTab.Lights => "No lights found in Home Assistant.",
        HaTab.Climate => "No thermostats found in Home Assistant.",
        HaTab.Cameras => "No cameras found in Home Assistant.",
        HaTab.Scenes => "No scenes found in Home Assistant.",
        _ => "No locks, garage doors or alarms found in Home Assistant.",
    };

    public string? FlashFor_(string entityId)
    {
        lock (_gate)
        {
            return _flashes.TryGetValue(entityId, out var f) && _time.GetUtcNow() < f.Until ? f.Text : null;
        }
    }

    /// <summary>The temperature to show: what was just asked for (until Home Assistant reports it), else what Home Assistant reports.</summary>
    public double? TargetShown(HaState state)
    {
        lock (_gate)
        {
            if (_targets.TryGetValue(state.EntityId, out var t) && _time.GetUtcNow() < t.Until)
            {
                return t.Value;
            }
        }

        return HaActions.Target(state);
    }

    public IReadOnlyList<HaItem> Cameras => Dashboard.Rooms(HaTab.Cameras).SelectMany(r => r.Items).ToList();

    public string CameraName => CameraId is null ? "" : _home.Client.Get(CameraId)?.FriendlyName ?? HaState.Pretty(CameraId);

    public bool CameraWorks => CameraId is not null && _home.Client.Get(CameraId) is { Unavailable: false };

    // ---- keys --------------------------------------------------------------------------------------------------------

    public bool HandleText(string key)
    {
        if (Pin is not null)
        {
            return Pin.HandleText(key);
        }

        return false;
    }

    public bool Handle(NavCommand command)
    {
        if (Pin is not null)
        {
            if (command == NavCommand.Back)
            {
                CancelPin();
                return true;
            }

            return Pin.Handle(command);
        }

        switch (Mode)
        {
            case HomeMode.LightCard:
                return HandleLightCard(command);
            case HomeMode.Thermostat:
                return HandleThermostat(command);
            case HomeMode.Camera:
                return HandleCamera(command);
        }

        return HandleTiles(command);
    }

    private bool HandleTiles(NavCommand command)
    {
        if (ProblemTitle is not null)
        {
            if (command == NavCommand.Select)
            {
                SettingsRequested?.Invoke();
                return true;
            }

            return false;
        }

        switch (command)
        {
            case NavCommand.PagePrevious:
                SetTab(-1);
                return true;
            case NavCommand.PageNext:
                SetTab(1);
                return true;
            case NavCommand.Back:
                if (Zone == HomeZone.Body)
                {
                    Zone = HomeZone.Top;
                    TopIndex = Array.IndexOf(HaDashboard.Tabs, Tab);
                    Raise();
                    return true;
                }

                return false;
        }

        if (Zone == HomeZone.Top)
        {
            switch (command)
            {
                case NavCommand.Left:
                    MoveTop(-1);
                    return true;
                case NavCommand.Right:
                    MoveTop(1);
                    return true;
                case NavCommand.Down:
                case NavCommand.Select:
                    if (TopIndex == GearIndex)
                    {
                        if (command == NavCommand.Select)
                        {
                            SettingsRequested?.Invoke();
                        }

                        return true;
                    }

                    EnterBody();
                    return true;
                default:
                    return true;
            }
        }

        switch (command)
        {
            case NavCommand.Left:
                if (_sub == 1)
                {
                    _sub = 0;
                }
                else if (_col > 0)
                {
                    _col--;
                    _sub = HasChip(_row, _col) ? 1 : 0;
                }

                Raise();
                return true;
            case NavCommand.Right:
                if (_sub == 0 && HasChip(_row, _col))
                {
                    _sub = 1;
                }
                else if (_col < Rows[_row].Items.Count - 1)
                {
                    _col++;
                    _sub = 0;
                }

                Raise();
                return true;
            case NavCommand.Up:
                if (_row > 0)
                {
                    _row--;
                    _col = Math.Min(_col, Rows[_row].Items.Count - 1);
                    _sub = 0;
                }
                else
                {
                    Zone = HomeZone.Top;
                    TopIndex = Array.IndexOf(HaDashboard.Tabs, Tab);
                }

                Raise();
                return true;
            case NavCommand.Down:
                if (_row < Rows.Count - 1)
                {
                    _row++;
                    _col = Math.Min(_col, Rows[_row].Items.Count - 1);
                    _sub = 0;
                }

                Raise();
                return true;
            case NavCommand.Select:
                if (Focused is { } item)
                {
                    Press(item, _sub);
                }

                return true;
        }

        return false;
    }

    /// <summary>A light that can be dimmed shows a small "dim" chip next to its tile: OK on the chip opens the card.</summary>
    public bool HasChip(int row, int col) => row < Rows.Count && col < Rows[row].Items.Count && Rows[row].Items[col] is { Kind: HaKind.Light } item && HaActions.Dimmable(item, StateOf(item.EntityId));

    private void MoveTop(int step)
    {
        TopIndex = Math.Clamp(TopIndex + step, 0, GearIndex);
        if (TopIndex < HaDashboard.Tabs.Length)
        {
            SelectTab(HaDashboard.Tabs[TopIndex]);
        }

        Raise();
    }

    private void SetTab(int step)
    {
        var next = (Array.IndexOf(HaDashboard.Tabs, Tab) + step + HaDashboard.Tabs.Length) % HaDashboard.Tabs.Length;
        SelectTab(HaDashboard.Tabs[next]);
        if (Zone == HomeZone.Top)
        {
            TopIndex = next;
        }

        Raise();
    }

    private void SelectTab(HaTab tab)
    {
        if (Tab == tab)
        {
            return;
        }

        Tab = tab;
        _row = 0;
        _col = 0;
        _sub = 0;
        _rows = null;
        if (Zone == HomeZone.Body && Rows.Count == 0)
        {
            Zone = HomeZone.Top;
        }
    }

    private void EnterBody()
    {
        if (Rows.Count == 0)
        {
            return;
        }

        Zone = HomeZone.Body;
        _row = Math.Clamp(_row, 0, Rows.Count - 1);
        _col = Math.Clamp(_col, 0, Rows[_row].Items.Count - 1);
        _sub = 0;
        Raise();
    }

    // ---- pressing a tile ----------------------------------------------------------------------------------------------

    /// <summary>Highlights a tile and presses it (OK, or a click).</summary>
    public void Click(int row, int col, int sub)
    {
        if (Mode != HomeMode.Tiles || ProblemTitle is not null || row >= Rows.Count || col >= Rows[row].Items.Count)
        {
            return;
        }

        Zone = HomeZone.Body;
        _row = row;
        _col = col;
        _sub = sub == 1 && HasChip(row, col) ? 1 : 0;
        Press(Rows[row].Items[col], _sub);
    }

    public void ClickTop(int index)
    {
        if (Mode != HomeMode.Tiles || Pin is not null)
        {
            return;
        }

        Zone = HomeZone.Top;
        TopIndex = Math.Clamp(index, 0, GearIndex);
        if (TopIndex == GearIndex)
        {
            SettingsRequested?.Invoke();
        }
        else
        {
            SelectTab(HaDashboard.Tabs[TopIndex]);
            EnterBody();
        }

        Raise();
    }

    private void Press(HaItem item, int sub)
    {
        var state = StateOf(item.EntityId);
        if (!HaActions.NeedsPin(item.Kind) && !HaActions.Pressable(state))
        {
            Flash(item.EntityId, UnavailableText);
            return;
        }

        switch (item.Kind)
        {
            case HaKind.Light when sub == 1:
                Mode = HomeMode.LightCard;
                break;
            case HaKind.Light or HaKind.Switch:
                if (HaActions.Toggle(item, state) is { } toggle)
                {
                    Work = SendAsync(item.EntityId, toggle, confirm: false);
                }

                break;
            case HaKind.Climate:
                Mode = HomeMode.Thermostat;
                break;
            case HaKind.Camera:
                OpenCamera(item.EntityId);
                return;
            case HaKind.Scene or HaKind.Script:
                if (HaActions.RunScene(item, state) is { } run)
                {
                    Work = SendAsync(item.EntityId, run, confirm: true);
                }

                break;
            default:
                BeginSecure(item, state);
                break;
        }

        Raise();
    }

    private void BeginSecure(HaItem item, HaState? state)
    {
        if (HaActions.Secure(item, state) is not { } secure)
        {
            Flash(item.EntityId, UnavailableText);
            return;
        }

        CancelPin(raise: false);
        PinCaption = item.Name;
        var pin = new PinFlowModel(_pins, new PinSession(), PinFlowMode.Unlock)
        {
            EnterPrompt = $"Enter your PIN to {secure.Verb} {item.Name}",
        };
        pin.Finished += () =>
        {
            Pin = null;
            PinCaption = null;
            Work = SendAsync(item.EntityId, secure.Call, confirm: true);
            Raise();
        };
        Pin = pin;
    }

    private void CancelPin(bool raise = true)
    {
        Pin = null;
        PinCaption = null;
        if (raise)
        {
            Raise();
        }
    }

    private async Task SendAsync(string entityId, HaServiceCall call, bool confirm)
    {
        var result = await _home.Client.CallServiceAsync(call.Domain, call.Service, call.EntityId, call.Data);
        if (!result.Ok)
        {
            lock (_gate)
            {
                _targets.Remove(entityId);
            }

            Flash(entityId, FailedText);
        }
        else if (confirm)
        {
            Flash(entityId, DoneText);
        }
    }

    private void Flash(string entityId, string text)
    {
        lock (_gate)
        {
            _flashes[entityId] = (text, _time.GetUtcNow() + FlashFor);
        }

        Raise();
        // The text goes away by itself: draw again when it is over.
        var timer = _time.CreateTimer(_ => Raise(), null, FlashFor + TimeSpan.FromMilliseconds(100), Timeout.InfiniteTimeSpan);
        _ = timer;
    }

    // ---- cards ---------------------------------------------------------------------------------------------------------

    private bool HandleLightCard(NavCommand command)
    {
        var item = Focused;
        switch (command)
        {
            case NavCommand.Back:
                Mode = HomeMode.Tiles;
                Raise();
                return true;
            case NavCommand.Left or NavCommand.Right when item is not null:
                if (HaActions.Dim(item, StateOf(item.EntityId), command == NavCommand.Left ? -1 : 1) is { } dim)
                {
                    Work = SendAsync(item.EntityId, dim, confirm: false);
                }

                return true;
            case NavCommand.Select when item is not null:
                if (HaActions.Toggle(item, StateOf(item.EntityId)) is { } toggle)
                {
                    Work = SendAsync(item.EntityId, toggle, confirm: false);
                }

                return true;
            case NavCommand.Home:
                return false;
            default:
                return command is not (NavCommand.PagePrevious or NavCommand.PageNext);
        }
    }

    private bool HandleThermostat(NavCommand command)
    {
        var item = Focused;
        switch (command)
        {
            case NavCommand.Back:
                Mode = HomeMode.Tiles;
                Raise();
                return true;
            case NavCommand.Up or NavCommand.Down when item is not null:
                Warm(item, command == NavCommand.Up ? 1 : -1);
                return true;
            case NavCommand.Home:
                return false;
            default:
                return command is not (NavCommand.PagePrevious or NavCommand.PageNext);
        }
    }

    /// <summary>One degree warmer (+1) or cooler (-1). Quick presses add up: the next one starts from what was just asked for.</summary>
    public void Warm(HaItem item, int degrees)
    {
        var state = StateOf(item.EntityId);
        if (state is null || state.Unavailable)
        {
            Flash(item.EntityId, UnavailableText);
            return;
        }

        var basis = state;
        lock (_gate)
        {
            if (_targets.TryGetValue(item.EntityId, out var t) && _time.GetUtcNow() < t.Until)
            {
                var attributes = (JsonObject)state.Attributes.DeepClone();
                attributes["temperature"] = t.Value;
                basis = state with { Attributes = attributes };
            }
        }

        if (HaActions.Warmer(item, basis, degrees) is not { } call)
        {
            Flash(item.EntityId, HaActions.Target(state) is null ? "Change this one in Home Assistant" : "That's as far as it goes");
            return;
        }

        lock (_gate)
        {
            _targets[item.EntityId] = (call.Data!["temperature"]!.GetValue<double>(), _time.GetUtcNow() + TargetHold);
        }

        Raise();
        Work = SendAsync(item.EntityId, call, confirm: false);
    }

    private bool HandleCamera(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Back:
                CloseCamera();
                return true;
            case NavCommand.Left or NavCommand.Right:
                var all = Cameras;
                var at = all.ToList().FindIndex(c => c.EntityId == CameraId);
                if (all.Count > 1 && at >= 0)
                {
                    CameraId = all[(at + (command == NavCommand.Left ? -1 : 1) + all.Count) % all.Count].EntityId;
                    LiveStills = false;
                    Raise();
                }

                return true;
            case NavCommand.Home:
                return false;
            default:
                return command is not (NavCommand.PagePrevious or NavCommand.PageNext);
        }
    }

    /// <summary>Opens a camera full screen (OK on its tile, or OK on the doorbell card).</summary>
    public void OpenCamera(string entityId)
    {
        CancelPin(raise: false);
        SelectTab(HaTab.Cameras);
        Zone = HomeZone.Body;
        var rows = Rows;
        for (var r = 0; r < rows.Count; r++)
        {
            var c = rows[r].Items.ToList().FindIndex(i => i.EntityId == entityId);
            if (c >= 0)
            {
                _row = r;
                _col = c;
                _sub = 0;
            }
        }

        CameraId = entityId;
        LiveStills = false;
        Mode = HomeMode.Camera;
        Raise();
    }

    private void CloseCamera()
    {
        Mode = HomeMode.Tiles;
        CameraId = null;
        Raise();
    }

    /// <summary>Home pressed: everything open is left behind.</summary>
    public void Close()
    {
        CancelPin(raise: false);
        Mode = HomeMode.Tiles;
        CameraId = null;
    }

    // ---- changes that arrive ---------------------------------------------------------------------------------------------

    private void OnClientChanged()
    {
        _dirty = true;
        Raise();
    }

    private void OnStructure()
    {
        _dirty = true;
        Raise();
    }

    private void OnState(HaStateChange change)
    {
        if (change.Old is null || change.New is null)
        {
            _dirty = true;
        }
        else if (!_dirty && !_shown.Contains(change.EntityId) && change.EntityId != CameraId)
        {
            return;
        }

        if (!change.Initial)
        {
            lock (_gate)
            {
                if (change.New is not null && _targets.TryGetValue(change.EntityId, out var t) && HaActions.Target(change.New) == t.Value)
                {
                    _targets.Remove(change.EntityId);
                }
            }

            Raise();
        }
    }

    private void OnOpenRequested(string appId)
    {
        if (appId == HomeServices.AppId)
        {
            TakePendingOpen();
        }
    }

    private void TakePendingOpen()
    {
        if (_home.Notices.TakeOpen(HomeServices.AppId) is { } camera && CameraProxy.EntityPattern.IsMatch(camera))
        {
            OpenCamera(camera);
        }
    }

    private void Raise()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception)
        {
        }
    }

    public void Dispose()
    {
        _home.Client.Changed -= OnClientChanged;
        _home.Client.StateChanged -= OnState;
        _home.Client.RegistryChanged -= OnStructure;
        _home.Files.SettingsChanged -= OnStructure;
        _home.Notices.OpenRequested -= OnOpenRequested;
    }
}
