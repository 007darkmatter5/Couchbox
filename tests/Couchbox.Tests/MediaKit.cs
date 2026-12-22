using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Couchbox.Apps.Media;
using Xunit;

namespace Couchbox.Tests;

/// <summary>A clock the tests move by hand, in a fixed-offset "Central" zone; timers are recorded, never run by themselves.</summary>
internal sealed class MediaClock : TimeProvider
{
    public static readonly TimeZoneInfo Central = TimeZoneInfo.CreateCustomTimeZone("CT", TimeSpan.FromHours(-6), "CT", "CT");

    // Monday, Dec 21, 2026, 3:30 PM Central.
    public DateTimeOffset Now { get; set; } = new(2026, 12, 21, 21, 30, 0, TimeSpan.Zero);

    public List<MediaTimer> Timers { get; } = [];

    public override DateTimeOffset GetUtcNow() => Now;

    public override TimeZoneInfo LocalTimeZone => Central;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var t = new MediaTimer(callback, state, period);
        Timers.Add(t);
        return t;
    }

    public IEnumerable<MediaTimer> Live => Timers.Where(t => !t.Disposed);
}

internal sealed class MediaTimer(TimerCallback callback, object? state, TimeSpan period) : ITimer
{
    public TimeSpan Period { get; } = period;

    public bool Disposed { get; private set; }

    public void Fire() => callback(state);

    public bool Change(TimeSpan dueTime, TimeSpan period) => true;

    public void Dispose() => Disposed = true;

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

/// <summary>Six pretend services for tests: answers with realistic JSON, keeps a log of every call (method, path, never a key), and can be switched off.</summary>
internal sealed class MockSite : IDisposable
{
    public const string Key = "KEYSECRET-";
    public const string QbUser = "mock-user";
    public const string QbPass = "PASSSECRET-qb";

    public static readonly Dictionary<MediaService, string> Urls = new()
    {
        [MediaService.Radarr] = "http://radarr.test:7878",
        [MediaService.Sonarr] = "http://sonarr.test:8989",
        [MediaService.Lidarr] = "http://lidarr.test:8686",
        [MediaService.Sabnzbd] = "http://sab.test:8080",
        [MediaService.Qbittorrent] = "http://qb.test:8081",
        [MediaService.Seerr] = "http://seerr.test:5055",
    };

    private readonly object _gate = new();
    private readonly List<string> _log = [];
    private readonly HashSet<MediaService> _down = [];
    private readonly HashSet<MediaService> _wrongKey = [];
    private int _sessions;
    private string? _sid;

    public MockSite(bool configure = true)
    {
        Dir = Path.Combine(Path.GetTempPath(), "cbx-media-test-" + Guid.NewGuid().ToString("N"));
        Clock = new MediaClock();
        Host = new MediaHost(Dir, () => Installed, Clock, s => new SiteHandler(this, s));
        if (configure)
        {
            foreach (var s in MediaServices.All)
            {
                Configure(s);
            }
        }
    }

    public string Dir { get; }

    public MediaClock Clock { get; }

    public MediaHost Host { get; }

    public MediaHub Hub => Host.Hub;

    public bool Installed { get; set; } = true;

    public string SeerrRequestBody { get; set; } = "";

    public List<string> SeerrPosts { get; } = [];

    public bool ImageHadKey { get; private set; }

    public Func<HttpRequestMessage, HttpResponseMessage?>? SeerrRequestHandler { get; set; }

    public IReadOnlyList<string> Log
    {
        get
        {
            lock (_gate)
            {
                return _log.ToList();
            }
        }
    }

    public void ClearLog()
    {
        lock (_gate)
        {
            _log.Clear();
        }
    }

    public IEnumerable<string> LogFor(MediaService s) => Log.Where(l => l.StartsWith(MediaServices.Id(s) + " ", StringComparison.Ordinal));

    public void Configure(MediaService s)
    {
        var url = Urls[s];
        var connection = s == MediaService.Qbittorrent ? new MediaConnection(s, url, null, QbUser, QbPass) : new MediaConnection(s, url, KeyFor(s));
        Assert.True(Host.Files.Save(connection));
    }

    public static string KeyFor(MediaService s) => Key + MediaServices.Id(s);

    public void Down(MediaService s) => _down.Add(s);

    public void Up(MediaService s) => _down.Remove(s);

    public void WrongKey(MediaService s) => _wrongKey.Add(s);

    public void RightKey(MediaService s) => _wrongKey.Remove(s);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class SiteHandler(MockSite site, MediaService service) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            lock (site._gate)
            {
                site._log.Add(MediaServices.Id(service) + " " + request.Method.Method + " " + uri.AbsolutePath);
            }

            if (site._down.Contains(service))
            {
                throw new HttpRequestException("down");
            }

            return Task.FromResult(site.Answer(service, request));
        }
    }

    // ---- the answers --------------------------------------------------------------------------------------------------------------

    private static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Text(string text, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(text, Encoding.UTF8, "text/plain") };

    public static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static HttpResponseMessage Image() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Png) { Headers = { { "Content-Type", "image/png" } } } };

    private bool KeyOk(MediaService s, HttpRequestMessage r) =>
        !_wrongKey.Contains(s) && r.Headers.TryGetValues("X-Api-Key", out var v) && v.FirstOrDefault() == KeyFor(s);

    private HttpResponseMessage Answer(MediaService s, HttpRequestMessage r)
    {
        var path = r.RequestUri!.AbsolutePath;
        var query = r.RequestUri.Query;
        switch (s)
        {
            case MediaService.Radarr:
            case MediaService.Sonarr:
            case MediaService.Lidarr:
                return ArrAnswer(s, r, path);
            case MediaService.Sabnzbd:
                return SabAnswer(r, path, query);
            case MediaService.Qbittorrent:
                return QbitAnswer(r, path);
            default:
                return SeerrAnswer(r, path, query);
        }
    }

    private HttpResponseMessage ArrAnswer(MediaService s, HttpRequestMessage r, string path)
    {
        if (!KeyOk(s, r))
        {
            return Json("{\"error\":\"Unauthorized\"}", HttpStatusCode.Unauthorized);
        }

        var v = s == MediaService.Lidarr ? "/api/v1" : "/api/v3";
        if (path.Contains("/mediacover/"))
        {
            return Image();
        }

        var tail = path[v.Length..];
        return tail switch
        {
            "/system/status" => Json("{\"appName\":\"" + MediaServices.Name(s) + "\",\"version\":\"" + (s == MediaService.Lidarr ? "2.9.6" : "5.14.0") + ".1\"}"),
            "/calendar" => Json(s switch { MediaService.Radarr => RadarrCalendar, MediaService.Sonarr => SonarrCalendar, _ => LidarrCalendar }),
            "/history" => Json(s switch { MediaService.Radarr => RadarrHistory, MediaService.Sonarr => SonarrHistory, _ => LidarrHistory }),
            "/wanted/missing" => Json(s switch { MediaService.Radarr => RadarrMissing, MediaService.Sonarr => SonarrMissing, _ => LidarrMissing }),
            "/queue" => Json(s switch { MediaService.Radarr => RadarrQueue, MediaService.Sonarr => SonarrQueue, _ => LidarrQueue }),
            _ => Json("{}", HttpStatusCode.NotFound),
        };
    }

    private HttpResponseMessage SabAnswer(HttpRequestMessage r, string path, string query)
    {
        if (path != "/api")
        {
            return Text("nope", HttpStatusCode.NotFound);
        }

        var q = System.Web.HttpUtility.ParseQueryString(query);
        if (q["mode"] == "version")
        {
            return Json("{\"version\":\"4.3.3\"}");
        }

        if (_wrongKey.Contains(MediaService.Sabnzbd) || q["apikey"] != KeyFor(MediaService.Sabnzbd))
        {
            return Json("{\"status\":false,\"error\":\"API Key Incorrect\"}");
        }

        return Json(SabQueue);
    }

    private HttpResponseMessage QbitAnswer(HttpRequestMessage r, string path)
    {
        if (path == "/api/v2/auth/login")
        {
            var body = r.Content!.ReadAsStringAsync().Result;
            var form = System.Web.HttpUtility.ParseQueryString(body);
            if (_wrongKey.Contains(MediaService.Qbittorrent) || form["username"] != QbUser || form["password"] != QbPass)
            {
                return Text("Fails.");
            }

            _sid = "SID-SECRET-" + ++_sessions;
            var ok = Text("Ok.");
            ok.Headers.Add("Set-Cookie", "SID=" + _sid + "; HttpOnly; path=/");
            return ok;
        }

        if (!r.Headers.TryGetValues("Cookie", out var cookie) || cookie.FirstOrDefault() != "SID=" + _sid)
        {
            return Text("Forbidden", HttpStatusCode.Forbidden);
        }

        return path switch
        {
            "/api/v2/app/version" => Text("v4.6.7"),
            "/api/v2/torrents/info" => Json(QbitTorrents),
            "/api/v2/transfer/info" => Json("{\"dl_info_speed\":2621440,\"up_info_speed\":1000}"),
            _ => Text("nope", HttpStatusCode.NotFound),
        };
    }

    public void ExpireQbitSession() => _sid = null;

    private HttpResponseMessage SeerrAnswer(HttpRequestMessage r, string path, string query)
    {
        if (r.Method == HttpMethod.Post && path == "/api/v1/request")
        {
            SeerrRequestBody = r.Content!.ReadAsStringAsync().Result;
            lock (_gate)
            {
                SeerrPosts.Add(SeerrRequestBody);
            }

            if (SeerrRequestHandler?.Invoke(r) is { } custom)
            {
                return custom;
            }

            return Json("{\"id\":1,\"status\":1}", HttpStatusCode.Created);
        }

        if (path.StartsWith("/t/p/", StringComparison.Ordinal))
        {
            ImageHadKey = r.Headers.Contains("X-Api-Key");
            return Image();
        }

        if (path == "/api/v1/status")
        {
            return Json("{\"version\":\"2.5.2\"}");
        }

        if (!KeyOk(MediaService.Seerr, r))
        {
            return Json("{\"message\":\"Unauthorized\"}", HttpStatusCode.Forbidden);
        }

        var q = System.Web.HttpUtility.ParseQueryString(query);
        return path switch
        {
            // Like the real thing: a key alone does not make a session, so "who am I" says no.
            "/api/v1/auth/me" => Json("{\"message\":\"Unauthorized\"}", HttpStatusCode.Unauthorized),
            "/api/v1/request" => Json("{\"pageInfo\":{\"results\":0},\"results\":[]}"),
            "/api/v1/discover/trending" => Json(SeerrTrending),
            "/api/v1/discover/movies" => Json(SeerrMovies),
            "/api/v1/discover/tv" => Json(SeerrTv),
            "/api/v1/search" => Json("{\"results\":[{\"id\":603,\"mediaType\":\"movie\",\"title\":\"The Matrix\",\"releaseDate\":\"1999-03-30\",\"posterPath\":\"/matrix.jpg\",\"adult\":false},{\"id\":999,\"mediaType\":\"person\",\"name\":\"Someone\"},{\"id\":666,\"mediaType\":\"movie\",\"title\":\"Adult Thing\",\"adult\":true}],\"query\":\"" + q["query"] + "\"}"),
            "/api/v1/movie/603" => Json("{\"id\":603,\"title\":\"The Matrix\",\"overview\":\"A hacker learns the truth.\",\"releaseDate\":\"1999-03-30\",\"runtime\":136,\"voteAverage\":8.2,\"posterPath\":\"/matrix.jpg\",\"adult\":false}"),
            "/api/v1/tv/1399" => Json(SeerrShow),
            _ => Json("{\"message\":\"not found\"}", HttpStatusCode.NotFound),
        };
    }

    // ---- sample answers ----------------------------------------------------------------------------------------------------------

    public const string RadarrCalendar = """
        [
          {"id":11,"title":"Today Movie","year":2026,"overview":"Out today.","runtime":105,"digitalRelease":"2026-12-21T00:00:00Z","hasFile":false,"monitored":true,"ratings":{"tmdb":{"value":7.4}}},
          {"id":12,"title":"Midweek Movie","year":2026,"digitalRelease":"2026-12-23T00:00:00Z","hasFile":true,"monitored":true},
          {"id":13,"title":"Next Week Movie","year":2026,"physicalRelease":"2026-12-30T00:00:00Z","inCinemas":"2026-10-01T00:00:00Z","hasFile":false,"monitored":true},
          {"id":14,"title":"Later Movie","year":2027,"inCinemas":"2027-01-10T00:00:00Z","hasFile":false,"monitored":true},
          {"id":15,"title":"Far Away Movie","year":2027,"inCinemas":"2027-02-20T00:00:00Z","hasFile":false,"monitored":true}
        ]
        """;

    public const string SonarrCalendar = """
        [
          {"id":21,"seriesId":2,"seasonNumber":2,"episodeNumber":5,"title":"The Night Shift","airDateUtc":"2026-12-22T02:00:00Z","hasFile":false,"series":{"id":2,"title":"Night Show","year":2024,"overview":"A show."}},
          {"id":22,"seriesId":3,"seasonNumber":1,"episodeNumber":1,"title":"Pilot","airDateUtc":"2026-12-28T01:00:00Z","hasFile":false,"series":{"id":3,"title":"New Show","year":2026}}
        ]
        """;

    public const string LidarrCalendar = """
        [
          {"id":31,"title":"Winter Songs","releaseDate":"2026-12-22T00:00:00Z","artistId":4,"artist":{"id":4,"artistName":"The Mocks"},"statistics":{"trackFileCount":0,"trackCount":10}},
          {"id":32,"title":"Old Tunes","releaseDate":"2027-01-05T00:00:00Z","artistId":5,"artist":{"id":5,"artistName":"Echo"},"statistics":{"trackFileCount":12,"trackCount":12}}
        ]
        """;

    public const string RadarrHistory = """
        {"page":1,"records":[
          {"id":1,"eventType":"downloadFolderImported","date":"2026-12-21T19:30:00Z","movieId":41,"movie":{"id":41,"title":"Fresh Movie","year":2026}},
          {"id":2,"eventType":"grabbed","date":"2026-12-21T20:30:00Z","movieId":42,"movie":{"id":42,"title":"Only Grabbed","year":2026}},
          {"id":3,"eventType":"downloadFolderImported","date":"2026-12-20T10:00:00Z","movieId":43,"movie":{"id":43,"title":"Yesterday Movie","year":2025}},
          {"id":4,"eventType":"downloadFolderImported","date":"2026-12-19T10:00:00Z","movieId":41,"movie":{"id":41,"title":"Fresh Movie","year":2026}}
        ]}
        """;

    public const string SonarrHistory = """
        {"records":[
          {"id":5,"eventType":"downloadFolderImported","date":"2026-12-21T21:00:00Z","seriesId":2,"episodeId":21,"series":{"id":2,"title":"Night Show"},"episode":{"id":21,"seasonNumber":2,"episodeNumber":4,"title":"Dawn"}}
        ]}
        """;

    public const string LidarrHistory = """
        {"records":[
          {"id":6,"eventType":"downloadImported","date":"2026-12-21T12:00:00Z","albumId":31,"artistId":4,"album":{"id":31,"title":"Winter Songs"},"artist":{"id":4,"artistName":"The Mocks"}},
          {"id":7,"eventType":"trackFileImported","date":"2026-12-21T12:00:01Z","albumId":31,"artistId":4,"album":{"id":31,"title":"Winter Songs"},"artist":{"id":4,"artistName":"The Mocks"}}
        ]}
        """;

    public const string RadarrMissing = """
        {"records":[{"id":51,"title":"Lost Movie","year":2020,"monitored":true,"hasFile":false,"inCinemas":"2020-05-01T00:00:00Z"}]}
        """;

    public const string SonarrMissing = """
        {"records":[{"id":52,"seriesId":6,"seasonNumber":1,"episodeNumber":3,"title":"Gone","airDateUtc":"2026-11-01T01:00:00Z","hasFile":false,"series":{"id":6,"title":"Lost Show"}}]}
        """;

    public const string LidarrMissing = """
        {"records":[{"id":53,"title":"Lost Album","releaseDate":"2026-10-01T00:00:00Z","artist":{"id":7,"artistName":"Missing Band"},"statistics":{"trackFileCount":0,"trackCount":9}}]}
        """;

    public const string RadarrQueue = """
        {"records":[
          {"id":61,"title":"Download.Movie.2026.1080p","status":"downloading","trackedDownloadStatus":"ok","trackedDownloadState":"downloading","size":1000,"sizeleft":250,"timeleft":"00:12:30","downloadId":"nzo-AAA","protocol":"usenet","movieId":71,"movie":{"id":71,"title":"Download Movie"}},
          {"id":62,"title":"Torrent.Movie","status":"downloading","trackedDownloadStatus":"ok","trackedDownloadState":"downloading","size":2000,"sizeleft":1000,"timeleft":"01:00:00","downloadId":"ABCDEF0123","protocol":"torrent","movieId":72,"movie":{"id":72,"title":"Torrent Movie"}}
        ]}
        """;

    public const string SonarrQueue = """
        {"records":[
          {"id":63,"title":"Show.S01E02","status":"completed","trackedDownloadStatus":"ok","trackedDownloadState":"importPending","size":500,"sizeleft":0,"downloadId":"gone-1234","protocol":"torrent","seriesId":2,"series":{"id":2,"title":"Night Show"},"episode":{"seasonNumber":1,"episodeNumber":2,"title":"Two"}}
        ]}
        """;

    public const string LidarrQueue = """
        {"records":[
          {"id":64,"title":"Album.Rip","status":"downloading","trackedDownloadStatus":"warning","trackedDownloadState":"downloading","size":100,"sizeleft":90,"downloadId":"nzo-ZZZ","protocol":"usenet","albumId":31,"album":{"id":31,"title":"Winter Songs"},"artist":{"artistName":"The Mocks"}}
        ]}
        """;

    public const string SabQueue = """
        {"queue":{"status":"Downloading","speed":"4.5 M","kbpersec":"4608.0","paused":false,"noofslots_total":2,"slots":[
          {"nzo_id":"nzo-AAA","filename":"Download.Movie.2026.1080p","percentage":"75","mb":"4000.00","mbleft":"1000.00","timeleft":"0:08:12","status":"Downloading","cat":"movies"},
          {"nzo_id":"nzo-BBB","filename":"Other.Thing","percentage":"10","mb":"900","mbleft":"810","timeleft":"1:00:00","status":"Queued","cat":"tv"}
        ]}}
        """;

    public const string QbitTorrents = """
        [
          {"hash":"abcdef0123","name":"Torrent.Movie","progress":0.5,"dlspeed":1048576,"eta":3600,"state":"downloading","size":2000,"amount_left":1000},
          {"hash":"ffff0000","name":"Seeding.Thing","progress":1,"dlspeed":0,"eta":8640000,"state":"uploading","size":10,"amount_left":0},
          {"hash":"eeee1111","name":"Stalled.Thing","progress":0.2,"dlspeed":0,"eta":8640000,"state":"stalledDL","size":10,"amount_left":8},
          {"hash":"dddd2222","name":"Paused.Thing","progress":0.3,"dlspeed":0,"eta":8640000,"state":"pausedDL","size":10,"amount_left":7}
        ]
        """;

    public const string SeerrTrending = """
        {"page":1,"results":[
          {"id":603,"mediaType":"movie","title":"The Matrix","releaseDate":"1999-03-30","posterPath":"/matrix.jpg","voteAverage":8.2,"adult":false,"mediaInfo":{"status":5}},
          {"id":1399,"mediaType":"tv","name":"Game Show","firstAirDate":"2011-04-17","posterPath":"/game.jpg","adult":false,"mediaInfo":{"status":4}},
          {"id":700,"mediaType":"movie","title":"Requested Movie","releaseDate":"2026-01-01","posterPath":"/r.jpg","mediaInfo":{"status":3}},
          {"id":701,"mediaType":"movie","title":"Pending Movie","releaseDate":"2026-01-01","mediaInfo":{"status":2}},
          {"id":666,"mediaType":"movie","title":"Adult Thing","adult":true},
          {"id":999,"mediaType":"person","name":"An Actor"}
        ]}
        """;

    public const string SeerrMovies = """
        {"results":[{"id":800,"title":"Popular One","releaseDate":"2025-05-05","posterPath":"/p1.jpg"},{"id":801,"title":"Popular Two","releaseDate":"2025-06-06"}]}
        """;

    public const string SeerrTv = """
        {"results":[{"id":1399,"name":"Game Show","firstAirDate":"2011-04-17","posterPath":"/game.jpg","mediaInfo":{"status":4}},{"id":900,"name":"Fresh Show","firstAirDate":"2026-02-02"}]}
        """;

    public const string SeerrShow = """
        {"id":1399,"name":"Game Show","overview":"Seven kingdoms.","firstAirDate":"2011-04-17","numberOfSeasons":3,"voteAverage":8.4,"posterPath":"/game.jpg","episodeRunTime":[57],
         "seasons":[{"seasonNumber":0,"episodeCount":3},{"seasonNumber":1,"episodeCount":10},{"seasonNumber":2,"episodeCount":10},{"seasonNumber":3,"episodeCount":10}],
         "mediaInfo":{"status":4,"seasons":[{"seasonNumber":1,"status":5},{"seasonNumber":2,"status":3}]}}
        """;
}
