using Couchbox.Launcher.Focus;

namespace Couchbox.Apps.Home;

public enum SettingsMode
{
    Main,
    Camera,
    Triggers,
    Rooms,
    Room,
}

public sealed record SettingsRow(string Id, string Label, string? Detail = null);

/// <summary>
/// Home's own settings, behind the parental PIN (the launcher asks first, like every app's settings): the connection status, the doorbell (camera and what triggers it),
/// and which rooms and devices to hide. Nothing about Home is in Couchbox's main Settings.
/// </summary>
public sealed class HomeSettingsViewModel : INavPage
{
    public const string Title = "Home settings";

    public const string DoorbellRowId = "doorbell";
    public const string CameraRowId = "camera";
    public const string TriggersRowId = "triggers";
    public const string RoomsRowId = "rooms";
    public const string NoneId = "none";
    public const string HideRoomId = "hide-room";
    private const string Prefix = "x:";

    private readonly HomeServices _home;
    private int _index;
    private string? _room;

    public HomeSettingsViewModel(HomeServices home) => _home = home;

    public SettingsMode Mode { get; private set; } = SettingsMode.Main;

    public string? Status { get; private set; }

    public event Action? Changed;

    public int Index => Math.Clamp(_index, 0, Math.Max(0, Rows.Count - 1));

    public string? FocusId => Rows.Count == 0 ? null : Rows[Index].Id;

    private HomeSettings Settings => _home.Files.LoadSettings();

    /// <summary>Plain words about the connection (the address, never the token).</summary>
    public string ConnectionText => !_home.Files.HasConnection
        ? "Not set up yet. Use the Couchbox web page on a computer (Settings, Home Assistant)."
        : _home.Client.Status switch
        {
            HaStatus.Connected => "Connected to Home Assistant at " + _home.Client.Address,
            HaStatus.TokenRejected => "Home Assistant didn't accept the saved token. Enter a new one on the web page.",
            HaStatus.CantReach => "Can't reach Home Assistant at " + _home.Client.Address + ". Trying again.",
            _ => "Connecting to Home Assistant…",
        };

    public string Heading => Mode switch
    {
        SettingsMode.Camera => "Doorbell camera",
        SettingsMode.Triggers => "What rings the doorbell pop-up",
        SettingsMode.Rooms => "Rooms and devices",
        SettingsMode.Room => RoomName(_room),
        _ => Title,
    };

    private string RoomName(string? id)
    {
        var all = HaDashboard.BuildAll(_home.Client.States, _home.Client.Registry);
        return all.ByTab.Values.SelectMany(r => r).FirstOrDefault(r => r.Id == id)?.Name ?? "Room";
    }

    private IEnumerable<HaItem> AllItems(string? room) =>
        HaDashboard.BuildAll(_home.Client.States, _home.Client.Registry).ByTab.Values.SelectMany(r => r).Where(r => r.Id == room).SelectMany(r => r.Items)
            .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase);

    public IReadOnlyList<SettingsRow> Rows
    {
        get
        {
            var s = Settings;
            switch (Mode)
            {
                case SettingsMode.Camera:
                {
                    var rows = new List<SettingsRow> { new(NoneId, "No camera", s.Doorbell.Camera is null ? "chosen" : null) };
                    rows.AddRange(_home.Client.States.Where(x => x.Domain == "camera").OrderBy(x => x.FriendlyName, StringComparer.CurrentCultureIgnoreCase)
                        .Select(x => new SettingsRow(Prefix + x.EntityId, x.FriendlyName, s.Doorbell.Camera == x.EntityId ? "chosen" : null)));
                    return rows;
                }

                case SettingsMode.Triggers:
                {
                    var hidden = _home.Client.Registry?.Entities.Where(e => e.NotForDisplay).Select(e => e.EntityId).ToHashSet() ?? [];
                    return _home.Client.States.Where(x => DoorbellWatcher.CanTrigger(x.EntityId) && !hidden.Contains(x.EntityId))
                        .OrderBy(x => x.FriendlyName, StringComparer.CurrentCultureIgnoreCase)
                        .Select(x => new SettingsRow(Prefix + x.EntityId, x.FriendlyName, (s.Doorbell.Triggers.Contains(x.EntityId) ? "on · " : "off · ") + x.EntityId))
                        .ToList();
                }

                case SettingsMode.Rooms:
                {
                    var all = HaDashboard.BuildAll(_home.Client.States, _home.Client.Registry);
                    return all.ByTab.Values.SelectMany(r => r).GroupBy(r => r.Id).Select(g => new SettingsRow(Prefix + g.Key, g.First().Name, s.HiddenAreas.Contains(g.Key) ? "hidden" : "shown"))
                        .OrderBy(r => r.Label == HaDashboard.OtherName ? 1 : 0).ThenBy(r => r.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
                }

                case SettingsMode.Room:
                {
                    var rows = new List<SettingsRow> { new(HideRoomId, s.HiddenAreas.Contains(_room ?? "") ? "Show this room" : "Hide this room") };
                    rows.AddRange(AllItems(_room).Select(i => new SettingsRow(Prefix + i.EntityId, i.Name, s.HiddenEntities.Contains(i.EntityId) ? "hidden" : "shown")));
                    return rows;
                }

                default:
                    return
                    [
                        new(DoorbellRowId, "Doorbell pop-up", s.Doorbell.Enabled ? "on" : "off"),
                        new(CameraRowId, "Doorbell camera", s.Doorbell.Camera is { } c ? _home.Client.Get(c)?.FriendlyName ?? c : "none chosen"),
                        new(TriggersRowId, "What rings it", s.Doorbell.Triggers.Count == 0 ? "none chosen" : s.Doorbell.Triggers.Count + " chosen"),
                        new(RoomsRowId, "Rooms and devices", s.HiddenAreas.Count + s.HiddenEntities.Count == 0 ? "all shown" : (s.HiddenAreas.Count + s.HiddenEntities.Count) + " hidden"),
                    ];
            }
        }
    }

    public bool Handle(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Up:
                _index = Math.Max(0, Index - 1);
                Raise();
                return true;
            case NavCommand.Down:
                _index = Math.Min(Rows.Count - 1, Index + 1);
                Raise();
                return true;
            case NavCommand.Left or NavCommand.Right:
                return true;
            case NavCommand.Select:
                if (FocusId is { } id)
                {
                    Activate(id);
                }

                return true;
            case NavCommand.Back:
                if (Mode == SettingsMode.Main)
                {
                    return false;
                }

                var was = Mode;
                Mode = Mode == SettingsMode.Room ? SettingsMode.Rooms : SettingsMode.Main;
                _index = was switch { SettingsMode.Camera => 1, SettingsMode.Triggers => 2, SettingsMode.Rooms => 3, _ => 0 };
                if (was == SettingsMode.Room)
                {
                    _index = Math.Max(0, Rows.ToList().FindIndex(r => r.Id == Prefix + _room));
                }

                Raise();
                return true;
        }

        return false;
    }

    public bool HandleText(string key) => false;

    public void Activate(string id)
    {
        var s = Settings;
        switch (Mode)
        {
            case SettingsMode.Main:
                switch (id)
                {
                    case DoorbellRowId:
                        Save(s with { Doorbell = s.Doorbell with { Enabled = !s.Doorbell.Enabled } });
                        break;
                    case CameraRowId:
                        Go(SettingsMode.Camera, Math.Max(0, Rows.Count));
                        break;
                    case TriggersRowId:
                        Go(SettingsMode.Triggers, 0);
                        break;
                    case RoomsRowId:
                        Go(SettingsMode.Rooms, 0);
                        break;
                }

                break;
            case SettingsMode.Camera:
                Save(s with { Doorbell = s.Doorbell with { Camera = id == NoneId ? null : id[Prefix.Length..] } });
                Mode = SettingsMode.Main;
                _index = 1;
                break;
            case SettingsMode.Triggers:
                var trigger = id[Prefix.Length..];
                var list = s.Doorbell.Triggers.ToList();
                if (!list.Remove(trigger))
                {
                    list.Add(trigger);
                }

                Save(s with { Doorbell = s.Doorbell with { Triggers = list } });
                break;
            case SettingsMode.Rooms:
                _room = id[Prefix.Length..];
                Go(SettingsMode.Room, 0);
                break;
            case SettingsMode.Room:
                if (id == HideRoomId)
                {
                    Save(s with { HiddenAreas = Toggle(s.HiddenAreas, _room ?? "") });
                }
                else
                {
                    Save(s with { HiddenEntities = Toggle(s.HiddenEntities, id[Prefix.Length..]) });
                }

                break;
        }

        Raise();
    }

    private static IReadOnlySet<string> Toggle(IReadOnlySet<string> set, string id)
    {
        var copy = set.ToHashSet();
        if (!copy.Remove(id))
        {
            copy.Add(id);
        }

        return copy;
    }

    private void Go(SettingsMode mode, int index)
    {
        Mode = mode;
        _index = index;
        if (mode == SettingsMode.Camera)
        {
            var at = Rows.ToList().FindIndex(r => r.Detail == "chosen");
            _index = Math.Max(0, at);
        }
    }

    private void Save(HomeSettings settings) => Status = _home.Files.SaveSettings(settings) ? null : "Couldn't save that. Try again.";

    public void Click(int index)
    {
        if (index >= 0 && index < Rows.Count)
        {
            _index = index;
            Activate(Rows[index].Id);
        }
    }

    private void Raise() => Changed?.Invoke();
}
