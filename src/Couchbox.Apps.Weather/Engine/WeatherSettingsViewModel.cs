using Couchbox.Launcher.Focus;

namespace Couchbox.Apps.Weather;

public enum SettingsMode
{
    List,
    PlaceMenu,
    Add,
}

/// <summary>Weather's own settings screen (the launcher puts the PIN pad in front of it): saved places, units, default radar zoom.</summary>
public sealed class WeatherSettingsViewModel : INavPage
{
    public const string Title = "Weather settings";
    public const string AddId = "add";
    public const string UnitsId = "units";
    public const string ZoomId = "zoom";

    private readonly WeatherServices _wx;

    public WeatherSettingsViewModel(WeatherServices wx)
    {
        _wx = wx;
        Finder = new PlaceFinder(wx.Geocoding);
        Finder.Changed += () => Changed?.Invoke();
        Finder.Picked += OnPicked;
    }

    public event Action? Changed;

    public PlaceFinder Finder { get; }

    public SettingsMode Mode { get; private set; } = SettingsMode.List;

    public int Index { get; private set; }

    public int MenuIndex { get; private set; }

    public string? Status { get; private set; }

    public WeatherConfig Config => _wx.Config.Load();

    public static string LocationRow(string id) => "loc:" + id;

    /// <summary>The rows, top to bottom.</summary>
    public IReadOnlyList<string> Rows => Config.Locations.Select(l => LocationRow(l.Id)).Concat([AddId, UnitsId, ZoomId]).ToList();

    public string FocusId => Rows[Math.Clamp(Index, 0, Rows.Count - 1)];

    public SavedLocation? SelectedPlace => FocusId.StartsWith("loc:", StringComparison.Ordinal) ? Config.Locations.FirstOrDefault(l => LocationRow(l.Id) == FocusId) : null;

    public IReadOnlyList<(string Id, string Label)> PlaceMenuItems
    {
        get
        {
            var cfg = Config;
            var at = cfg.Locations.ToList().FindIndex(l => l.Id == SelectedPlace?.Id);
            var items = new List<(string, string)>();
            if (SelectedPlace is { } p && p.Id != cfg.Home?.Id)
            {
                items.Add(("default", "Make this my Home place"));
            }

            if (at > 0)
            {
                items.Add(("up", "Move up"));
            }

            if (at >= 0 && at < cfg.Locations.Count - 1)
            {
                items.Add(("down", "Move down"));
            }

            items.Add(("remove", "Remove this place"));
            items.Add(("close", "Close"));
            return items;
        }
    }

    public string UnitsText => Config.Units == UnitSystem.Imperial ? "Units: °F and mph (OK to switch to °C and km/h)" : "Units: °C and km/h (OK to switch to °F and mph)";

    public string ZoomText => $"Radar zoom: {Config.Zoom} (OK to change)";

    public bool HandleText(string key) => Mode == SettingsMode.Add && Finder.HandleText(key);

    public bool Handle(NavCommand command)
    {
        switch (Mode)
        {
            case SettingsMode.Add:
                if (Finder.Handle(command))
                {
                    return true;
                }

                // Back from the first pad screen: back to the list.
                Mode = SettingsMode.List;
                Finder.Reset();
                Changed?.Invoke();
                return true;
            case SettingsMode.PlaceMenu:
                return HandleMenu(command);
            default:
                return HandleList(command);
        }
    }

    private bool HandleList(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Up:
                Index = Math.Max(0, Index - 1);
                break;
            case NavCommand.Down:
                Index = Math.Min(Rows.Count - 1, Index + 1);
                break;
            case NavCommand.Select:
                Activate(FocusId);
                break;
            case NavCommand.Back:
                return false;
            default:
                return true;
        }

        Changed?.Invoke();
        return true;
    }

    public void Activate(string id)
    {
        var at = Rows.ToList().IndexOf(id);
        if (at >= 0)
        {
            Index = at;
        }

        Status = null;
        switch (id)
        {
            case AddId:
                Mode = SettingsMode.Add;
                Finder.Reset();
                break;
            case UnitsId:
                Status = _wx.Config.SetUnits(Config.Units == UnitSystem.Imperial ? UnitSystem.Metric : UnitSystem.Imperial) ? "Units saved." : CouldNotSave;
                break;
            case ZoomId:
                Status = _wx.Config.SetZoom((RadarZoom)(((int)Config.Zoom + 1) % 3)) ? "Radar zoom saved." : CouldNotSave;
                break;
            default:
                if (SelectedPlace is not null)
                {
                    Mode = SettingsMode.PlaceMenu;
                    MenuIndex = 0;
                }

                break;
        }

        Changed?.Invoke();
    }

    public const string CouldNotSave = "Couldn't save that. Try again.";

    private bool HandleMenu(NavCommand command)
    {
        var items = PlaceMenuItems;
        switch (command)
        {
            case NavCommand.Up:
                MenuIndex = Math.Max(0, MenuIndex - 1);
                break;
            case NavCommand.Down:
                MenuIndex = Math.Min(items.Count - 1, MenuIndex + 1);
                break;
            case NavCommand.Select:
                ChooseMenu(items[Math.Clamp(MenuIndex, 0, items.Count - 1)].Id);
                break;
            case NavCommand.Back:
                Mode = SettingsMode.List;
                break;
            default:
                return true;
        }

        Changed?.Invoke();
        return true;
    }

    public void ChooseMenu(string id)
    {
        var place = SelectedPlace;
        Mode = SettingsMode.List;
        if (place is null)
        {
            return;
        }

        switch (id)
        {
            case "default":
                Status = _wx.Config.SetDefault(place.Id) ? $"{place.Label} is now your Home place." : CouldNotSave;
                break;
            case "up":
                Status = _wx.Config.Move(place.Id, -1) ? "Moved up." : CouldNotSave;
                Index = Math.Max(0, Index - 1);
                break;
            case "down":
                Status = _wx.Config.Move(place.Id, 1) ? "Moved down." : CouldNotSave;
                Index = Math.Min(Rows.Count - 1, Index + 1);
                break;
            case "remove":
                Status = _wx.Config.Remove(place.Id) ? $"Removed {place.Label}." : CouldNotSave;
                Index = Math.Clamp(Index, 0, Rows.Count - 1);
                break;
        }

        Changed?.Invoke();
    }

    private void OnPicked(GeoPlace place)
    {
        var (_, text) = _wx.AddPlace(place);
        Status = text;
        Mode = SettingsMode.List;
        Finder.Reset();
        Index = Math.Clamp(Config.Locations.ToList().FindIndex(l => l.Id == place.ToSaved().Id), 0, Rows.Count - 1);
        Changed?.Invoke();
    }
}
