using Couchbox.Launcher.Focus;

namespace Couchbox.Apps.Media;

public enum MediaZone
{
    Top,
    Body,
}

public enum MediaMode
{
    Browse,
    Detail,
    Picker,
    Keyboard,
}

public enum TileKind
{
    Poster,
    Search,
    Chip,
    Agenda,
    Download,
}

public enum LineStyle
{
    Strip,
    Grid,
    List,
    Chips,
    Button,
}

/// <summary>One thing you can point at: a poster, a calendar row, a download row, a filter chip or the Search button.</summary>
public sealed record MediaTile(string Id, TileKind Kind, string Title, string? Sub, string? PosterUrl, string? Badge, bool Stale, string? Extra = null)
{
    public object? Source { get; init; }

    public double Percent { get; init; }

    public string? Speed { get; init; }

    public string? Eta { get; init; }

    public bool Mark { get; init; }
}

public sealed record MediaLine(string? Heading, LineStyle Style, IReadOnlyList<MediaTile> Tiles);

public sealed record DetailView(string Title, string? Sub, string? Overview, IReadOnlyList<string> Facts, string? PosterUrl, string? Badge, DiscoverItem? Discover, IReadOnlyList<SeasonInfo> Seasons, bool Loading);

public sealed record PickerRow(string Label, string? Badge, bool Checked, bool Selectable, PickerRowKind Kind, int Season = 0);

public enum PickerRowKind
{
    All,
    Season,
    Send,
}

/// <summary>
/// The Media screens on the TV: the tab bar, the lists, the detail card, the season picker and the search keyboard. Remote and controller only.
/// Back goes back one step (keyboard, season picker, detail, search results, the tab bar, then Couchbox Home); Home and Guide always go to Couchbox Home.
/// </summary>
public sealed class MediaViewModel : INavPage, IClosablePage, IDisposable
{
    public const int GridColumns = 6;
    public const int AgendaColumns = 2;
    public static readonly TimeSpan DownloadsRefresh = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan OfflineRetry = TimeSpan.FromSeconds(10);

    public const string NotSetUpTitle = "Connect your media apps";
    public const string AllOfflineText = "Can't reach your media apps right now. Trying again…";
    public const string RequestOffText = "Requests from the TV are turned off.";

    private readonly MediaHub _hub;
    private readonly Func<IReadOnlyList<string>> _webAddresses;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private IReadOnlyList<MediaTab> _tabs;
    private MediaTab? _tab;
    private IReadOnlyList<MediaLine> _lines = [];
    private int _line;
    private int _col;
    private int _top;
    private int _loadVersion;
    private bool _loading;
    private IReadOnlyList<string> _badges = [];
    private bool _allOffline;
    private DiscoverRows? _discover;
    private IReadOnlyList<DiscoverItem>? _searchResults;
    private string? _searchQuery;
    private TabResult<MediaItem>? _calendar;
    private TabResult<MediaItem>? _recent;
    private TabResult<MediaItem>? _missing;
    private (TabResult<DownloadItem> Result, QueueView View)? _downloads;
    private MissingFilter _filter = MissingFilter.All;
    private DetailView? _detail;
    private int _detailFocus;
    private string? _notice;
    private bool _noticeBad;
    private IReadOnlyList<PickerRow> _pickerRows = [];
    private int _pickerIndex;
    private readonly HashSet<int> _picked = [];
    private KeyboardModel? _keyboard;
    private ITimer? _timer;
    private TimeSpan _timerPeriod;
    private bool _closed;

    public MediaViewModel(MediaHub hub, Func<IReadOnlyList<string>>? webAddresses = null, TimeProvider? time = null)
    {
        _hub = hub;
        _webAddresses = webAddresses ?? (() => []);
        _time = time ?? TimeProvider.System;
        _tabs = hub.Tabs;
        _tab = MediaLogic.OpeningTab(hub.Configured);
        _top = Math.Max(0, _tab is { } t ? _tabs.ToList().IndexOf(t) : 0);
        hub.Reconfigured += OnReconfigured;
        Work = _tab is null ? Task.CompletedTask : LoadAsync();
    }

    public MediaMode Mode { get; private set; }

    public MediaZone Zone { get; private set; } = MediaZone.Top;

    public MediaTab? Tab => _tab;

    public IReadOnlyList<MediaTab> Tabs => _tabs;

    public int TopIndex => _top;

    public int GearIndex => _tabs.Count;

    public IReadOnlyList<MediaLine> Lines => _lines;

    public IReadOnlyList<string> Badges => _badges;

    public bool AllOffline => _allOffline;

    public bool Loading => _loading;

    /// <summary>False when there is nothing to look at but the Search button or the filter chips (the screen then says why).</summary>
    public bool HasContent => _lines.Any(l => l.Style is not (LineStyle.Button or LineStyle.Chips));

    public DetailView? Detail => _detail;

    public int DetailFocus => _detailFocus;

    public string? Notice => _notice;

    public bool NoticeBad => _noticeBad;

    public KeyboardModel? Keyboard => _keyboard;

    public IReadOnlyList<PickerRow> PickerRows => _pickerRows;

    public int PickerIndex => _pickerIndex;

    public string? SearchQuery => _searchQuery;

    public MissingFilter Filter => _filter;

    /// <summary>The last load. Tests await it.</summary>
    public Task Work { get; private set; }

    public event Action? Changed;

    /// <summary>The gear was pressed: open Media's settings (the page asks for the PIN).</summary>
    public event Action? SettingsRequested;

    public bool NotSetUp => _hub.Configured.Count == 0;

    public IReadOnlyList<string> WebAddresses => _webAddresses();

    public bool PollingActive => _timer is not null;

    public TimeSpan PollingEvery => _timerPeriod;

    public string TabName(MediaTab tab) => MediaLogic.TabName(tab);

    public string? Summary
    {
        get
        {
            if (_tab != MediaTab.Downloading || _downloads is not { } d)
            {
                return null;
            }

            var count = d.View.Items.Count;
            if (count == 0)
            {
                return null;
            }

            var speed = d.View.SpeedKnown ? MediaLogic.Speed(d.View.TotalBytesPerSecond) : "speed not known";
            return "Downloading at " + speed + " · " + count + (count == 1 ? " download" : " downloads");
        }
    }

    public string EmptyText => _tab switch
    {
        MediaTab.ComingSoon => "Nothing coming up in the next 30 days.",
        MediaTab.Downloading => "Nothing is downloading right now.",
        MediaTab.Recent => "Nothing has been added lately.",
        MediaTab.Missing => "Nothing is missing.",
        _ => _searchQuery is not null ? "Nothing found for that search." : "Nothing to show right now.",
    };

    // ---- loading ------------------------------------------------------------------------------------------------------------

    private void OnReconfigured()
    {
        lock (_gate)
        {
            _tabs = _hub.Tabs;
            _tab = _tab is { } t && _tabs.Contains(t) ? t : MediaLogic.OpeningTab(_hub.Configured);
            _top = Math.Clamp(_top, 0, _tabs.Count);
            _discover = null;
            _calendar = _recent = _missing = null;
            _downloads = null;
            _lines = [];
        }

        if (_tab is not null && !_closed)
        {
            Work = LoadAsync();
        }

        Raise();
    }

    /// <summary>Asks for the current tab's data and then draws it. A newer ask makes an older answer not matter.</summary>
    public Task LoadAsync(bool quiet = false)
    {
        if (_tab is not { } tab)
        {
            return Task.CompletedTask;
        }

        int version;
        lock (_gate)
        {
            version = ++_loadVersion;
            _loading = !quiet && _lines.Count == 0;
        }

        Raise();
        return Work = RunAsync(tab, version);
    }

    private async Task RunAsync(MediaTab tab, int version)
    {
        try
        {
            switch (tab)
            {
                case MediaTab.Discover:
                    var rows = await _hub.DiscoverAsync();
                    Apply(version, () =>
                    {
                        _discover = rows;
                        _badges = rows.Badges;
                        _allOffline = rows.Offline;
                    });
                    break;
                case MediaTab.ComingSoon:
                    var cal = await _hub.CalendarAsync();
                    Apply(version, () => { _calendar = cal; _badges = cal.Badges; _allOffline = cal.AllOffline; });
                    break;
                case MediaTab.Downloading:
                    var dl = await _hub.DownloadsAsync();
                    Apply(version, () => { _downloads = dl; _badges = dl.Result.Badges; _allOffline = dl.Result.AllOffline; });
                    break;
                case MediaTab.Recent:
                    var rec = await _hub.RecentAsync();
                    Apply(version, () => { _recent = rec; _badges = rec.Badges; _allOffline = rec.AllOffline; });
                    break;
                default:
                    var miss = await _hub.MissingAsync();
                    Apply(version, () => { _missing = miss; _badges = miss.Badges; _allOffline = miss.AllOffline; });
                    break;
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException && e is not ReadOnlyViolationException)
        {
            Apply(version, () =>
            {
                _allOffline = true;
                _badges = [];
            });
        }
    }

    private void Apply(int version, Action set)
    {
        lock (_gate)
        {
            if (version != _loadVersion || _closed)
            {
                return;
            }

            set();
            _loading = false;
            _lines = BuildLines();
            ClampFocus();
            UpdatePolling();
        }

        Raise();
    }

    private void UpdatePolling()
    {
        var want = _closed || _tab is null ? TimeSpan.Zero : _tab == MediaTab.Downloading ? DownloadsRefresh : _allOffline ? OfflineRetry : TimeSpan.Zero;
        if (want == _timerPeriod)
        {
            return;
        }

        _timer?.Dispose();
        _timer = null;
        _timerPeriod = want;
        if (want > TimeSpan.Zero)
        {
            _timer = _time.CreateTimer(_ => Tick(), null, want, want);
        }
    }

    /// <summary>One refresh while the Downloading tab is on screen (or a retry while everything is offline). The timer calls it; tests call it too.</summary>
    public void Tick()
    {
        if (_closed || _tab is null || Mode is MediaMode.Keyboard)
        {
            return;
        }

        _ = LoadAsync(quiet: true);
    }

    // ---- what to draw -------------------------------------------------------------------------------------------------------

    private string? Poster(PosterRef? p) => _hub.Posters.Register(p);

    private IReadOnlyList<MediaLine> BuildLines()
    {
        var now = _time.GetUtcNow();
        var zone = _time.LocalTimeZone;
        switch (_tab)
        {
            case MediaTab.Discover:
                return DiscoverLines();
            case MediaTab.ComingSoon when _calendar is { } cal:
            {
                var lines = new List<MediaLine>();
                foreach (var (heading, items) in MediaLogic.GroupCalendar(cal.Items, now, zone))
                {
                    var tiles = items.Select(i => new MediaTile(i.Key, TileKind.Agenda, i.Title, i.Subtitle, Poster(i.Poster), null, i.Stale, i.KindLabel + " · " + MediaLogic.DateText(i, now, zone)) { Source = i, Mark = i.HasFile }).ToList();
                    for (var n = 0; n < tiles.Count; n += AgendaColumns)
                    {
                        lines.Add(new MediaLine(n == 0 ? heading : null, LineStyle.List, tiles.Skip(n).Take(AgendaColumns).ToList()));
                    }
                }

                return lines;
            }

            case MediaTab.Downloading when _downloads is { } d:
                return d.View.Items.Select(i => new MediaLine(null, LineStyle.List, [new MediaTile(i.Key, TileKind.Download, i.Name, i.Subtitle, Poster(i.Poster), i.Status, i.Stale, i.Source == MediaService.Sabnzbd ? "Usenet" : i.Source == MediaService.Qbittorrent ? "Torrent" : null)
                {
                    Source = i,
                    Percent = i.Percent,
                    Speed = i.BytesPerSecond is { } s && i.Status == "Downloading" ? MediaLogic.Speed(s) : null,
                    Eta = MediaLogic.Eta(i.Eta),
                }])).ToList();
            case MediaTab.Recent when _recent is { } rec:
                return GridLines(rec.Items.Select(i => new MediaTile(i.Key, TileKind.Poster, i.Title, i.Subtitle, Poster(i.Poster), null, i.Stale, i.Date is { } w ? MediaLogic.Ago(w, now, zone) : null) { Source = i }), null).ToList();
            case MediaTab.Missing when _missing is { } miss:
            {
                var lines = new List<MediaLine>();
                var chips = MediaLogic.FilterChips(_hub.Configured);
                if (chips.Count > 1)
                {
                    lines.Add(new MediaLine(null, LineStyle.Chips, chips.Select(c => new MediaTile("chip:" + c, TileKind.Chip, MediaLogic.FilterName(c), null, null, c == _filter ? "On" : null, false) { Source = c }).ToList()));
                }

                lines.AddRange(GridLines(MediaLogic.ApplyFilter(miss.Items, _filter).Select(i => new MediaTile(i.Key, TileKind.Poster, i.Title, i.Subtitle, Poster(i.Poster), null, i.Stale, i.KindLabel) { Source = i }), null));
                return lines;
            }

            default:
                return [];
        }
    }

    private static IEnumerable<MediaLine> GridLines(IEnumerable<MediaTile> tiles, string? heading)
    {
        var list = tiles.ToList();
        for (var n = 0; n < list.Count; n += GridColumns)
        {
            yield return new MediaLine(n == 0 ? heading : null, LineStyle.Grid, list.Skip(n).Take(GridColumns).ToList());
        }
    }

    private MediaTile DiscoverTile(DiscoverItem i) => new(i.Key, TileKind.Poster, i.Title, i.Year?.ToString(), Poster(i.PosterPath is null ? null : new PosterRef(MediaService.Seerr, i.PosterPath, true)), MediaLogic.BadgeText(i.Badge) is { Length: > 0 } b ? b : null, false, i.KindLabel) { Source = i };

    private IReadOnlyList<MediaLine> DiscoverLines()
    {
        var lines = new List<MediaLine> { new(null, LineStyle.Button, [new MediaTile("search", TileKind.Search, _searchQuery is null ? "Search" : "Search again", _searchQuery is null ? null : "Showing: " + _searchQuery, null, null, false)]) };
        if (_searchQuery is not null && _searchResults is { } results)
        {
            lines.AddRange(GridLines(results.Select(DiscoverTile), "Results for “" + _searchQuery + "”"));
            return lines;
        }

        if (_discover is { } d)
        {
            void Add(string heading, IReadOnlyList<DiscoverItem> items)
            {
                if (items.Count > 0)
                {
                    lines.Add(new MediaLine(heading, LineStyle.Strip, items.Select(DiscoverTile).ToList()));
                }
            }

            Add("Trending", d.Trending);
            Add("Popular movies", d.Movies);
            Add("Popular TV", d.Tv);
        }

        return lines;
    }

    // ---- focus --------------------------------------------------------------------------------------------------------------

    public int Line => _line;

    public int Column => _col;

    public bool IsFocused(int line, int col) => Mode == MediaMode.Browse && Zone == MediaZone.Body && line == _line && col == _col;

    public MediaTile? Focused => Zone == MediaZone.Body && _line < _lines.Count && _col < _lines[_line].Tiles.Count ? _lines[_line].Tiles[_col] : null;

    private void ClampFocus()
    {
        if (_lines.Count == 0)
        {
            _line = _col = 0;
            if (Zone == MediaZone.Body)
            {
                Zone = MediaZone.Top;
            }

            return;
        }

        _line = Math.Clamp(_line, 0, _lines.Count - 1);
        _col = Math.Clamp(_col, 0, _lines[_line].Tiles.Count - 1);
    }

    private void Raise() => Changed?.Invoke();

    // ---- keys ---------------------------------------------------------------------------------------------------------------

    public bool HandleText(string key)
    {
        if (Mode == MediaMode.Keyboard && _keyboard is { } k)
        {
            var used = k.TypeFromKeyboard(key);
            FinishKeyboard(k);
            Raise();
            return used;
        }

        return false;
    }

    public bool Handle(NavCommand command)
    {
        if (_tab is null)
        {
            if (command == NavCommand.Select)
            {
                SettingsRequested?.Invoke();
                return true;
            }

            return false;
        }

        switch (Mode)
        {
            case MediaMode.Keyboard:
                return HandleKeyboard(command);
            case MediaMode.Picker:
                return HandlePicker(command);
            case MediaMode.Detail:
                return HandleDetail(command);
        }

        return HandleBrowse(command);
    }

    private bool HandleBrowse(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.PagePrevious:
                StepTab(-1);
                return true;
            case NavCommand.PageNext:
                StepTab(1);
                return true;
            case NavCommand.Back:
                if (Zone == MediaZone.Body)
                {
                    if (_searchQuery is not null)
                    {
                        _searchQuery = null;
                        _searchResults = null;
                        _lines = BuildLines();
                        _line = 0;
                        _col = 0;
                    }
                    else
                    {
                        Zone = MediaZone.Top;
                        _top = _tab is { } t ? Math.Max(0, _tabs.ToList().IndexOf(t)) : 0;
                    }

                    Raise();
                    return true;
                }

                return false;
        }

        if (Zone == MediaZone.Top)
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
                    EnterBody();
                    return true;
                case NavCommand.Select:
                    if (_top >= _tabs.Count)
                    {
                        SettingsRequested?.Invoke();
                    }
                    else
                    {
                        EnterBody();
                    }

                    return true;
                default:
                    return command is NavCommand.Up;
            }
        }

        switch (command)
        {
            case NavCommand.Left:
                _col = Math.Max(0, _col - 1);
                Raise();
                return true;
            case NavCommand.Right:
                _col = Math.Min(_lines[_line].Tiles.Count - 1, _col + 1);
                Raise();
                return true;
            case NavCommand.Up:
                if (_line > 0)
                {
                    _line--;
                    _col = Math.Min(_col, _lines[_line].Tiles.Count - 1);
                }
                else
                {
                    Zone = MediaZone.Top;
                    _top = _tab is { } t ? Math.Max(0, _tabs.ToList().IndexOf(t)) : 0;
                }

                Raise();
                return true;
            case NavCommand.Down:
                if (_line < _lines.Count - 1)
                {
                    _line++;
                    _col = Math.Min(_col, _lines[_line].Tiles.Count - 1);
                }

                Raise();
                return true;
            case NavCommand.Select:
                if (Focused is { } tile)
                {
                    Press(tile);
                }

                return true;
        }

        return false;
    }

    private void EnterBody()
    {
        if (_lines.Count == 0)
        {
            return;
        }

        Zone = MediaZone.Body;
        _line = 0;
        _col = 0;
        Raise();
    }

    private void MoveTop(int step)
    {
        _top = Math.Clamp(_top + step, 0, _tabs.Count);
        if (_top < _tabs.Count)
        {
            SetTab(_tabs[_top]);
        }

        Raise();
    }

    private void StepTab(int step)
    {
        if (_tab is not { } current || _tabs.Count == 0)
        {
            return;
        }

        var next = Math.Clamp(_tabs.ToList().IndexOf(current) + step, 0, _tabs.Count - 1);
        _top = next;
        SetTab(_tabs[next]);
        Raise();
    }

    /// <summary>Shows another tab. The older tab's list goes away at once so the new one never flashes the wrong posters.</summary>
    public void SetTab(MediaTab tab)
    {
        if (_tab == tab)
        {
            return;
        }

        lock (_gate)
        {
            _tab = tab;
            _lines = [];
            _badges = [];
            _allOffline = false;
            _line = _col = 0;
            _searchQuery = null;
            _searchResults = null;
            if (tab != MediaTab.Missing)
            {
                _filter = MissingFilter.All;
            }

            UpdatePolling();
        }

        _ = LoadAsync();
    }

    private void Press(MediaTile tile)
    {
        switch (tile.Kind)
        {
            case TileKind.Search:
                _keyboard = new KeyboardModel("Search movies and TV", string.Empty, numeric: false, secret: false, allowReveal: false, maxLength: 60);
                Mode = MediaMode.Keyboard;
                Raise();
                break;
            case TileKind.Chip:
                _filter = (MissingFilter)tile.Source!;
                _lines = BuildLines();
                ClampFocus();
                Raise();
                break;
            default:
                OpenDetail(tile);
                break;
        }
    }

    // ---- search keyboard -------------------------------------------------------------------------------------------------------

    private bool HandleKeyboard(NavCommand command)
    {
        if (_keyboard is not { } k)
        {
            Mode = MediaMode.Browse;
            return true;
        }

        if (command is NavCommand.Home or NavCommand.OpenSettings)
        {
            return false;
        }

        k.Apply(command);
        FinishKeyboard(k);
        Raise();
        return true;
    }

    private void FinishKeyboard(KeyboardModel k)
    {
        if (k.Outcome == KeyboardOutcome.None)
        {
            return;
        }

        _keyboard = null;
        Mode = MediaMode.Browse;
        if (k.Outcome == KeyboardOutcome.Done && k.Text.Trim().Length > 0)
        {
            Work = SearchAsync(k.Text.Trim());
        }
    }

    public async Task SearchAsync(string query)
    {
        int version;
        lock (_gate)
        {
            version = ++_loadVersion;
            _searchQuery = query;
            _searchResults = [];
            _loading = true;
            _lines = BuildLines();
            _line = 0;
            _col = 0;
        }

        Raise();
        var (items, health) = await _hub.SearchAsync(query);
        lock (_gate)
        {
            if (version != _loadVersion || _closed)
            {
                return;
            }

            _searchResults = items;
            _loading = false;
            _badges = health is ServiceHealth.CantReach or ServiceHealth.KeyRejected ? [MediaLogic.BadgeFor(MediaService.Seerr, health)] : [];
            _lines = BuildLines();
            Zone = MediaZone.Body;
            _line = _lines.Count > 1 ? 1 : 0;
            _col = 0;
        }

        Raise();
    }

    // ---- detail -----------------------------------------------------------------------------------------------------------------

    private void OpenDetail(MediaTile tile)
    {
        var now = _time.GetUtcNow();
        var zone = _time.LocalTimeZone;
        _notice = null;
        _detailFocus = 0;
        switch (tile.Source)
        {
            case DiscoverItem d:
                _detail = DiscoverDetailView(d, null, loading: true);
                Mode = MediaMode.Detail;
                Raise();
                Work = LoadDetailAsync(d);
                return;
            case MediaItem m:
                _detail = new DetailView(m.Title, m.Subtitle, m.Overview, MediaFacts(m, now, zone), tile.PosterUrl, null, null, [], false);
                break;
            case DownloadItem dl:
                var facts = new List<string> { dl.Status + " · " + Math.Round(dl.Percent) + "%" };
                if (dl.BytesPerSecond is { } bps && dl.Status == "Downloading")
                {
                    facts.Add(MediaLogic.Speed(bps));
                }

                if (MediaLogic.Eta(dl.Eta) is { Length: > 0 } eta)
                {
                    facts.Add(eta);
                }

                _detail = new DetailView(dl.Name, dl.Subtitle, null, facts, tile.PosterUrl, null, null, [], false);
                break;
            default:
                return;
        }

        Mode = MediaMode.Detail;
        Raise();
    }

    private static IReadOnlyList<string> MediaFacts(MediaItem m, DateTimeOffset now, TimeZoneInfo zone)
    {
        var facts = new List<string> { m.KindLabel };
        if (m.Year is { } y)
        {
            facts.Add(y.ToString());
        }

        if (m.Rating is { } r and > 0)
        {
            facts.Add("Rated " + r.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
        }

        if (m.RuntimeMinutes is { } rt)
        {
            facts.Add(rt >= 60 ? rt / 60 + " h " + rt % 60 + " min" : rt + " min");
        }

        facts.Add(m.HasFile ? "Downloaded" : "Not downloaded yet");
        if (m.Date is not null)
        {
            facts.Add((m.Date > now ? "Comes out " : "Date ") + MediaLogic.DateText(m, now, zone));
        }

        return facts;
    }

    private DetailView DiscoverDetailView(DiscoverItem d, DiscoverDetail? full, bool loading)
    {
        var facts = new List<string> { d.KindLabel };
        if (d.Year is { } y)
        {
            facts.Add(y.ToString());
        }

        if (d.Rating is { } r)
        {
            facts.Add("Rated " + r.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
        }

        if (full?.RuntimeMinutes is { } rt)
        {
            facts.Add(rt >= 60 ? rt / 60 + " h " + rt % 60 + " min" : rt + " min");
        }

        if (d.IsTv && full is { Seasons.Count: > 0 })
        {
            facts.Add(full.Seasons.Count + (full.Seasons.Count == 1 ? " season" : " seasons"));
        }

        // Seerr's detail answer knows best, but a detail that says nothing keeps what the list already showed.
        var item = full?.Item is { } fresh ? (fresh.Badge == DiscoverBadge.None ? fresh with { Badge = d.Badge } : fresh) : d;
        return new DetailView(d.Title, null, string.IsNullOrWhiteSpace(item.Overview) ? d.Overview : item.Overview, facts, Poster(d.PosterPath is null ? null : new PosterRef(MediaService.Seerr, d.PosterPath, true)),
            MediaLogic.BadgeText(item.Badge) is { Length: > 0 } b ? b : null, item, full?.Seasons ?? [], loading);
    }

    private async Task LoadDetailAsync(DiscoverItem d)
    {
        var result = await _hub.DetailAsync(d);
        lock (_gate)
        {
            if (_closed || _detail?.Discover?.Key != d.Key)
            {
                return;
            }

            _detail = result.Ok && result.Value is { } full ? DiscoverDetailView(d, full, false) : _detail with { Loading = false };
        }

        Raise();
    }

    /// <summary>The buttons under the detail card: Request when it makes sense, then Close.</summary>
    public IReadOnlyList<string> DetailButtons
    {
        get
        {
            var list = new List<string>();
            if (CanRequestNow)
            {
                list.Add("Request");
            }

            list.Add("Close");
            return list;
        }
    }

    /// <summary>Request is offered when Seerr is set up, requests from the TV are on, the details have loaded, and the title is not already available or requested (a show that is only partly there can still ask for more).</summary>
    public bool CanRequestNow => _detail is { Discover: { } d, Loading: false } && _hub.CanRequest && (d.Badge == DiscoverBadge.None || d.Badge == DiscoverBadge.PartlyAvailable);

    private bool HandleDetail(NavCommand command)
    {
        var buttons = DetailButtons;
        switch (command)
        {
            case NavCommand.Back:
                CloseDetail();
                return true;
            case NavCommand.Left:
            case NavCommand.Up:
                _detailFocus = Math.Max(0, _detailFocus - 1);
                Raise();
                return true;
            case NavCommand.Right:
            case NavCommand.Down:
                _detailFocus = Math.Min(buttons.Count - 1, _detailFocus + 1);
                Raise();
                return true;
            case NavCommand.Select:
                _detailFocus = Math.Min(_detailFocus, buttons.Count - 1);
                if (buttons[_detailFocus] == "Close")
                {
                    CloseDetail();
                }
                else
                {
                    StartRequest();
                }

                return true;
            case NavCommand.PagePrevious:
            case NavCommand.PageNext:
                return true;
        }

        return false;
    }

    private void CloseDetail()
    {
        _detail = null;
        _notice = null;
        Mode = MediaMode.Browse;
        _lines = BuildLines();
        ClampFocus();
        Raise();
    }

    // ---- requests -------------------------------------------------------------------------------------------------------------------

    private void StartRequest()
    {
        if (_detail?.Discover is not { } d)
        {
            return;
        }

        if (!_hub.CanRequest)
        {
            Say(RequestOffText, true);
            return;
        }

        if (d.IsTv && _hub.SeerrOptions.AskWhichSeasons && _detail.Seasons.Count > 0)
        {
            OpenPicker(_detail.Seasons);
            return;
        }

        Work = SendAsync(d, null);
    }

    private void OpenPicker(IReadOnlyList<SeasonInfo> seasons)
    {
        _picked.Clear();
        var rows = new List<PickerRow> { new("All seasons", null, false, true, PickerRowKind.All) };
        rows.AddRange(seasons.Select(s => new PickerRow("Season " + s.Number + (s.EpisodeCount > 0 ? " · " + s.EpisodeCount + " episodes" : ""), MediaLogic.BadgeText(s.Badge) is { Length: > 0 } b ? b : null, false, s.Badge == DiscoverBadge.None, PickerRowKind.Season, s.Number)));
        rows.Add(new PickerRow("Request the seasons I picked", null, false, true, PickerRowKind.Send));
        _pickerRows = rows;
        _pickerIndex = 0;
        Mode = MediaMode.Picker;
        Raise();
    }

    public bool IsPicked(int season) => _picked.Contains(season);

    private bool HandlePicker(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Back:
                Mode = MediaMode.Detail;
                Raise();
                return true;
            case NavCommand.Up:
                _pickerIndex = Math.Max(0, _pickerIndex - 1);
                Raise();
                return true;
            case NavCommand.Down:
                _pickerIndex = Math.Min(_pickerRows.Count - 1, _pickerIndex + 1);
                Raise();
                return true;
            case NavCommand.Select:
                PressPicker(_pickerRows[_pickerIndex]);
                return true;
            case NavCommand.Left:
            case NavCommand.Right:
            case NavCommand.PagePrevious:
            case NavCommand.PageNext:
                return true;
        }

        return false;
    }

    private void PressPicker(PickerRow row)
    {
        if (_detail?.Discover is not { } d)
        {
            return;
        }

        switch (row.Kind)
        {
            case PickerRowKind.All:
                Mode = MediaMode.Detail;
                Work = SendAsync(d, null);
                break;
            case PickerRowKind.Season:
                if (row.Selectable && !_picked.Remove(row.Season))
                {
                    _picked.Add(row.Season);
                }

                break;
            default:
                if (_picked.Count == 0)
                {
                    Say("Pick at least one season first.", true);
                }
                else
                {
                    Mode = MediaMode.Detail;
                    Work = SendAsync(d, _picked.Order().ToList());
                }

                break;
        }

        Raise();
    }

    private void Say(string text, bool bad)
    {
        _notice = text;
        _noticeBad = bad;
        Raise();
    }

    /// <summary>Sends the request and says what happened in plain words.</summary>
    public async Task SendAsync(DiscoverItem item, IReadOnlyList<int>? seasons)
    {
        Say("Sending your request…", false);
        var result = await _hub.RequestAsync(item, seasons);
        lock (_gate)
        {
            if (result.Outcome == RequestOutcome.Sent && _detail?.Discover?.Key == item.Key)
            {
                _detail = _detail with { Badge = "Requested", Discover = item with { Badge = DiscoverBadge.Requested } };
                _detailFocus = 0;
            }

            _notice = result.Outcome == RequestOutcome.Sent ? "Requested. It will show up when it's available." : result.Message;
            _noticeBad = result.Outcome != RequestOutcome.Sent;
        }

        Raise();
        if (result.Outcome == RequestOutcome.Sent)
        {
            // The lists behind the card ask again, so the poster shows its new badge.
            await LoadAsync(quiet: true);
        }
    }

    // ---- mouse and touch (the same as the remote's OK) ---------------------------------------------------------------------------

    public void FocusAndPress(int line, int col)
    {
        if (Mode != MediaMode.Browse || line < 0 || line >= _lines.Count || col < 0 || col >= _lines[line].Tiles.Count)
        {
            return;
        }

        Zone = MediaZone.Body;
        _line = line;
        _col = col;
        Press(_lines[line].Tiles[col]);
    }

    public void PressDetailButton(int button)
    {
        _detailFocus = button;
        Handle(NavCommand.Select);
    }

    public void PressPickerRow(int row)
    {
        if (Mode == MediaMode.Picker && row >= 0 && row < _pickerRows.Count)
        {
            _pickerIndex = row;
            PressPicker(_pickerRows[row]);
        }
    }

    public void ClickKey(int row, int column)
    {
        if (_keyboard is { } k)
        {
            k.Click(row, column);
            FinishKeyboard(k);
            Raise();
        }
    }

    // ---- ending -----------------------------------------------------------------------------------------------------------------------

    /// <summary>Home was pressed: stop refreshing and close anything open.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
            _timer?.Dispose();
            _timer = null;
            _timerPeriod = TimeSpan.Zero;
            _detail = null;
            _keyboard = null;
            Mode = MediaMode.Browse;
        }
    }

    public void Dispose()
    {
        _hub.Reconfigured -= OnReconfigured;
        Close();
    }
}
