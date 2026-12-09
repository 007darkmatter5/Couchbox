using System.Net;
using System.Text.Json;
using Couchbox.Launcher.Look;
using Xunit;

namespace Couchbox.Tests.Look;

/// <summary>The four web sources parse realistic answers, filter what a TV can't use, and talk only the way they should.</summary>
public sealed class RotationSourceTests : IDisposable
{
    private readonly RotationRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private readonly Random _rng = new(3);

    private RotationRequest Ask(string theme, params string[] avoid) => new(theme, avoid.ToHashSet(), _rng);

    private static RotationSettings On(Func<RotationSettings, RotationSettings>? more = null) =>
        (more ?? (x => x))(new RotationSettings { Enabled = true });

    // ---- NASA ---------------------------------------------------------------------------------

    private NasaSource Nasa() => new(_rig.Http, _rig.Gate(), _rig.Clock);

    private void NasaAnswers()
    {
        _rig.Net.Handler = r =>
        {
            var uri = r.Uri;
            if (uri.Host == "images-api.nasa.gov")
            {
                return FakeNet.Json(RotationFixtures.NasaSearch);
            }

            var id = uri.Segments[^2].TrimEnd('/');
            return uri.Segments[^1] == "metadata.json" ? FakeNet.Json(RotationFixtures.NasaMetadata(id)) : FakeNet.Json(RotationFixtures.NasaCollection(id));
        };
    }

    [Fact]
    public async Task Nasa_uses_the_large_rendition_only_when_the_checks_pass_and_over_https()
    {
        NasaAnswers();
        // Five items, three looked at per search (picked at random): ask until the good one was among them.
        var nasa = Nasa();
        IReadOnlyList<RotationCandidate> found = [];
        for (var i = 0; i < 20 && found.Count == 0; i++)
        {
            found = await nasa.FindAsync(Ask("Space"), default);
        }

        Assert.NotEmpty(found);
        Assert.All(found, c =>
        {
            Assert.Equal("PIA00001", c.Id);
            Assert.Equal("https://images-assets.nasa.gov/image/PIA00001/PIA00001~large.jpg", c.Url);
            Assert.Equal(1920, c.Width);
            Assert.Equal(1200, c.Height);
            Assert.Equal("Photo: NASA/JPL", c.Credit);
        });
    }

    [Fact]
    public async Task Nasa_skips_big_portrait_small_and_non_jpeg_items_and_uses_the_photographer()
    {
        NasaAnswers();
        var nasa = Nasa();
        // Looking again with the good one avoided shows what is left: nothing passes.
        Assert.Empty(await nasa.FindAsync(Ask("Space", "PIA00001"), default));
        Assert.Empty(await nasa.FindAsync(Ask("Space", "PIA00001"), default));
    }

    [Theory]
    [InlineData("""{"File:FileType":"JPEG","File:FileSize":"11 MB","EXIF:ImageWidth":1920,"EXIF:ImageHeight":1080}""", true)]
    [InlineData("""{"File:FileType":"JPEG","File:FileSize":"12 MB","EXIF:ImageWidth":1920,"EXIF:ImageHeight":1080}""", true)]
    [InlineData("""{"File:FileType":"JPEG","File:FileSize":"12.1 MB","EXIF:ImageWidth":4000,"EXIF:ImageHeight":2000}""", true)]
    [InlineData("""{"File:FileType":"JPEG","File:FileSize":"512 kB","EXIF:ImageWidth":1919,"EXIF:ImageHeight":1080}""", false)]
    [InlineData("""{"File:FileType":"JPEG","File:FileSize":"512 kB","EXIF:ImageWidth":3000,"EXIF:ImageHeight":3000}""", false)]
    [InlineData("""{"File:FileType":"JPEG","File:FileSize":"512 kB","EXIF:ImageWidth":2000,"EXIF:ImageHeight":3000}""", false)]
    [InlineData("""{"File:FileType":"TIFF","File:FileSize":"512 kB","EXIF:ImageWidth":4000,"EXIF:ImageHeight":2000}""", false)]
    [InlineData("""{"File:FileType":"JPEG","EXIF:ImageWidth":4000,"EXIF:ImageHeight":2000}""", true)]
    [InlineData("""{"File:FileType":"JPEG","File:FileSize":"5000000","ImageWidth":"4000","ImageHeight":"2000"}""", true)]
    [InlineData("""[1,2]""", false)]
    public void Nasa_metadata_decides_whether_the_original_is_used(string json, bool passes)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(passes, NasaSource.PassesMetadata(doc.RootElement, out _, out _, out _));
    }

    private async Task<IReadOnlyList<RotationCandidate>> NasaOne(string metadata, string[] files)
    {
        const string search = """{"collection":{"items":[{"data":[{"nasa_id":"X1","center":"JPL","media_type":"image"}]}]}}""";
        _rig.Net.Handler = r => r.Uri.Host == "images-api.nasa.gov" ? FakeNet.Json(search)
            : r.Uri.Segments[^1] == "metadata.json" ? FakeNet.Json(metadata)
            : FakeNet.Json("[" + string.Join(",", files.Select(f => "\"https://images-assets.nasa.gov/image/X1/" + f + "\"")) + "]");
        return await Nasa().FindAsync(Ask("Space"), default);
    }

    private const string Big = """{"File:FileType":"JPEG","File:FileSize":"26.6 MB","EXIF:ImageWidth":6240,"EXIF:ImageHeight":4160}""";
    private const string Fits = """{"File:FileType":"JPEG","File:FileSize":"8 MB","EXIF:ImageWidth":6240,"EXIF:ImageHeight":4160}""";
    private const string NoSize = """{"File:FileType":"JPEG","EXIF:ImageWidth":6240,"EXIF:ImageHeight":4160}""";

    [Fact]
    public async Task Nasa_picks_large_even_when_the_original_is_26_MB()
    {
        var found = Assert.Single(await NasaOne(Big, ["X1~orig.jpg", "X1~large.jpg"]));
        Assert.EndsWith("X1~large.jpg", found.Url);
        Assert.Equal(1920, found.Width);
        Assert.Equal(1280, found.Height);
        found = Assert.Single(await NasaOne(NoSize, ["X1~large.jpg"]));
        Assert.EndsWith("X1~large.jpg", found.Url);
    }

    [Fact]
    public async Task Nasa_falls_back_to_the_original_only_without_large_and_with_a_known_small_size()
    {
        var found = Assert.Single(await NasaOne(Fits, ["X1~orig.jpg", "X1~thumb.jpg"]));
        Assert.EndsWith("X1~orig.jpg", found.Url);
        Assert.Equal(6240, found.Width);
        Assert.Empty(await NasaOne(Big, ["X1~orig.jpg"]));
        Assert.Empty(await NasaOne(NoSize, ["X1~orig.jpg"]));
    }

    [Fact]
    public async Task Nasa_still_skips_small_portrait_and_non_jpeg_originals_even_with_a_large_rendition()
    {
        string[] files = ["X1~orig.jpg", "X1~large.jpg"];
        Assert.Empty(await NasaOne("""{"File:FileType":"JPEG","File:FileSize":"1 MB","EXIF:ImageWidth":1280,"EXIF:ImageHeight":720}""", files));
        Assert.Empty(await NasaOne("""{"File:FileType":"JPEG","File:FileSize":"1 MB","EXIF:ImageWidth":3000,"EXIF:ImageHeight":4000}""", files));
        Assert.Empty(await NasaOne("""{"File:FileType":"TIFF","File:FileSize":"1 MB","EXIF:ImageWidth":4000,"EXIF:ImageHeight":2000}""", files));
    }

    [Fact]
    public async Task Nasa_asks_the_search_api_with_the_documented_address_and_a_descriptive_user_agent()
    {
        NasaAnswers();
        var nasa = Nasa();
        for (var i = 0; i < 20 && !_rig.Net.Seen.Any(r => r.Url.EndsWith("/collection.json")); i++)
        {
            await nasa.FindAsync(Ask("Space"), default);
        }

        var search = _rig.Net.Seen.First();
        Assert.Equal("images-api.nasa.gov", search.Uri.Host);
        Assert.Equal("/search", search.Uri.AbsolutePath);
        Assert.Contains("media_type=image", search.Url);
        Assert.Contains("page=", search.Url);
        Assert.Contains(NasaSource.SpaceQueries.Select(Uri.EscapeDataString), q => search.Url.Contains("q=" + q + "&"));
        Assert.All(_rig.Net.Seen, r =>
        {
            Assert.StartsWith("https://", r.Url);
            Assert.Equal("Couchbox/0.6.27 (https://github.com/007darkmatter5/Couchbox)", r.Header("User-Agent"));
        });
        Assert.Contains(_rig.Net.Seen, r => r.Url.EndsWith("/metadata.json"));
        Assert.Contains(_rig.Net.Seen, r => r.Url.EndsWith("/collection.json"));
    }

    [Fact]
    public void Nasa_only_looks_for_Space_and_the_custom_word()
    {
        var nasa = Nasa();
        Assert.Equal(["Space"], nasa.ThemesFor(On()));
        Assert.True(nasa.CanGive(On()));
        var noSpace = On(s => s with { Themes = ["Nature", "Ocean"] });
        Assert.Empty(nasa.ThemesFor(noSpace));
        Assert.False(nasa.CanGive(noSpace));
        var word = On(s => s with { Themes = ["Nature"], CustomWord = "comet" });
        Assert.Equal(["comet"], nasa.ThemesFor(word));
        Assert.True(nasa.CanGive(word));
        Assert.False(nasa.CanGive(On(s => s with { Nasa = false })));
    }

    // ---- Wikimedia ------------------------------------------------------------------------------

    private WikimediaSource Wiki() => new(_rig.Http, _rig.Gate(), _rig.Clock);

    [Fact]
    public async Task Wikimedia_keeps_wide_landscape_thumbnails_and_strips_the_artist_html()
    {
        _rig.Net.Handler = _ => FakeNet.Json(RotationFixtures.Wikimedia);
        var found = await Wiki().FindAsync(Ask("Mountains"), default);
        var one = Assert.Single(found);
        Assert.Equal("wm101", one.Id);
        Assert.Equal("https://upload.wikimedia.org/wikipedia/commons/thumb/a/ab/Mountain.jpg/2560px-Mountain.jpg", one.Url);
        Assert.Equal("Photo: Vyacheslav Argenberg & friends, CC BY 4.0, Wikimedia Commons", one.Credit);
        Assert.DoesNotContain("<", one.Credit);
        Assert.Equal(6000, one.Width);
    }

    [Fact]
    public async Task Wikimedia_sends_the_documented_search_and_a_user_agent()
    {
        _rig.Net.Handler = _ => FakeNet.Json(RotationFixtures.Wikimedia);
        await Wiki().FindAsync(Ask("Mountains"), default);
        var call = Assert.Single(_rig.Net.Seen);
        Assert.Equal("commons.wikimedia.org", call.Uri.Host);
        Assert.Equal("/w/api.php", call.Uri.AbsolutePath);
        var query = WebUtility.UrlDecode(call.Uri.Query);
        Assert.Contains("gsrsearch=Mountains incategory:Featured_pictures_on_Wikimedia_Commons filemime:image/jpeg filew:>1919", query);
        Assert.Contains("gsrnamespace=6", query);
        Assert.Contains("gsrlimit=30", query);
        Assert.Contains("iiurlwidth=2560", query);
        Assert.Contains("iiprop=url|size|mime|extmetadata", query);
        var offset = int.Parse(System.Text.RegularExpressions.Regex.Match(query, "gsroffset=(\\d+)").Groups[1].Value);
        Assert.InRange(offset, 0, 90);
        Assert.Equal("Couchbox/0.6.27 (https://github.com/007darkmatter5/Couchbox)", call.Header("User-Agent"));
    }

    [Fact]
    public async Task Wikimedia_falls_back_to_quality_images_when_featured_gives_too_few()
    {
        _rig.Net.Handler = _ => FakeNet.Json(RotationFixtures.Wikimedia);
        var wiki = Wiki();
        Assert.Single(await wiki.FindAsync(Ask("Ocean"), default)); // one good picture is "too few"
        await wiki.FindAsync(Ask("Ocean", "wm101"), default);
        Assert.Contains("incategory:Quality_images", WebUtility.UrlDecode(_rig.Net.Seen[^1].Url));
    }

    [Fact]
    public async Task One_search_feeds_several_pictures()
    {
        _rig.Net.Handler = _ => FakeNet.Json(RotationFixtures.Wikimedia);
        var wiki = Wiki();
        await wiki.FindAsync(Ask("Ocean"), default);
        await wiki.FindAsync(Ask("Ocean"), default);
        Assert.Equal(1, _rig.Net.Calls);
    }

    // ---- Unsplash -------------------------------------------------------------------------------

    private UnsplashSource Unsplash() => new(_rig.Http, _rig.Gate(), _rig.Gate(), _rig.Gate(), _rig.Keys, _rig.Clock);

    [Fact]
    public async Task Unsplash_sends_its_headers_and_keeps_only_wide_landscape_pictures_on_its_own_hosts()
    {
        Assert.True(_rig.Keys.Save(RotationKeyKind.Unsplash, RotationFixtures.FakeUnsplashKey));
        _rig.Net.Handler = _ => FakeNet.Json(RotationFixtures.Unsplash);
        var found = await Unsplash().FindAsync(Ask("Cities"), default);
        var call = Assert.Single(_rig.Net.Seen);
        Assert.Equal("api.unsplash.com", call.Uri.Host);
        Assert.Equal("/search/photos", call.Uri.AbsolutePath);
        Assert.Contains("query=cities", call.Url);
        Assert.Contains("orientation=landscape", call.Url);
        Assert.Contains("per_page=30", call.Url);
        Assert.Contains("content_filter=high", call.Url);
        Assert.Equal("Client-ID " + RotationFixtures.FakeUnsplashKey, call.Header("Authorization"));
        Assert.Equal("v1", call.Header("Accept-Version"));
        Assert.DoesNotContain(RotationFixtures.FakeUnsplashKey, call.Url);
        Assert.Equal("Couchbox/0.6.27 (https://github.com/007darkmatter5/Couchbox)", call.Header("User-Agent"));

        var one = Assert.Single(found);
        Assert.Equal("usabc123", one.Id);
        Assert.Equal("https://images.unsplash.com/photo-1?ixid=XYZ&w=2560&fm=jpg&q=80&fit=max", one.Url);
        Assert.Equal("Photo by Ada Lovelace on Unsplash", one.Credit);
        Assert.Equal("https://api.unsplash.com/photos/abc123/download?ixid=XYZ", one.ShownPingUrl);
    }

    [Fact]
    public async Task Unsplash_makes_no_download_ping_when_it_only_finds_and_fetches()
    {
        Assert.True(_rig.Keys.Save(RotationKeyKind.Unsplash, RotationFixtures.FakeUnsplashKey));
        _rig.Net.Handler = r => r.Uri.Host == "api.unsplash.com" ? FakeNet.Json(RotationFixtures.Unsplash) : FakeNet.Bytes(TestPictures.Jpeg(64, 36, TestPictures.Solid(1, 2, 3)));
        var source = Unsplash();
        var found = await source.FindAsync(Ask("Cities"), default);
        Assert.NotNull(await source.FetchAsync(found[0], default));
        Assert.DoesNotContain(_rig.Net.Seen, r => r.Url.Contains("/download"));
        // The picture download goes to the picture host and carries no key.
        var image = _rig.Net.Seen.Last();
        Assert.Equal("images.unsplash.com", image.Uri.Host);
        Assert.Equal("", image.Header("Authorization"));
    }

    [Fact]
    public async Task Unsplash_ping_carries_the_key_and_ignores_errors()
    {
        Assert.True(_rig.Keys.Save(RotationKeyKind.Unsplash, RotationFixtures.FakeUnsplashKey));
        _rig.Net.Handler = _ => FakeNet.Status(500);
        await Unsplash().NotifyShownAsync("https://api.unsplash.com/photos/abc123/download?ixid=XYZ", default);
        var call = Assert.Single(_rig.Net.Seen);
        Assert.Equal("Client-ID " + RotationFixtures.FakeUnsplashKey, call.Header("Authorization"));

        // Never to another host.
        _rig.Net.Handler = _ => FakeNet.Status(200);
        await Unsplash().NotifyShownAsync("https://evil.example.com/photos/abc123/download", default);
        Assert.Equal(1, _rig.Net.Calls);
    }

    [Fact]
    public async Task Unsplash_stays_off_without_a_key_and_makes_no_call()
    {
        var source = Unsplash();
        Assert.False(source.CanGive(On(s => s with { Unsplash = true })));
        Assert.Empty(await source.FindAsync(Ask("Cities"), default));
        Assert.Equal(0, _rig.Net.Calls);
    }

    [Fact]
    public async Task Unsplash_searches_are_limited_to_ten_an_hour()
    {
        Assert.True(_rig.Keys.Save(RotationKeyKind.Unsplash, RotationFixtures.FakeUnsplashKey));
        _rig.Net.Handler = _ => FakeNet.Json("{\"results\":[]}");
        var source = new UnsplashSource(_rig.Http, new SourceGate(_rig.Clock, TimeSpan.Zero, RotationLimits.UnsplashSearchesPerHour), _rig.Gate(), _rig.Gate(), _rig.Keys, _rig.Clock);
        for (var i = 0; i < 15; i++)
        {
            await source.FindAsync(Ask("Cities" + i), default);
        }

        Assert.Equal(10, _rig.Net.Calls);
        _rig.Clock.Advance(TimeSpan.FromMinutes(61));
        await source.FindAsync(Ask("Again"), default);
        Assert.Equal(11, _rig.Net.Calls);
    }

    // ---- Pexels ---------------------------------------------------------------------------------

    private PexelsSource Pexels() => new(_rig.Http, _rig.Gate(), _rig.Gate(), _rig.Keys, _rig.Clock);

    [Fact]
    public async Task Pexels_sends_the_key_and_gives_credit_and_a_sized_address()
    {
        Assert.True(_rig.Keys.Save(RotationKeyKind.Pexels, RotationFixtures.FakePexelsKey));
        _rig.Net.Handler = _ => FakeNet.Json(RotationFixtures.Pexels);
        var found = await Pexels().FindAsync(Ask("Ocean"), default);
        var call = Assert.Single(_rig.Net.Seen);
        Assert.Equal("api.pexels.com", call.Uri.Host);
        Assert.Equal("/v1/search", call.Uri.AbsolutePath);
        Assert.Contains("query=ocean", call.Url);
        Assert.Contains("orientation=landscape", call.Url);
        Assert.Contains("size=large", call.Url);
        Assert.Contains("per_page=40", call.Url);
        Assert.Equal(RotationFixtures.FakePexelsKey, call.Header("Authorization"));
        Assert.DoesNotContain(RotationFixtures.FakePexelsKey, call.Url);

        Assert.Equal(2, found.Count);
        var first = found.Single(c => c.Id == "px2014422");
        Assert.Equal("https://images.pexels.com/photos/2014422/pexels-photo-2014422.jpeg?auto=compress&cs=tinysrgb&w=2560", first.Url);
        Assert.Equal("Photo by Joey Farina on Pexels", first.Credit);
        Assert.Equal("https://images.pexels.com/photos/5/pexels-photo-5.jpeg?foo=1&auto=compress&cs=tinysrgb&w=2560", found.Single(c => c.Id == "px5").Url);
        Assert.DoesNotContain(found, c => c.Id is "px2" or "px3" or "px4");
    }

    [Fact]
    public async Task Pexels_is_limited_to_about_twenty_calls_an_hour()
    {
        Assert.True(_rig.Keys.Save(RotationKeyKind.Pexels, RotationFixtures.FakePexelsKey));
        _rig.Net.Handler = _ => FakeNet.Json("{\"photos\":[]}");
        var source = new PexelsSource(_rig.Http, new SourceGate(_rig.Clock, TimeSpan.Zero, RotationLimits.PexelsPerHour), _rig.Gate(), _rig.Keys, _rig.Clock);
        for (var i = 0; i < 30; i++)
        {
            await source.FindAsync(Ask("t" + i), default);
        }

        Assert.Equal(20, _rig.Net.Calls);
    }

    // ---- politeness and safety ------------------------------------------------------------------

    [Theory]
    [InlineData(429)]
    [InlineData(403)]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(0)]
    public async Task A_slow_down_answer_rests_the_source_for_30_minutes_then_doubles(int status)
    {
        _rig.Net.Handler = _ => status == 0 ? throw new HttpRequestException("down") : FakeNet.Status(status);
        var wiki = Wiki();
        Assert.True(wiki.CanGive(On()));
        Assert.Empty(await wiki.FindAsync(Ask("Ocean"), default));
        Assert.False(wiki.CanGive(On()));
        var calls = _rig.Net.Calls;
        Assert.Empty(await wiki.FindAsync(Ask("Ocean"), default));
        Assert.Equal(calls, _rig.Net.Calls); // resting: not even tried

        _rig.Clock.Advance(TimeSpan.FromMinutes(29));
        Assert.False(wiki.CanGive(On()));
        _rig.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.True(wiki.CanGive(On()));

        // Trouble again: now an hour.
        await wiki.FindAsync(Ask("Ocean"), default);
        _rig.Clock.Advance(TimeSpan.FromMinutes(59));
        Assert.False(wiki.CanGive(On()));
        _rig.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.True(wiki.CanGive(On()));
    }

    [Fact]
    public void The_rest_never_grows_past_six_hours_and_a_good_answer_resets_it()
    {
        var gate = new SourceGate(_rig.Clock, TimeSpan.Zero, 100);
        for (var i = 0; i < 12; i++)
        {
            gate.Trouble();
            _rig.Clock.Advance(TimeSpan.FromHours(6) + TimeSpan.FromSeconds(1));
            Assert.False(gate.IsResting); // never longer than six hours
        }

        gate.Trouble();
        gate.Good();
        _rig.Clock.Advance(TimeSpan.FromMinutes(31));
        gate.Trouble();
        _rig.Clock.Advance(TimeSpan.FromMinutes(31));
        Assert.False(gate.IsResting); // back to 30 minutes after a good answer
    }

    [Fact]
    public void The_least_gap_and_the_hourly_cap_hold()
    {
        var gate = new SourceGate(_rig.Clock, TimeSpan.FromSeconds(10), 3);
        Assert.True(gate.TryAcquire());
        Assert.False(gate.TryAcquire());
        _rig.Clock.Advance(TimeSpan.FromSeconds(11));
        Assert.True(gate.TryAcquire());
        _rig.Clock.Advance(TimeSpan.FromSeconds(11));
        Assert.True(gate.TryAcquire());
        _rig.Clock.Advance(TimeSpan.FromSeconds(11));
        Assert.False(gate.TryAcquire());
        _rig.Clock.Advance(TimeSpan.FromHours(1));
        Assert.True(gate.TryAcquire());
    }

    [Fact]
    public async Task A_redirect_to_another_host_is_refused_and_one_to_an_allowed_host_is_followed()
    {
        var bad = new FakeNet { Handler = _ => FakeNet.Redirect("https://evil.example.com/x") };
        var reply = await new RotationHttp(new HttpClient(bad), "1").GetAsync("https://images.pexels.com/a", RotationLimits.Hosts(RotationSourceKind.Pexels), 1000);
        Assert.False(reply.Ok);
        Assert.Equal(1, bad.Calls);

        var good = new FakeNet
        {
            Handler = r => r.Uri.Host == "images.pexels.com" ? FakeNet.Redirect("https://api.pexels.com/b") : FakeNet.Bytes([1, 2, 3]),
        };
        reply = await new RotationHttp(new HttpClient(good), "1").GetAsync("https://images.pexels.com/a", RotationLimits.Hosts(RotationSourceKind.Pexels), 1000);
        Assert.True(reply.Ok);
        Assert.Equal(2, good.Calls);

        // A redirect to plain http is refused, too.
        var plain = new FakeNet { Handler = _ => FakeNet.Redirect("http://api.pexels.com/b") };
        Assert.False((await new RotationHttp(new HttpClient(plain), "1").GetAsync("https://api.pexels.com/a", RotationLimits.Hosts(RotationSourceKind.Pexels), 1000)).Ok);
    }

    [Fact]
    public async Task Redirects_do_not_loop_for_ever_and_a_key_header_never_follows_to_another_host()
    {
        var loop = new FakeNet { Handler = _ => FakeNet.Redirect("https://api.pexels.com/again") };
        Assert.False((await new RotationHttp(new HttpClient(loop), "1").GetAsync("https://api.pexels.com/a", RotationLimits.Hosts(RotationSourceKind.Pexels), 1000)).Ok);
        Assert.Equal(RotationLimits.MaxRedirects + 1, loop.Calls);

        var net = new FakeNet { Handler = _ => FakeNet.Redirect("https://evil.example.com/steal") };
        await new RotationHttp(new HttpClient(net), "1").GetAsync("https://api.pexels.com/a", RotationLimits.Hosts(RotationSourceKind.Pexels), 1000,
            new Dictionary<string, string> { ["Authorization"] = "secret" });
        Assert.DoesNotContain(net.Seen, r => r.Uri.Host == "evil.example.com");
    }

    [Theory]
    [InlineData("http://api.pexels.com/x")]
    [InlineData("https://evil.example.com/x")]
    [InlineData("https://api.pexels.com.evil.example.com/x")]
    [InlineData("https://user:pw@api.pexels.com/x")]
    [InlineData("https://api.pexels.com:8443/x")]
    [InlineData("ftp://api.pexels.com/x")]
    [InlineData("not a url")]
    public async Task Only_https_to_the_sources_own_hosts_is_ever_requested(string url)
    {
        var net = new FakeNet { Handler = _ => FakeNet.Bytes([1]) };
        var reply = await new RotationHttp(new HttpClient(net), "1").GetAsync(url, RotationLimits.Hosts(RotationSourceKind.Pexels), 1000);
        Assert.False(reply.Ok);
        Assert.Equal(0, net.Calls);
    }

    [Fact]
    public async Task Answers_over_the_limit_are_dropped_without_reading_on()
    {
        var big = new byte[3000];
        var net = new FakeNet { Handler = _ => FakeNet.Bytes(big) };
        var http = new RotationHttp(new HttpClient(net), "1");
        Assert.False((await http.GetAsync("https://api.pexels.com/a", RotationLimits.Hosts(RotationSourceKind.Pexels), 2000)).Ok);
        Assert.True((await http.GetAsync("https://api.pexels.com/a", RotationLimits.Hosts(RotationSourceKind.Pexels), 3000)).Ok);
    }

    [Fact]
    public void Every_host_list_is_the_documented_one()
    {
        Assert.Equal(["images-api.nasa.gov", "images-assets.nasa.gov"], RotationLimits.Hosts(RotationSourceKind.Nasa));
        Assert.Equal(["commons.wikimedia.org", "upload.wikimedia.org", "thumb.wikimedia.org"], RotationLimits.Hosts(RotationSourceKind.Wikimedia));
        Assert.Equal(["api.unsplash.com", "images.unsplash.com"], RotationLimits.Hosts(RotationSourceKind.Unsplash));
        Assert.Equal(["api.pexels.com", "images.pexels.com"], RotationLimits.Hosts(RotationSourceKind.Pexels));
        Assert.Equal(BackgroundImage.MaxFileBytes, RotationLimits.MaxPictureBytes);
    }

    [Fact]
    public async Task A_picture_download_goes_to_an_allowed_host_only()
    {
        _rig.Net.Handler = _ => FakeNet.Bytes([1, 2, 3]);
        var wiki = Wiki();
        var evil = new RotationCandidate("x", RotationSourceKind.Wikimedia, "t", "https://evil.example.com/a.jpg", 3000, 2000, "c");
        Assert.Null(await wiki.FetchAsync(evil, default));
        Assert.Equal(0, _rig.Net.Calls);
        var good = evil with { Url = "https://upload.wikimedia.org/a.jpg" };
        Assert.NotNull(await wiki.FetchAsync(good, default));
    }

    [Fact]
    public void Credits_are_plain_text_and_short()
    {
        Assert.Equal("Name & Co", RotationText.Plain("<a href=\"x\">Name</a> &amp; <b>Co</b>", 60));
        Assert.Equal(60, RotationText.Plain(new string('x', 200), 60).Length);
        Assert.Equal("a b", RotationText.Plain("a\n\tb", 60));
    }
}
