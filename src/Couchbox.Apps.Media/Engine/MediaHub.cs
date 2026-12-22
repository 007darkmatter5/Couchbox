using System.Collections.Concurrent;

namespace Couchbox.Apps.Media;

/// <summary>What a tab got: the items, and a small line for every service that is offline or turned the key down. Items from a service that is offline are the last good load, marked Stale.</summary>
public sealed record TabResult<T>(IReadOnlyList<T> Items, IReadOnlyList<string> Badges, bool AllOffline, bool AnyService)
{
    public static TabResult<T> Empty { get; } = new([], [], false, false);
}

public sealed record DiscoverRows(IReadOnlyList<DiscoverItem> Trending, IReadOnlyList<DiscoverItem> Movies, IReadOnlyList<DiscoverItem> Tv, IReadOnlyList<string> Badges, bool Offline);

/// <summary>
/// The one place that asks the services, remembers the answers for a short while, and says what is offline. Nothing here writes to a service except
/// Seerr's request. Calls happen only when a tab asks (nothing polls in the background).
/// </summary>
public sealed class MediaHub
{
    public static readonly TimeSpan CalendarKeep = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan RecentKeep = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan MissingKeep = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan DiscoverKeep = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan QueueKeep = TimeSpan.FromSeconds(2);

    private readonly MediaFiles _files;
    private readonly Func<bool> _installed;
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, object Value)> _fresh = new();
    private readonly ConcurrentDictionary<string, object> _lastGood = new();
    private readonly ConcurrentDictionary<MediaService, ServiceHealth> _health = new();
    private readonly ConcurrentDictionary<string, DiscoverBadge> _requested = new();
    private readonly ConcurrentDictionary<MediaService, DateTimeOffset> _failedAt = new();

    /// <summary>After a service fails to answer it is left alone this long, so a dead server never slows the 3-second refresh.</summary>
    public static readonly TimeSpan Backoff = TimeSpan.FromSeconds(8);

    public MediaHub(MediaFiles files, Func<bool>? installed = null, TimeProvider? time = null, Func<MediaService, HttpMessageHandler?>? handlers = null, string? cacheDir = null)
    {
        _files = files;
        _installed = installed ?? (() => true);
        Time = time ?? TimeProvider.System;
        MediaConnection? Get(MediaService s) => _installed() ? files.Load(s) : null;
        Radarr = new ArrClient(MediaService.Radarr, () => Get(MediaService.Radarr), handlers?.Invoke(MediaService.Radarr));
        Sonarr = new ArrClient(MediaService.Sonarr, () => Get(MediaService.Sonarr), handlers?.Invoke(MediaService.Sonarr));
        Lidarr = new ArrClient(MediaService.Lidarr, () => Get(MediaService.Lidarr), handlers?.Invoke(MediaService.Lidarr));
        Sab = new SabClient(() => Get(MediaService.Sabnzbd), handlers?.Invoke(MediaService.Sabnzbd));
        Qbit = new QbitClient(() => Get(MediaService.Qbittorrent), handlers?.Invoke(MediaService.Qbittorrent));
        Seerr = new SeerrClient(() => Get(MediaService.Seerr), handlers?.Invoke(MediaService.Seerr));
        Posters = new PosterProxy(cacheDir ?? Path.Combine(Path.GetTempPath(), "couchbox-media-posters"), Get, () => files.LoadSeerrOptions(), handlers);
        files.Changed += Reset;
    }

    public TimeProvider Time { get; }

    public MediaFiles Files => _files;

    public ArrClient Radarr { get; }

    public ArrClient Sonarr { get; }

    public ArrClient Lidarr { get; }

    public SabClient Sab { get; }

    public QbitClient Qbit { get; }

    public SeerrClient Seerr { get; }

    public PosterProxy Posters { get; }

    /// <summary>Raised when a connection was saved or forgotten (the screens start over).</summary>
    public event Action? Reconfigured;

    public ArrClient ArrOf(MediaService s) => s switch { MediaService.Radarr => Radarr, MediaService.Sonarr => Sonarr, _ => Lidarr };

    /// <summary>The services that are set up. Empty while Media is not installed.</summary>
    public IReadOnlyList<MediaService> Configured => _installed() ? _files.Configured() : [];

    public IReadOnlyList<MediaTab> Tabs => MediaLogic.VisibleTabs(Configured);

    private void Reset()
    {
        _fresh.Clear();
        _lastGood.Clear();
        _health.Clear();
        _requested.Clear();
        _failedAt.Clear();
        Reconfigured?.Invoke();
    }

    /// <summary>Drops what was remembered so the next ask goes to the services (a person pressed refresh, or a tab was opened again after a while).</summary>
    public void Forget() => _fresh.Clear();

    public ServiceHealth HealthOf(MediaService s) => !Configured.Contains(s) ? ServiceHealth.NotSetUp : _health.GetValueOrDefault(s, ServiceHealth.Ok);

    // ---- one dataset from one service, with the last good load kept ---------------------------------------------------------

    private async Task<(IReadOnlyList<T> Items, ServiceHealth Health)> DatasetAsync<T>(MediaService service, string name, TimeSpan keep, Func<Task<ServiceResult<IReadOnlyList<T>>>> fetch, Func<T, T>? stale = null)
    {
        var key = MediaServices.Id(service) + "/" + name;
        var now = Time.GetUtcNow();
        if (_fresh.TryGetValue(key, out var hit) && now - hit.At < keep)
        {
            return ((IReadOnlyList<T>)hit.Value, ServiceHealth.Ok);
        }

        var resting = _failedAt.TryGetValue(service, out var failed) && now - failed < Backoff;
        var result = resting ? ServiceResult<IReadOnlyList<T>>.Fail(_health.GetValueOrDefault(service, ServiceHealth.CantReach)) : await fetch();
        _health[service] = result.Health;
        if (result is { Ok: true, Value: { } value })
        {
            _failedAt.TryRemove(service, out _);
            _fresh[key] = (now, value);
            _lastGood[key] = value;
            return (value, ServiceHealth.Ok);
        }

        if (!resting)
        {
            _failedAt[service] = now;
        }

        if (_lastGood.TryGetValue(key, out var last))
        {
            var items = (IReadOnlyList<T>)last;
            return (stale is null ? items : items.Select(stale).ToList(), result.Health);
        }

        return ([], result.Health);
    }

    private static TabResult<T> Build<T>(IEnumerable<(MediaService Service, ServiceHealth Health)> parts, IReadOnlyList<T> items)
    {
        var list = parts.ToList();
        var badges = list.Where(p => p.Health is ServiceHealth.CantReach or ServiceHealth.KeyRejected).Select(p => MediaLogic.BadgeFor(p.Service, p.Health)).ToList();
        var allBad = list.Count > 0 && list.All(p => p.Health is ServiceHealth.CantReach or ServiceHealth.KeyRejected);
        return new TabResult<T>(items, badges, allBad && items.Count == 0, list.Count > 0);
    }

    private IReadOnlyList<MediaService> ConfiguredArrs => Configured.Where(MediaServices.IsArr).ToList();

    private async Task<TabResult<MediaItem>> ArrListAsync(string name, TimeSpan keep, Func<ArrClient, Task<ServiceResult<IReadOnlyList<MediaItem>>>> fetch)
    {
        var arrs = ConfiguredArrs;
        var parts = await Task.WhenAll(arrs.Select(async s =>
        {
            var (items, health) = await DatasetAsync(s, name, keep, () => fetch(ArrOf(s)), i => i with { Stale = true });
            return (Service: s, Items: items, Health: health);
        }));
        return Build(parts.Select(p => (p.Service, p.Health)), parts.SelectMany(p => p.Items).ToList());
    }

    public Task<TabResult<MediaItem>> CalendarAsync(CancellationToken ct = default)
    {
        var start = Time.GetUtcNow().AddDays(-1);
        var end = start.AddDays(MediaLogic.CalendarDays + 2);
        return ArrListAsync("calendar", CalendarKeep, a => a.CalendarAsync(start, end, ct));
    }

    public async Task<TabResult<MediaItem>> RecentAsync(CancellationToken ct = default)
    {
        var r = await ArrListAsync("recent", RecentKeep, a => a.RecentAsync(ct));
        return r with { Items = r.Items.OrderByDescending(i => i.Date).ToList() };
    }

    public Task<TabResult<MediaItem>> MissingAsync(CancellationToken ct = default) => ArrListAsync("missing", MissingKeep, a => a.MissingAsync(ct));

    /// <summary>The downloads: download clients first, an arr's queue for posters and as the stand-in. The clients are asked every time the screen refreshes (kept for 2 seconds).</summary>
    public async Task<(TabResult<DownloadItem> Result, QueueView View)> DownloadsAsync(CancellationToken ct = default)
    {
        var configured = Configured;
        var sabTask = configured.Contains(MediaService.Sabnzbd) ? ClientQueueAsync(MediaService.Sabnzbd, () => Sab.QueueAsync(ct)) : Task.FromResult<(QueueView?, ServiceHealth)>((null, ServiceHealth.NotSetUp));
        var qbitTask = configured.Contains(MediaService.Qbittorrent) ? ClientQueueAsync(MediaService.Qbittorrent, () => Qbit.QueueAsync(ct)) : Task.FromResult<(QueueView?, ServiceHealth)>((null, ServiceHealth.NotSetUp));
        var arrTask = Task.WhenAll(ConfiguredArrs.Select(async s =>
        {
            var (items, health) = await DatasetAsync(s, "queue", QueueKeep, () => ArrOf(s).QueueAsync(ct), i => i with { Stale = true });
            return (Service: s, Items: items, Health: health);
        }));
        var sab = await sabTask;
        var qbit = await qbitTask;
        var arrs = await arrTask;
        var view = MediaLogic.MergeQueues(sab.Item1, qbit.Item1, arrs.SelectMany(a => a.Items).ToList());
        var parts = new List<(MediaService, ServiceHealth)>();
        if (configured.Contains(MediaService.Sabnzbd))
        {
            parts.Add((MediaService.Sabnzbd, sab.Item2));
        }

        if (configured.Contains(MediaService.Qbittorrent))
        {
            parts.Add((MediaService.Qbittorrent, qbit.Item2));
        }

        parts.AddRange(arrs.Select(a => (a.Service, a.Health)));
        return (Build(parts, view.Items), view);
    }

    private async Task<(QueueView?, ServiceHealth)> ClientQueueAsync(MediaService service, Func<Task<ServiceResult<QueueView>>> fetch)
    {
        var key = MediaServices.Id(service) + "/queue";
        var now = Time.GetUtcNow();
        if (_fresh.TryGetValue(key, out var hit) && now - hit.At < QueueKeep)
        {
            return ((QueueView)hit.Value, ServiceHealth.Ok);
        }

        if (_failedAt.TryGetValue(service, out var failed) && now - failed < Backoff)
        {
            return (null, _health.GetValueOrDefault(service, ServiceHealth.CantReach));
        }

        var result = await fetch();
        _health[service] = result.Health;
        if (result is { Ok: true, Value: { } view })
        {
            _failedAt.TryRemove(service, out _);
            _fresh[key] = (now, view);
            return (view, ServiceHealth.Ok);
        }

        _failedAt[service] = now;

        // A client that does not answer is left out (its arr's queue stands in); its last list is not shown as if it were live.
        return (null, result.Health);
    }

    // ---- Discover ------------------------------------------------------------------------------------------------------------

    private DiscoverItem Overlay(DiscoverItem i) => _requested.TryGetValue(i.Key, out var badge) && i.Badge == DiscoverBadge.None ? i with { Badge = badge } : i;

    private async Task<(IReadOnlyList<DiscoverItem>, ServiceHealth)> DiscoverSetAsync(string name, Func<Task<ServiceResult<IReadOnlyList<DiscoverItem>>>> fetch)
    {
        var (items, health) = await DatasetAsync(MediaService.Seerr, name, DiscoverKeep, fetch);
        return (items.Select(Overlay).ToList(), health);
    }

    public async Task<DiscoverRows> DiscoverAsync(CancellationToken ct = default)
    {
        if (!Configured.Contains(MediaService.Seerr))
        {
            return new DiscoverRows([], [], [], [], false);
        }

        var t = DiscoverSetAsync("trending", () => Seerr.TrendingAsync(ct));
        var m = DiscoverSetAsync("movies", () => Seerr.PopularMoviesAsync(ct));
        var v = DiscoverSetAsync("tv", () => Seerr.PopularTvAsync(ct));
        var trending = await t;
        var movies = await m;
        var tv = await v;
        var health = new[] { trending.Item2, movies.Item2, tv.Item2 }.Where(h => h != ServiceHealth.Ok).Select(h => (ServiceHealth?)h).FirstOrDefault() ?? ServiceHealth.Ok;
        var empty = trending.Item1.Count + movies.Item1.Count + tv.Item1.Count == 0;
        var badges = health == ServiceHealth.Ok ? [] : new List<string> { MediaLogic.BadgeFor(MediaService.Seerr, health) };
        return new DiscoverRows(trending.Item1, movies.Item1, tv.Item1, badges, empty && health != ServiceHealth.Ok);
    }

    public async Task<(IReadOnlyList<DiscoverItem> Items, ServiceHealth Health)> SearchAsync(string query, CancellationToken ct = default)
    {
        var result = await Seerr.SearchAsync(query, ct);
        _health[MediaService.Seerr] = result.Health;
        return result.Ok && result.Value is { } v ? (v.Select(Overlay).ToList(), ServiceHealth.Ok) : ([], result.Health);
    }

    public async Task<ServiceResult<DiscoverDetail>> DetailAsync(DiscoverItem item, CancellationToken ct = default)
    {
        var result = await Seerr.DetailAsync(item.TmdbId, item.IsTv, ct);
        _health[MediaService.Seerr] = result.Health;
        return result.Ok && result.Value is { } d ? new ServiceResult<DiscoverDetail>(ServiceHealth.Ok, d with { Item = Overlay(d.Item) }) : result;
    }

    public SeerrOptions SeerrOptions => _files.LoadSeerrOptions();

    /// <summary>True when the TV may offer a Request button (Seerr is set up and "Allow requests from the TV" is on).</summary>
    public bool CanRequest => Configured.Contains(MediaService.Seerr) && SeerrOptions.AllowRequests;

    /// <summary>Sends a request to Seerr. Nothing is sent when requests from the TV are off.</summary>
    public async Task<RequestResult> RequestAsync(DiscoverItem item, IReadOnlyList<int>? seasons, CancellationToken ct = default)
    {
        if (!CanRequest)
        {
            return new RequestResult(RequestOutcome.Off, "Requests from the TV are turned off.");
        }

        var result = await Seerr.RequestAsync(item.TmdbId, item.IsTv, seasons, ct);
        if (result.Outcome == RequestOutcome.Sent)
        {
            _requested[item.Key] = DiscoverBadge.Requested;
            foreach (var k in _fresh.Keys.Where(k => k.StartsWith("seerr/", StringComparison.Ordinal)))
            {
                _fresh.TryRemove(k, out _);
            }
        }
        else if (result.Outcome is RequestOutcome.CantReach or RequestOutcome.KeyRejected)
        {
            _health[MediaService.Seerr] = result.Outcome == RequestOutcome.KeyRejected ? ServiceHealth.KeyRejected : ServiceHealth.CantReach;
        }

        return result;
    }

    // ---- connection checks -------------------------------------------------------------------------------------------------------

    /// <summary>Test connection with what was typed (or the saved key when a box was left empty). The result is in plain words.</summary>
    public async Task<(bool Ok, string Message)> TestAsync(MediaConnection typed, CancellationToken ct = default)
    {
        var s = typed.Service;
        var result = s switch
        {
            MediaService.Sabnzbd => await Sab.StatusAsync(ct, typed),
            MediaService.Qbittorrent => await Qbit.StatusAsync(ct, typed),
            MediaService.Seerr => await Seerr.StatusAsync(ct, typed),
            _ => await ArrOf(s).StatusAsync(ct, typed),
        };
        if (s == MediaService.Qbittorrent && result.Health == ServiceHealth.KeyRejected && string.IsNullOrEmpty(typed.Key) && string.IsNullOrEmpty(typed.User) && string.IsNullOrEmpty(typed.Password))
        {
            return (false, MediaMessages.QbitNeedsLogin);
        }

        return (result.Ok, MediaMessages.Test(s, result.Health, result.Version, !string.IsNullOrEmpty(typed.Key)));
    }

    /// <summary>Asks every configured service who it is (the Media settings screen).</summary>
    public async Task<IReadOnlyDictionary<MediaService, ServiceHealth>> ProbeAsync(CancellationToken ct = default)
    {
        var list = Configured;
        var results = await Task.WhenAll(list.Select(async s =>
        {
            var c = _files.Load(s);
            if (c is null)
            {
                return (s, ServiceHealth.NotSetUp);
            }

            var r = s switch
            {
                MediaService.Sabnzbd => await Sab.StatusAsync(ct, c),
                MediaService.Qbittorrent => await Qbit.StatusAsync(ct, c),
                MediaService.Seerr => await Seerr.StatusAsync(ct, c),
                _ => await ArrOf(s).StatusAsync(ct, c),
            };
            var health = r.Health == ServiceHealth.Redirected ? ServiceHealth.CantReach : r.Health;
            _health[s] = health;
            return (s, health);
        }));
        return results.ToDictionary(r => r.Item1, r => r.Item2);
    }
}

/// <summary>The sentences the web page and the TV settings say. Plain words, never a key or an address.</summary>
public static class MediaMessages
{
    public const string QbitNeedsLogin = "qBittorrent needs a login. Type the user name and password you use for the qBittorrent web page.";

    public const string Redirected = "That address redirected. If it uses HTTPS, start the address with https://";

    public static string Test(MediaService s, ServiceHealth health, string? version, bool apiKey = false)
    {
        var name = MediaServices.Name(s);
        return health switch
        {
            ServiceHealth.Ok => "Connected to " + name + (string.IsNullOrWhiteSpace(version) ? "." : " " + version.TrimStart('v', 'V') + "."),
            ServiceHealth.KeyRejected => s == MediaService.Qbittorrent && !apiKey ? "The username or password was not accepted." : "The API key was not accepted.",
            ServiceHealth.Redirected => Redirected,
            _ => "Can't reach that address.",
        };
    }

    public static string StatusLine(MediaService s, bool saved, ServiceHealth health, bool apiKey = false) => !saved
        ? "Not set up"
        : health switch
        {
            ServiceHealth.Ok => "Connected",
            ServiceHealth.KeyRejected => s == MediaService.Qbittorrent && !apiKey ? "Login not accepted" : "Key not accepted",
            ServiceHealth.CantReach => "Can't reach",
            _ => "Not set up",
        };
}
