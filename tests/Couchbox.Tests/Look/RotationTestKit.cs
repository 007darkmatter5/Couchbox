using System.Net;
using System.Text;
using Couchbox.Launcher.Look;
using Xunit;

namespace Couchbox.Tests.Look;

/// <summary>A clock a test moves by hand.</summary>
internal sealed class RotationClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>One request a source made: the address and the headers, copied before the request is disposed.</summary>
internal sealed record SeenRequest(string Url, IReadOnlyDictionary<string, string> Headers)
{
    public Uri Uri => new(Url);

    public string Header(string name) => Headers.TryGetValue(name, out var v) ? v : "";
}

/// <summary>The only "network" the tests have: every call goes here and nothing leaves the machine.</summary>
internal sealed class FakeNet : HttpMessageHandler
{
    private readonly object _lock = new();
    private readonly List<SeenRequest> _seen = [];

    public Func<SeenRequest, HttpResponseMessage> Handler { get; set; } = _ => Status(404);

    public IReadOnlyList<SeenRequest> Seen
    {
        get
        {
            lock (_lock)
            {
                return [.. _seen];
            }
        }
    }

    public int Calls => Seen.Count;

    public static HttpResponseMessage Status(int code) => new((HttpStatusCode)code) { Content = new ByteArrayContent([]) };

    public static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Bytes(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    public static HttpResponseMessage Redirect(string to)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(to);
        return response;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = request.Headers.ToDictionary(h => h.Key, h => h.Key == "User-Agent" ? request.Headers.UserAgent.ToString() : string.Join(",", h.Value));
        var seen = new SeenRequest(request.RequestUri!.ToString(), headers);
        lock (_lock)
        {
            _seen.Add(seen);
        }

        return Task.FromResult(Handler(seen));
    }
}

/// <summary>A source that makes its own pictures, for the engine tests (no web calls, no files).</summary>
internal sealed class StubSource(RotationSourceKind kind, string? ping = null) : IRotationSource
{
    private int _counter;

    public bool Online { get; set; } = true;

    public int Finds { get; private set; }

    public int Fetches { get; private set; }

    public List<string> Pings { get; } = [];

    public RotationSourceKind Kind => kind;

    public bool CanGive(RotationSettings s) => s.IsOn(kind) && s.SearchThemes.Count > 0;

    public IReadOnlyList<string> ThemesFor(RotationSettings s) => s.SearchThemes;

    public Task<IReadOnlyList<RotationCandidate>> FindAsync(RotationRequest request, CancellationToken ct)
    {
        Finds++;
        if (!Online)
        {
            return Task.FromResult<IReadOnlyList<RotationCandidate>>([]);
        }

        var n = Interlocked.Increment(ref _counter);
        return Task.FromResult<IReadOnlyList<RotationCandidate>>(
            [new RotationCandidate(kind + "-" + n, kind, request.Theme, "https://example.invalid/x", 3000, 2000, "Photo by Tester " + n + " on " + kind, ping is null ? null : ping + n)]);
    }

    public Task<byte[]?> FetchAsync(RotationCandidate candidate, CancellationToken ct)
    {
        Fetches++;
        return Task.FromResult<byte[]?>(Online ? TestPictures.Jpeg(64, 36, TestPictures.Solid((byte)(_counter * 7), 90, 160)) : null);
    }

    public Task NotifyShownAsync(string pingUrl, CancellationToken ct)
    {
        Pings.Add(pingUrl);
        return Task.CompletedTask;
    }
}

/// <summary>Settings, keys, cache and engine on a temp folder, with a hand-moved clock. Nothing real is touched.</summary>
internal sealed class RotationRig : IDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-rot-");

    public RotationRig()
    {
        Keys = new RotationKeyStore(LookDir);
        Settings = new RotationSettingsStore(LookDir, k => Keys.Has(k));
        Cache = new RotationCache(CacheDir, Clock);
        Http = new RotationHttp(new HttpClient(Net), "0.6.27");
    }

    public string Root => _tmp.FullName;

    public string LookDir => Path.Combine(_tmp.FullName, "look");

    public string CacheDir => Path.Combine(LookDir, "rotation");

    public RotationClock Clock { get; } = new(Start);

    public FakeNet Net { get; } = new();

    public RotationHttp Http { get; }

    public RotationKeyStore Keys { get; }

    public RotationSettingsStore Settings { get; }

    public RotationCache Cache { get; set; }

    public (long Free, long Total)? Room { get; set; } = (50L << 30, 100L << 30);

    public SourceGate Gate(int perHour = 1000) => new(Clock, TimeSpan.Zero, perHour);

    public RotationEngine Engine(params IRotationSource[] sources) =>
        new(Settings, Cache, sources, Clock, () => Room, new Random(7));

    /// <summary>A second cache and engine on the same folders: what a restart looks like.</summary>
    public RotationEngine Restart(params IRotationSource[] sources)
    {
        Cache = new RotationCache(CacheDir, Clock);
        return Engine(sources);
    }

    public void TurnOn(Func<RotationSettings, RotationSettings>? more = null) =>
        Assert.True(Settings.Update(s => (more ?? (x => x))(s with { Enabled = true })));

    public static async Task Ticks(RotationEngine engine, int count)
    {
        for (var i = 0; i < count; i++)
        {
            await engine.TickAsync(CancellationToken.None);
        }
    }

    public void Dispose()
    {
        try
        {
            _tmp.Delete(true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>Small, realistic answers in the shape the real services send.</summary>
internal static class RotationFixtures
{
    public const string NasaSearch = """
        {"collection":{"version":"1.0","items":[
          {"href":"http://images-assets.nasa.gov/image/PIA00001/collection.json","data":[{"nasa_id":"PIA00001","center":"JPL","photographer":"","media_type":"image","title":"A galaxy"}]},
          {"href":"http://images-assets.nasa.gov/image/GSFC_2","data":[{"nasa_id":"GSFC_2","center":"GSFC","photographer":"Jane Doe","media_type":"image","title":"Too big"}]},
          {"href":"http://images-assets.nasa.gov/image/PIA00003/collection.json","data":[{"nasa_id":"PIA00003","center":"JPL","media_type":"image","title":"Portrait"}]},
          {"href":"http://images-assets.nasa.gov/image/PIA00004/collection.json","data":[{"nasa_id":"PIA00004","center":"JPL","media_type":"image","title":"Small"}]},
          {"href":"http://images-assets.nasa.gov/image/PIA00005/collection.json","data":[{"nasa_id":"PIA00005","center":"JPL","media_type":"image","title":"Not a jpeg"}]}
        ]}}
        """;

    public static string NasaMetadata(string id) => id switch
    {
        "PIA00001" => """{"File:FileType":"JPEG","File:FileSize":"4.5 MB","EXIF:ImageWidth":4000,"EXIF:ImageHeight":2500}""",
        "GSFC_2" => """{"File:FileType":"JPEG","File:FileSize":"20 MB","EXIF:ImageWidth":6000,"EXIF:ImageHeight":4000}""",
        "PIA00003" => """{"File:FileType":"JPEG","File:FileSize":"3 MB","EXIF:ImageWidth":2000,"EXIF:ImageHeight":3000}""",
        "PIA00004" => """{"File:FileType":"JPEG","File:FileSize":"1 MB","EXIF:ImageWidth":1280,"EXIF:ImageHeight":720}""",
        _ => """{"File:FileType":"PNG","File:FileSize":"3 MB","EXIF:ImageWidth":4000,"EXIF:ImageHeight":2500}""",
    };

    // GSFC_2 (20 MB original) has no large rendition, so it is still skipped.
    public static string NasaCollection(string id) => id == "GSFC_2"
        ? "[\"http://images-assets.nasa.gov/image/GSFC_2/GSFC_2~orig.jpg\"]"
        : "[\"http://images-assets.nasa.gov/image/" + id + "/" + id + "~orig.jpg\",\"http://images-assets.nasa.gov/image/" + id + "/" + id + "~large.jpg\",\"http://images-assets.nasa.gov/image/" + id + "/metadata.json\"]";

    public const string Wikimedia = """
        {"batchcomplete":"","query":{"pages":{
          "101":{"pageid":101,"title":"File:Mountain.jpg","imageinfo":[{"thumburl":"https://upload.wikimedia.org/wikipedia/commons/thumb/a/ab/Mountain.jpg/2560px-Mountain.jpg","thumbwidth":2560,"thumbheight":1707,"url":"https://upload.wikimedia.org/wikipedia/commons/a/ab/Mountain.jpg","width":6000,"height":4000,"mime":"image/jpeg",
            "extmetadata":{"Artist":{"value":"<a href=\"//commons.wikimedia.org/wiki/User:Argenberg\" title=\"User:Argenberg\">Vyacheslav Argenberg</a> &amp; <b>friends</b>","source":"commons-desc-page"},"LicenseShortName":{"value":"CC BY 4.0"}}}]},
          "102":{"pageid":102,"title":"File:Tall.jpg","imageinfo":[{"thumburl":"https://upload.wikimedia.org/wikipedia/commons/thumb/b/bc/Tall.jpg/1920px-Tall.jpg","width":3000,"height":4000,"mime":"image/jpeg","extmetadata":{}}]},
          "103":{"pageid":103,"title":"File:Small.jpg","imageinfo":[{"thumburl":"https://upload.wikimedia.org/wikipedia/commons/thumb/c/cd/Small.jpg/1500px-Small.jpg","width":1500,"height":1000,"mime":"image/jpeg","extmetadata":{}}]},
          "104":{"pageid":104,"title":"File:Evil.jpg","imageinfo":[{"thumburl":"https://evil.example.com/Evil.jpg","width":6000,"height":4000,"mime":"image/jpeg","extmetadata":{}}]},
          "105":{"pageid":105,"title":"File:Plain.jpg","imageinfo":[{"thumburl":"http://upload.wikimedia.org/wikipedia/commons/thumb/d/de/Plain.jpg/2560px-Plain.jpg","width":6000,"height":4000,"mime":"image/jpeg","extmetadata":{}}]}
        }}}
        """;

    public const string Unsplash = """
        {"total":4,"total_pages":1,"results":[
          {"id":"abc123","width":6000,"height":4000,"urls":{"raw":"https://images.unsplash.com/photo-1?ixid=XYZ","full":"https://images.unsplash.com/photo-1?q=85"},"user":{"name":"Ada Lovelace"},"links":{"download_location":"https://api.unsplash.com/photos/abc123/download?ixid=XYZ"}},
          {"id":"tall1","width":3000,"height":4500,"urls":{"raw":"https://images.unsplash.com/photo-2?ixid=XYZ"},"user":{"name":"Tall Person"},"links":{"download_location":"https://api.unsplash.com/photos/tall1/download"}},
          {"id":"small1","width":1600,"height":1000,"urls":{"raw":"https://images.unsplash.com/photo-3?ixid=XYZ"},"user":{"name":"Small Person"},"links":{"download_location":"https://api.unsplash.com/photos/small1/download"}},
          {"id":"evil1","width":6000,"height":4000,"urls":{"raw":"https://evil.example.com/photo-4?ixid=XYZ"},"user":{"name":"Evil"},"links":{"download_location":"https://evil.example.com/ping"}},
          {"id":"plain1","width":6000,"height":4000,"urls":{"raw":"http://images.unsplash.com/photo-5?ixid=XYZ"},"user":{"name":"Plain"},"links":{}}
        ]}
        """;

    public const string Pexels = """
        {"page":1,"per_page":40,"total_results":4,"photos":[
          {"id":2014422,"width":6000,"height":4000,"photographer":"Joey Farina","src":{"original":"https://images.pexels.com/photos/2014422/pexels-photo-2014422.jpeg","large":"https://images.pexels.com/photos/2014422/x.jpeg"}},
          {"id":2,"width":3000,"height":4500,"photographer":"Tall","src":{"original":"https://images.pexels.com/photos/2/pexels-photo-2.jpeg"}},
          {"id":3,"width":1600,"height":1000,"photographer":"Small","src":{"original":"https://images.pexels.com/photos/3/pexels-photo-3.jpeg"}},
          {"id":4,"width":6000,"height":4000,"photographer":"Evil","src":{"original":"https://evil.example.com/pexels-photo-4.jpeg"}},
          {"id":5,"width":6000,"height":4000,"photographer":"Query","src":{"original":"https://images.pexels.com/photos/5/pexels-photo-5.jpeg?foo=1"}}
        ]}
        """;

    public const string FakeUnsplashKey = "fake-unsplash-key-0000abcd";
    public const string FakePexelsKey = "fake-pexels-key-1111wxyz";
}
