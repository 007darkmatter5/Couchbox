namespace Couchbox.Apps.Home;

/// <summary>What kind of tile an entity gets.</summary>
public enum HaKind
{
    Light,
    Switch,
    Climate,
    Camera,
    Scene,
    Script,
    Lock,
    Garage,
    Alarm,
}

/// <summary>One thing on the dashboard. Its live state is read from the connection when it is drawn.</summary>
public sealed record HaItem(string EntityId, HaKind Kind, string Name, string? AreaId, string AreaName);

/// <summary>One room of one tab.</summary>
public sealed record HaRoom(string Id, string Name, IReadOnlyList<HaItem> Items);

public enum HaTab
{
    Lights,
    Climate,
    Cameras,
    Scenes,
    Security,
}

/// <summary>The tabs, grouped by room.</summary>
public sealed class HaDashboard
{
    public static readonly HaTab[] Tabs = [HaTab.Lights, HaTab.Climate, HaTab.Cameras, HaTab.Scenes, HaTab.Security];

    public IReadOnlyDictionary<HaTab, IReadOnlyList<HaRoom>> ByTab { get; init; } = new Dictionary<HaTab, IReadOnlyList<HaRoom>>();

    /// <summary>True when the rooms could be read. False: one flat list per tab, sorted by name.</summary>
    public bool Grouped { get; init; }

    public IReadOnlyList<HaRoom> Rooms(HaTab tab) => ByTab.TryGetValue(tab, out var r) ? r : [];

    public static string TabName(HaTab tab) => tab switch
    {
        HaTab.Lights => "Lights",
        HaTab.Climate => "Climate",
        HaTab.Cameras => "Cameras",
        HaTab.Scenes => "Scenes",
        _ => "Security",
    };

    public const string OtherName = "Other";
    public const string AllName = "All";

    /// <summary>The tab an entity belongs on, or null when it is not shown at all.</summary>
    public static (HaTab Tab, HaKind Kind)? Classify(HaState state) => state.Domain switch
    {
        "light" => (HaTab.Lights, HaKind.Light),
        "switch" => (HaTab.Lights, HaKind.Switch),
        "climate" => (HaTab.Climate, HaKind.Climate),
        "camera" => (HaTab.Cameras, HaKind.Camera),
        "scene" => (HaTab.Scenes, HaKind.Scene),
        "script" => (HaTab.Scenes, HaKind.Script),
        "lock" => (HaTab.Security, HaKind.Lock),
        "cover" when state.Text("device_class") == "garage" => (HaTab.Security, HaKind.Garage),
        "alarm_control_panel" => (HaTab.Security, HaKind.Alarm),
        _ => null,
    };

    /// <summary>
    /// Builds the dashboard. With the registry: hidden, disabled, diagnostic and config entities are left out, a thing's room is its own or its device's, and room
    /// switches (a switch with no room is not a lamp) join the lights. Without it: everything that fits a tab, in flat lists. <paramref name="settings"/> hides what the person hid
    /// (pass <see cref="HomeSettings.Empty"/> to see everything, as the settings screen does).
    /// </summary>
    public static HaDashboard Build(IEnumerable<HaState> states, HaRegistry? registry, HomeSettings settings)
    {
        var grouped = registry is not null;
        var regById = registry?.Entities.ToDictionary(e => e.EntityId, StringComparer.Ordinal) ?? [];
        var deviceArea = registry?.Devices.Where(d => d.AreaId is not null).ToDictionary(d => d.Id, d => d.AreaId!) ?? [];
        var areaName = registry?.Areas.ToDictionary(a => a.Id, a => a.Name) ?? [];
        var items = new Dictionary<HaTab, List<HaItem>>();
        foreach (var state in states)
        {
            if (Classify(state) is not { } c)
            {
                continue;
            }

            regById.TryGetValue(state.EntityId, out var reg);
            if (reg is { NotForDisplay: true } || settings.HiddenEntities.Contains(state.EntityId))
            {
                continue;
            }

            string? area = null;
            if (reg is not null)
            {
                area = reg.AreaId ?? (reg.DeviceId is not null && deviceArea.TryGetValue(reg.DeviceId, out var da) ? da : null);
                if (area is not null && !areaName.ContainsKey(area))
                {
                    area = null;
                }
            }

            if (grouped && c.Kind == HaKind.Switch && area is null)
            {
                continue;
            }

            var name = state.Text("friendly_name") is { Length: > 0 } n ? n : reg?.Name is { Length: > 0 } rn ? rn : HaState.Pretty(state.EntityId);
            var areaKey = grouped ? area ?? HomeSettings.OtherArea : "";
            if (grouped && settings.HiddenAreas.Contains(areaKey))
            {
                continue;
            }

            var label = !grouped ? AllName : area is null ? OtherName : areaName[area];
            if (!items.TryGetValue(c.Tab, out var list))
            {
                list = items[c.Tab] = [];
            }

            list.Add(new HaItem(state.EntityId, c.Kind, name, grouped ? area : null, label));
        }

        var byTab = new Dictionary<HaTab, IReadOnlyList<HaRoom>>();
        foreach (var tab in Tabs)
        {
            var list = items.GetValueOrDefault(tab) ?? [];
            var rooms = list
                .GroupBy(i => grouped ? i.AreaId ?? HomeSettings.OtherArea : "")
                .Select(g => new HaRoom(g.Key, g.First().AreaName, g.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.EntityId, StringComparer.Ordinal).ToList()))
                .OrderBy(r => r.Id == HomeSettings.OtherArea ? 1 : 0)
                .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            byTab[tab] = rooms;
        }

        return new HaDashboard { ByTab = byTab, Grouped = grouped };
    }

    /// <summary>Every room and device the settings screen may hide: the whole dashboard with nothing hidden.</summary>
    public static HaDashboard BuildAll(IEnumerable<HaState> states, HaRegistry? registry) => Build(states, registry, HomeSettings.Empty);
}
