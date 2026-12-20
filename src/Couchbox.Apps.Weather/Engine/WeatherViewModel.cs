using Couchbox.Launcher.Focus;

namespace Couchbox.Apps.Weather;

public enum WxTab
{
    Forecast = 0,
    Hourly = 1,
    Radar = 2,
}

public enum WxZone
{
    /// <summary>The top bar: place, three tabs, settings gear.</summary>
    Top,

    /// <summary>The severe weather banner under the top bar.</summary>
    Banner,

    /// <summary>The tab's own content.</summary>
    Body,

    /// <summary>The full text of the alerts, over everything.</summary>
    Alert,
}

/// <summary>The radar bottom bar buttons, left to right.</summary>
public enum RadarControl
{
    PlayPause = 0,
    ZoomOut = 1,
    ZoomIn = 2,
    Center = 3,
    Pan = 4,
}

/// <summary>
/// The Weather screen: what is focused, what is shown, and every key. All of it is arrows, OK, Back, Home and LB/RB (or the remote's page keys); a keyboard
/// is never needed. Back goes back one level inside the app (alert text, map panning, a tab's content, the top bar) and then leaves to Couchbox Home.
/// </summary>
public sealed class WeatherViewModel : INavPage, IClosablePage, IDisposable
{
    public const int TopCount = 5;
    public const int TopPill = 0;
    public const int TopGear = 4;

    public const int PanFraction = 4;

    private readonly WeatherServices _wx;
    private readonly TimeProvider _time;
    private CancellationTokenSource _load = new();
    private int _generation;

    public WeatherViewModel(WeatherServices wx, TimeProvider? time = null)
    {
        _wx = wx;
        _time = time ?? TimeProvider.System;
        Finder = new PlaceFinder(wx.Geocoding);
        Finder.Changed += () => Changed?.Invoke();
        Finder.Picked += OnPicked;
        Reload();
    }

    public event Action? Changed;

    /// <summary>Open the in-app Settings (the launcher asks for the PIN first).</summary>
    public event Action? SettingsRequested;

    public PlaceFinder Finder { get; }

    public WeatherConfig Config { get; private set; } = WeatherConfig.Empty;

    public SavedLocation? Place { get; private set; }

    public WxTab Tab { get; private set; } = WxTab.Forecast;

    public WxZone Zone { get; private set; } = WxZone.Top;

    public int TopIndex { get; private set; } = 1;

    public ForecastResult? Result { get; private set; }

    public IReadOnlyList<WeatherAlert> Alerts { get; private set; } = [];

    public bool Loading { get; private set; }

    public UnitSystem Units => Config.Units;

    public Forecast? Forecast => Result?.Forecast;

    public string? Notice { get; private set; }

    /// <summary>First launch (or every place removed): the "Add your first location" card.</summary>
    public bool NeedsPlace => Config.Locations.Count == 0;

    // Hourly / 7-day focus.
    public int HourIndex { get; private set; }

    public int DayIndex { get; private set; } = -1;

    // Alert text scroll request (the page scrolls the modal).
    public int AlertScroll { get; private set; }

    public int AlertScrollTick { get; private set; }

    // Radar.
    public RadarFrames Frames { get; private set; } = RadarFrames.Empty;

    public string? RadarMessage { get; private set; }

    public int FrameIndex { get; private set; }

    public bool Playing { get; private set; } = true;

    public int RadarZoomLevel { get; private set; } = 8;

    public double CenterLat { get; private set; }

    public double CenterLon { get; private set; }

    public RadarControl RadarFocus { get; private set; } = RadarControl.PlayPause;

    public bool Panning { get; private set; }

    public bool RadarLoading { get; private set; }

    /// <summary>The newest frame holds for a moment longer so the loop reads as a loop.</summary>
    private int _hold;

    public DateTimeOffset Now => _time.GetUtcNow();

    /// <summary>The settings may have changed (the web page, the Settings screen): read them again and keep the place if it is still saved.</summary>
    public void Reload()
    {
        Config = _wx.Config.Load();
        var keep = Place is { } p ? Config.Locations.FirstOrDefault(l => l.Id == p.Id) : null;
        var place = keep ?? Config.Home;
        var changed = place?.Id != Place?.Id;
        Place = place;
        if (Config.Locations.Count == 0)
        {
            Zone = WxZone.Top;
            Result = null;
            Alerts = [];
            Finder.Reset();
        }

        if (changed)
        {
            ResetForPlace();
            _ = LoadAsync(force: false);
        }

        Changed?.Invoke();
    }

    private void ResetForPlace()
    {
        Result = null;
        Alerts = [];
        HourIndex = 0;
        DayIndex = -1;
        if (Place is { } p)
        {
            CenterLat = p.Lat;
            CenterLon = p.Lon;
            RadarZoomLevel = MapMath.ZoomFor(Config.Zoom);
        }

        Panning = false;
    }

    public async Task LoadAsync(bool force)
    {
        if (Place is not { } place)
        {
            return;
        }

        var generation = Interlocked.Increment(ref _generation);
        _load.Cancel();
        _load = new CancellationTokenSource();
        var ct = _load.Token;
        Loading = Result is null || force;
        Changed?.Invoke();
        try
        {
            var forecast = _wx.Forecasts.GetAsync(place, force, ct);
            var alerts = _wx.Alerts.GetAsync(place, force, ct);
            var f = await forecast;
            var a = await alerts;
            if (generation != _generation)
            {
                return;
            }

            Result = f;
            Alerts = a.Alerts;
            if (Zone == WxZone.Banner && Alerts.Count == 0)
            {
                Zone = WxZone.Top;
            }

            if (Zone == WxZone.Alert && Alerts.Count == 0)
            {
                Zone = WxZone.Top;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (generation == _generation)
            {
                Loading = false;
                Changed?.Invoke();
            }
        }
    }

    public async Task LoadRadarAsync(bool force)
    {
        RadarLoading = Frames.Frames.Count == 0;
        Changed?.Invoke();
        var result = await _wx.Radar.GetAsync(force);
        RadarLoading = false;
        RadarMessage = result.Message;
        var had = Frames.Frames.Count;
        Frames = result.Radar;
        if (Frames.Frames.Count > 0 && (had == 0 || FrameIndex >= Frames.Frames.Count))
        {
            FrameIndex = Frames.Frames.Count(f => !f.Nowcast) - 1;
        }

        Changed?.Invoke();
    }

    /// <summary>Called about every 700 ms by the page's timer: steps the radar loop, and refreshes data now and then.</summary>
    public void Tick()
    {
        if (Tab == WxTab.Radar && Playing && Frames.Frames.Count > 1 && !NeedsPlace && Zone != WxZone.Alert)
        {
            if (_hold > 0)
            {
                _hold--;
                return;
            }

            FrameIndex = (FrameIndex + 1) % Frames.Frames.Count;
            if (FrameIndex == Frames.Frames.Count - 1)
            {
                _hold = 2;
            }

            Changed?.Invoke();
        }
    }

    /// <summary>Refreshes what is stale (the services decide: forecast after 10 minutes, alerts after 5, radar after 2).</summary>
    public void Housekeeping()
    {
        if (NeedsPlace)
        {
            return;
        }

        _ = LoadAsync(force: false);
        if (Tab == WxTab.Radar)
        {
            _ = LoadRadarAsync(force: false);
        }
    }

    // ----- what the screens need to draw -----

    public string PlaceLabel => Place?.Label ?? "No place yet";

    public bool CanSwitchPlace => Config.Locations.Count > 1;

    public bool IsHome => Place is { } p && p.Id == Config.Home?.Id;

    public WeatherAlert? TopAlert => Alerts.Count > 0 ? Alerts[0] : null;

    public bool BannerShown => !NeedsPlace && Alerts.Count > 0;

    public string ZoneLabel => WeatherFormat.ZoneLabel(Forecast?.TimeZone, Forecast?.UtcOffsetSeconds ?? 0);

    public int UtcOffset => Forecast?.UtcOffsetSeconds ?? 0;

    public string CurrentFrameText => Frames.Frames.Count == 0 ? "" : WeatherFormat.FrameTime(Frames.Frames[Math.Min(FrameIndex, Frames.Frames.Count - 1)].Time, UtcOffset, Forecast?.TimeZone);

    public string CurrentFrameAge => Frames.Frames.Count == 0 ? "" : WeatherFormat.FrameAge(Frames, Math.Min(FrameIndex, Frames.Frames.Count - 1), Now);

    /// <summary>The next few blocks of today ("Rest of Today"): now, then every three hours until midnight. Late in the evening it runs on into tomorrow so the strip is never nearly empty.</summary>
    public IReadOnlyList<HourlyPoint> RestOfToday
    {
        get
        {
            if (Forecast is not { } f || f.Hourly.Count == 0)
            {
                return [];
            }

            var first = f.Hourly[0];
            var steps = f.Hourly.Where((h, i) => i % 3 == 0).ToList();
            var today = steps.Where(h => h.Time.Date == first.Time.Date).ToList();
            return today.Count >= 4 ? today.Take(5).ToList() : steps.Take(5).ToList();
        }
    }

    public string RestTitle => RestOfToday.Any(h => h.Time.Date != RestOfToday[0].Time.Date) ? "Coming Up" : "Rest of Today";

    public string StatusLine =>
        NeedsPlace ? ""
        : Result is { Message: { } m } ? m
        : Loading && Forecast is null ? "Loading the weather…"
        : "";

    public bool HasAnyFocusableTab => !NeedsPlace;

    // ----- keys -----

    public bool Handle(NavCommand command)
    {
        if (NeedsPlace)
        {
            // First launch: the finder owns every key; Back from its first screen leaves Weather.
            return Finder.Handle(command);
        }

        Notice = null;
        var used = HandleKey(command);
        Changed?.Invoke();
        return used;
    }

    public bool HandleText(string key) => NeedsPlace && Finder.HandleText(key);

    private bool HandleKey(NavCommand command)
    {
        if (Zone == WxZone.Alert)
        {
            switch (command)
            {
                case NavCommand.Up:
                    AlertScroll = -1;
                    AlertScrollTick++;
                    return true;
                case NavCommand.Down:
                    AlertScroll = 1;
                    AlertScrollTick++;
                    return true;
                case NavCommand.Back:
                case NavCommand.Select:
                    Zone = WxZone.Banner;
                    return true;
                default:
                    return true;
            }
        }

        if (command is NavCommand.PagePrevious or NavCommand.PageNext)
        {
            if (Tab == WxTab.Radar && Panning)
            {
                Zoom(command == NavCommand.PageNext ? 1 : -1);
            }
            else
            {
                SwitchPlace(command == NavCommand.PageNext ? 1 : -1);
            }

            return true;
        }

        return Zone switch
        {
            WxZone.Top => HandleTop(command),
            WxZone.Banner => HandleBanner(command),
            _ => Tab switch
            {
                WxTab.Forecast => HandleForecast(command),
                WxTab.Hourly => HandleHourly(command),
                _ => HandleRadar(command),
            },
        };
    }

    private bool HandleTop(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Left:
                TopIndex = Math.Max(0, TopIndex - 1);
                return true;
            case NavCommand.Right:
                TopIndex = Math.Min(TopCount - 1, TopIndex + 1);
                return true;
            case NavCommand.Down:
                if (TopIndex is >= 1 and <= 3)
                {
                    ChooseTab((WxTab)(TopIndex - 1));
                }

                EnterBelowTop();
                return true;
            case NavCommand.Select:
                PressTop();
                return true;
            case NavCommand.Back:
                return false;
            default:
                return true;
        }
    }

    private void EnterBelowTop()
    {
        if (BannerShown)
        {
            Zone = WxZone.Banner;
        }
        else
        {
            EnterBody();
        }
    }

    private void EnterBody()
    {
        Zone = WxZone.Body;
        RadarFocus = RadarControl.PlayPause;
        Panning = false;
        if (Tab == WxTab.Hourly)
        {
            DayIndex = -1;
        }
    }

    private void PressTop()
    {
        switch (TopIndex)
        {
            case TopPill:
                if (CanSwitchPlace)
                {
                    SwitchPlace(1);
                }
                else
                {
                    _ = LoadAsync(force: true);
                }

                break;
            case TopGear:
                SettingsRequested?.Invoke();
                break;
            default:
                ChooseTab((WxTab)(TopIndex - 1));
                break;
        }
    }

    public void ChooseTab(WxTab tab)
    {
        if (Tab == tab)
        {
            return;
        }

        Tab = tab;
        TopIndex = (int)tab + 1;
        Panning = false;
        if (tab == WxTab.Radar)
        {
            _ = LoadRadarAsync(force: false);
        }
    }

    private bool HandleBanner(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Up:
            case NavCommand.Back:
                Zone = WxZone.Top;
                return true;
            case NavCommand.Down:
                EnterBody();
                return true;
            case NavCommand.Select:
                Zone = WxZone.Alert;
                AlertScroll = 0;
                AlertScrollTick++;
                return true;
            default:
                return true;
        }
    }

    private void LeaveBodyUp() => Zone = BannerShown ? WxZone.Banner : WxZone.Top;

    private bool HandleForecast(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Up:
                LeaveBodyUp();
                return true;
            case NavCommand.Back:
                Zone = WxZone.Top;
                return true;
            case NavCommand.Select:
                _ = LoadAsync(force: true);
                Notice = "Refreshing…";
                return true;
            default:
                return true;
        }
    }

    private bool HandleHourly(NavCommand command)
    {
        var hours = Forecast?.Hourly.Count ?? 0;
        var days = Forecast?.Daily.Count ?? 0;
        switch (command)
        {
            case NavCommand.Left:
                if (DayIndex < 0)
                {
                    HourIndex = Math.Max(0, HourIndex - 1);
                }

                return true;
            case NavCommand.Right:
                if (DayIndex < 0)
                {
                    HourIndex = Math.Min(Math.Max(0, hours - 1), HourIndex + 1);
                }

                return true;
            case NavCommand.Down:
                if (DayIndex < days - 1)
                {
                    DayIndex++;
                }

                return true;
            case NavCommand.Up:
                if (DayIndex >= 0)
                {
                    DayIndex--;
                }
                else
                {
                    LeaveBodyUp();
                }

                return true;
            case NavCommand.Back:
                Zone = WxZone.Top;
                return true;
            default:
                return true;
        }
    }

    private bool HandleRadar(NavCommand command)
    {
        if (Panning)
        {
            switch (command)
            {
                case NavCommand.Left:
                    Pan(-1, 0);
                    return true;
                case NavCommand.Right:
                    Pan(1, 0);
                    return true;
                case NavCommand.Up:
                    Pan(0, -1);
                    return true;
                case NavCommand.Down:
                    Pan(0, 1);
                    return true;
                case NavCommand.Select:
                    TogglePlay();
                    return true;
                case NavCommand.Back:
                    Panning = false;
                    return true;
                default:
                    return true;
            }
        }

        switch (command)
        {
            case NavCommand.Left:
                RadarFocus = (RadarControl)Math.Max(0, (int)RadarFocus - 1);
                return true;
            case NavCommand.Right:
                RadarFocus = (RadarControl)Math.Min((int)RadarControl.Pan, (int)RadarFocus + 1);
                return true;
            case NavCommand.Up:
                LeaveBodyUp();
                return true;
            case NavCommand.Select:
                PressRadar(RadarFocus);
                return true;
            case NavCommand.Back:
                Zone = WxZone.Top;
                return true;
            default:
                return true;
        }
    }

    public void PressRadar(RadarControl control)
    {
        RadarFocus = control;
        switch (control)
        {
            case RadarControl.PlayPause:
                TogglePlay();
                break;
            case RadarControl.ZoomOut:
                Zoom(-1);
                break;
            case RadarControl.ZoomIn:
                Zoom(1);
                break;
            case RadarControl.Center:
                CenterOnPlace();
                break;
            case RadarControl.Pan:
                Panning = true;
                break;
        }

        Changed?.Invoke();
    }

    public void TogglePlay()
    {
        Playing = !Playing;
        _hold = 0;
    }

    public void Zoom(int step)
    {
        RadarZoomLevel = MapMath.Clamp(RadarZoomLevel + step);
    }

    public void CenterOnPlace()
    {
        if (Place is { } p)
        {
            CenterLat = p.Lat;
            CenterLon = p.Lon;
            RadarZoomLevel = MapMath.ZoomFor(Config.Zoom);
        }
    }

    /// <summary>Moves the map by a quarter of the screen width (a sixth of its height) in the direction asked.</summary>
    public void Pan(int dx, int dy)
    {
        var (x, y) = MapMath.ToWorld(CenterLat, CenterLon, RadarZoomLevel);
        x += dx * 1920.0 / PanFraction;
        y += dy * 1080.0 / PanFraction;
        var limit = MapMath.TileSize * Math.Pow(2, RadarZoomLevel);
        y = Math.Clamp(y, 0, limit);
        (CenterLat, CenterLon) = MapMath.FromWorld(x, y, RadarZoomLevel);
        CenterLon = ((CenterLon + 540) % 360) - 180;
    }

    public void SwitchPlace(int step)
    {
        if (Config.Locations.Count < 2 || Place is null)
        {
            return;
        }

        var at = Config.Locations.ToList().FindIndex(l => l.Id == Place.Id);
        var next = Config.Locations[((at + step) % Config.Locations.Count + Config.Locations.Count) % Config.Locations.Count];
        Place = next;
        ResetForPlace();
        _ = LoadAsync(force: false);
        Changed?.Invoke();
    }

    // ----- first launch -----

    private void OnPicked(GeoPlace place)
    {
        var (outcome, text) = _wx.AddPlace(place);
        if (outcome is AddOutcome.Added or AddOutcome.AlreadySaved)
        {
            Finder.Done();
            Reload();
            Zone = WxZone.Top;
            TopIndex = 1;
            Notice = text;
        }
        else
        {
            Finder.Done(text);
        }

        Changed?.Invoke();
    }

    /// <summary>Mouse clicks on the page.</summary>
    public void ClickTop(int index)
    {
        Zone = WxZone.Top;
        TopIndex = index;
        PressTop();
        Changed?.Invoke();
    }

    public void ClickBanner()
    {
        Zone = WxZone.Alert;
        AlertScroll = 0;
        AlertScrollTick++;
        Changed?.Invoke();
    }

    public void ClickBody()
    {
        if (Tab == WxTab.Forecast)
        {
            _ = LoadAsync(force: true);
        }
    }

    /// <summary>Home pressed while the alert text is open or the map is panned: leave all of it behind.</summary>
    public void Close()
    {
        Panning = false;
        if (Zone == WxZone.Alert)
        {
            Zone = WxZone.Banner;
        }
    }

    public void Dispose()
    {
        _load.Cancel();
        _load.Dispose();
    }
}
