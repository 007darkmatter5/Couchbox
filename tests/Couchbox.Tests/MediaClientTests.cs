using System.Net;
using System.Reflection;
using System.Text;
using Couchbox.Apps.Media;
using Xunit;

namespace Couchbox.Tests;

public class MediaArrClientTests
{
    [Fact]
    public async Task Radarr_says_who_it_is_and_sends_its_key_in_the_header()
    {
        using var site = new MockSite();
        var status = await site.Hub.Radarr.StatusAsync(default);
        Assert.True(status.Ok);
        Assert.Equal("5.14.0.1", status.Version);
        Assert.Contains("radarr GET /api/v3/system/status", site.Log);
    }

    [Fact]
    public async Task A_wrong_key_is_key_rejected_not_cant_reach()
    {
        using var site = new MockSite();
        site.WrongKey(MediaService.Sonarr);
        Assert.Equal(ServiceHealth.KeyRejected, (await site.Hub.Sonarr.StatusAsync(default)).Health);
    }

    [Fact]
    public async Task A_server_that_is_off_is_cant_reach()
    {
        using var site = new MockSite();
        site.Down(MediaService.Lidarr);
        Assert.Equal(ServiceHealth.CantReach, (await site.Hub.Lidarr.StatusAsync(default)).Health);
    }

    [Fact]
    public async Task A_slow_server_times_out_quickly_and_is_cant_reach()
    {
        var handler = new SlowHandler();
        var client = new ArrClient(MediaService.Radarr, () => new MediaConnection(MediaService.Radarr, "http://slow.test", "k"), handler, TimeSpan.FromMilliseconds(150));
        var started = DateTime.UtcNow;
        var result = await client.StatusAsync(default);
        Assert.Equal(ServiceHealth.CantReach, result.Health);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3));
    }

    private sealed class SlowHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task An_answer_that_is_not_the_app_is_cant_reach()
    {
        var client = new ArrClient(MediaService.Radarr, () => new MediaConnection(MediaService.Radarr, "http://x.test", "k"), new Fixed("<html>login</html>", HttpStatusCode.OK));
        Assert.Equal(ServiceHealth.CantReach, (await client.StatusAsync(default)).Health);
        var server = new ArrClient(MediaService.Radarr, () => new MediaConnection(MediaService.Radarr, "http://x.test", "k"), new Fixed("oops", HttpStatusCode.InternalServerError));
        Assert.Equal(ServiceHealth.CantReach, (await server.CalendarAsync(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(30), default)).Health);
    }

    private sealed class Fixed(string body, HttpStatusCode code) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
    }

    [Fact]
    public async Task Radarr_calendar_takes_the_release_date_in_the_window_and_the_poster_path()
    {
        using var site = new MockSite();
        var now = site.Clock.Now;
        var result = await site.Hub.Radarr.CalendarAsync(now, now.AddDays(30), default);
        Assert.True(result.Ok);
        var items = result.Value!;
        Assert.Equal(5, items.Count);
        var today = items.Single(i => i.Title == "Today Movie");
        Assert.Equal(MediaKind.Movie, today.Kind);
        Assert.Equal(7.4, today.Rating);
        Assert.Equal(105, today.RuntimeMinutes);
        Assert.Equal("/api/v3/mediacover/11/poster-250.jpg", today.Poster!.Path);
        Assert.True(items.Single(i => i.Title == "Midweek Movie").HasFile);
        // Next Week Movie has an old cinema date and a physical release inside the window: the one in the window wins.
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.Zero), items.Single(i => i.Title == "Next Week Movie").Date);
    }

    [Fact]
    public async Task The_calendar_asks_with_start_and_end_days_and_only_GET()
    {
        using var site = new MockSite();
        var now = site.Clock.Now;
        await site.Hub.Sonarr.CalendarAsync(now, now.AddDays(30), default);
        Assert.Equal(["sonarr GET /api/v3/calendar"], site.LogFor(MediaService.Sonarr).ToArray());
    }

    [Fact]
    public async Task Sonarr_episodes_have_season_and_episode_codes_and_the_series_poster()
    {
        using var site = new MockSite();
        var items = (await site.Hub.Sonarr.CalendarAsync(site.Clock.Now, site.Clock.Now.AddDays(30), default)).Value!;
        var ep = items.Single(i => i.Key == "sonarr:ep:21");
        Assert.Equal("Night Show", ep.Title);
        Assert.Equal("S02E05 · The Night Shift", ep.Subtitle);
        Assert.Equal(MediaKind.Show, ep.Kind);
        Assert.Equal("/api/v3/mediacover/2/poster-250.jpg", ep.Poster!.Path);
        Assert.Equal(2024, ep.Year);
    }

    [Fact]
    public async Task Lidarr_albums_use_the_v1_paths_and_know_when_they_are_fully_downloaded()
    {
        using var site = new MockSite();
        var items = (await site.Hub.Lidarr.CalendarAsync(site.Clock.Now, site.Clock.Now.AddDays(30), default)).Value!;
        var album = items.Single(i => i.Key == "lidarr:album:31");
        Assert.Equal("Winter Songs", album.Title);
        Assert.Equal("The Mocks", album.Subtitle);
        Assert.Equal(MediaKind.Music, album.Kind);
        Assert.False(album.HasFile);
        Assert.True(items.Single(i => i.Key == "lidarr:album:32").HasFile);
        Assert.Equal("/api/v1/mediacover/album/31/cover-250.jpg", album.Poster!.Path);
        Assert.All(site.LogFor(MediaService.Lidarr), l => Assert.Contains("/api/v1/", l));
    }

    [Fact]
    public async Task Recently_added_keeps_only_imports_newest_first_and_shows_a_title_once()
    {
        using var site = new MockSite();
        var movies = (await site.Hub.Radarr.RecentAsync(default)).Value!;
        Assert.Equal(["Fresh Movie", "Yesterday Movie"], movies.Select(m => m.Title).ToArray());
        Assert.All(movies, m => Assert.True(m.HasFile));
        var music = (await site.Hub.Lidarr.RecentAsync(default)).Value!;
        Assert.Single(music);
        var shows = (await site.Hub.Sonarr.RecentAsync(default)).Value!;
        Assert.Equal("S02E04 · Dawn", Assert.Single(shows).Subtitle);
    }

    [Fact]
    public async Task Missing_lists_what_is_wanted_for_each_arr()
    {
        using var site = new MockSite();
        Assert.Equal("Lost Movie", Assert.Single((await site.Hub.Radarr.MissingAsync(default)).Value!).Title);
        Assert.Equal("S01E03 · Gone", Assert.Single((await site.Hub.Sonarr.MissingAsync(default)).Value!).Subtitle);
        Assert.Equal("Lost Album", Assert.Single((await site.Hub.Lidarr.MissingAsync(default)).Value!).Title);
        Assert.Contains("radarr GET /api/v3/wanted/missing", site.Log);
        Assert.Contains("lidarr GET /api/v1/wanted/missing", site.Log);
    }

    [Fact]
    public async Task Queue_records_give_progress_eta_status_download_id_and_protocol()
    {
        using var site = new MockSite();
        var radarr = (await site.Hub.Radarr.QueueAsync(default)).Value!;
        var usenet = radarr.Single(d => d.DownloadId == "nzo-AAA");
        Assert.Equal("Download Movie", usenet.Name);
        Assert.Equal(75, usenet.Percent);
        Assert.Equal(TimeSpan.FromMinutes(12.5), usenet.Eta);
        Assert.Equal("Downloading", usenet.Status);
        Assert.Equal("usenet", usenet.Protocol);
        Assert.Equal("/api/v3/mediacover/71/poster-250.jpg", usenet.Poster!.Path);
        Assert.Equal("Importing", (await site.Hub.Sonarr.QueueAsync(default)).Value!.Single().Status);
        Assert.Equal("Stuck", (await site.Hub.Lidarr.QueueAsync(default)).Value!.Single().Status);
    }

    [Fact]
    public async Task Every_call_the_arr_clients_make_is_a_GET()
    {
        using var site = new MockSite();
        foreach (var s in MediaServices.Arrs)
        {
            var c = site.Hub.ArrOf(s);
            await c.StatusAsync(default);
            await c.CalendarAsync(site.Clock.Now, site.Clock.Now.AddDays(30), default);
            await c.RecentAsync(default);
            await c.MissingAsync(default);
            await c.QueueAsync(default);
        }

        Assert.NotEmpty(site.Log);
        Assert.All(site.Log, l => Assert.Contains(" GET ", l));
    }

    [Fact]
    public void Only_the_three_arr_services_make_an_arr_client()
    {
        Assert.Throws<ArgumentException>(() => new ArrClient(MediaService.Seerr, () => null));
    }
}

public class MediaDownloadClientTests
{
    [Fact]
    public async Task SABnzbd_queue_has_speed_percent_eta_and_status_and_sends_its_key_as_a_query()
    {
        using var site = new MockSite();
        var q = (await site.Hub.Sab.QueueAsync(default)).Value!;
        Assert.Equal(4608 * 1024, q.TotalBytesPerSecond);
        var first = q.Items[0];
        Assert.Equal("nzo-AAA", first.DownloadId);
        Assert.Equal(75, first.Percent);
        Assert.Equal(TimeSpan.FromSeconds(8 * 60 + 12), first.Eta);
        Assert.Equal("Downloading", first.Status);
        Assert.Equal(4608 * 1024, first.BytesPerSecond);
        Assert.Equal("Queued", q.Items[1].Status);
        Assert.Null(q.Items[1].BytesPerSecond);
    }

    [Fact]
    public async Task SABnzbd_test_asks_for_the_queue_because_the_version_needs_no_key()
    {
        using var site = new MockSite();
        site.WrongKey(MediaService.Sabnzbd);
        Assert.Equal(ServiceHealth.KeyRejected, (await site.Hub.Sab.StatusAsync(default)).Health);
        site.RightKey(MediaService.Sabnzbd);
        var ok = await site.Hub.Sab.StatusAsync(default);
        Assert.True(ok.Ok);
        Assert.Equal("4.3.3", ok.Version);
        site.WrongKey(MediaService.Sabnzbd);
        Assert.Equal(ServiceHealth.KeyRejected, (await site.Hub.Sab.QueueAsync(default)).Health);
    }

    [Fact]
    public async Task A_paused_SABnzbd_queue_shows_zero_speed_and_paused_rows()
    {
        var json = MockSite.SabQueue.Replace("\"paused\":false", "\"paused\":true");
        var client = new SabClient(() => new MediaConnection(MediaService.Sabnzbd, "http://sab.test", "k"), new FixedJson(json));
        var q = (await client.QueueAsync(default)).Value!;
        Assert.Equal(0, q.TotalBytesPerSecond);
        Assert.Equal("Paused", q.Items[0].Status);
    }

    private sealed class FixedJson(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }

    [Fact]
    public async Task qBittorrent_signs_in_once_then_reads_with_the_session_cookie()
    {
        using var site = new MockSite();
        var q = (await site.Hub.Qbit.QueueAsync(default)).Value!;
        Assert.Equal(1, site.LogFor(MediaService.Qbittorrent).Count(l => l.Contains("POST /api/v2/auth/login")));
        await site.Hub.Qbit.QueueAsync(default);
        Assert.Equal(1, site.LogFor(MediaService.Qbittorrent).Count(l => l.Contains("POST /api/v2/auth/login")));
        Assert.Equal(2621440, q.TotalBytesPerSecond);
    }

    [Fact]
    public async Task qBittorrent_shows_only_unfinished_downloads_with_plain_statuses()
    {
        using var site = new MockSite();
        var items = (await site.Hub.Qbit.QueueAsync(default)).Value!.Items;
        Assert.Equal(["Torrent.Movie", "Stalled.Thing", "Paused.Thing"], items.Select(i => i.Name).ToArray());
        var running = items[0];
        Assert.Equal("Downloading", running.Status);
        Assert.Equal(50, running.Percent);
        Assert.Equal(1048576, running.BytesPerSecond);
        Assert.Equal(TimeSpan.FromHours(1), running.Eta);
        Assert.Equal("abcdef0123", running.DownloadId);
        Assert.Equal("Stuck", items[1].Status);
        Assert.Null(items[1].Eta);
        Assert.Equal("Paused", items[2].Status);
    }

    [Fact]
    public async Task qBittorrent_signs_in_again_once_when_the_session_runs_out()
    {
        using var site = new MockSite();
        await site.Hub.Qbit.QueueAsync(default);
        site.ExpireQbitSession();
        var again = await site.Hub.Qbit.QueueAsync(default);
        Assert.True(again.Ok);
        Assert.Equal(2, site.LogFor(MediaService.Qbittorrent).Count(l => l.Contains("POST /api/v2/auth/login")));
    }

    [Fact]
    public async Task A_wrong_qBittorrent_password_is_not_accepted_and_a_dead_server_is_cant_reach()
    {
        using var site = new MockSite();
        site.WrongKey(MediaService.Qbittorrent);
        Assert.Equal(ServiceHealth.KeyRejected, (await site.Hub.Qbit.StatusAsync(default)).Health);
        Assert.Equal(ServiceHealth.KeyRejected, (await site.Hub.Qbit.QueueAsync(default)).Health);
        site.RightKey(MediaService.Qbittorrent);
        site.Down(MediaService.Qbittorrent);
        Assert.Equal(ServiceHealth.CantReach, (await site.Hub.Qbit.QueueAsync(default)).Health);
    }

    [Fact]
    public async Task The_qBittorrent_test_signs_in_fresh_and_reports_the_version()
    {
        using var site = new MockSite();
        var r = await site.Hub.Qbit.StatusAsync(default);
        Assert.True(r.Ok);
        Assert.Equal("v4.6.7", r.Version);
    }

    [Fact]
    public async Task The_clients_make_only_GET_calls_except_the_one_qBittorrent_sign_in()
    {
        using var site = new MockSite();
        await site.Hub.Sab.StatusAsync(default);
        await site.Hub.Sab.QueueAsync(default);
        await site.Hub.Qbit.StatusAsync(default);
        await site.Hub.Qbit.QueueAsync(default);
        var writes = site.Log.Where(l => !l.Contains(" GET ")).ToList();
        Assert.All(writes, w => Assert.Equal("qbittorrent POST /api/v2/auth/login", w));
        Assert.NotEmpty(writes);
        Assert.DoesNotContain(site.Log, l => l.StartsWith("sabnzbd ") && !l.Contains(" GET "));
    }
}

public class MediaSeerrClientTests
{
    [Fact]
    public async Task Seerr_test_checks_the_status_and_then_that_the_key_is_accepted()
    {
        using var site = new MockSite();
        var ok = await site.Hub.Seerr.StatusAsync(default);
        Assert.True(ok.Ok);
        Assert.Equal("2.5.2", ok.Version);
        site.WrongKey(MediaService.Seerr);
        Assert.Equal(ServiceHealth.KeyRejected, (await site.Hub.Seerr.StatusAsync(default)).Health);
        site.Down(MediaService.Seerr);
        Assert.Equal(ServiceHealth.CantReach, (await site.Hub.Seerr.StatusAsync(default)).Health);
    }

    [Fact]
    public async Task Discover_rows_drop_adult_titles_and_people_and_keep_the_status_badges()
    {
        using var site = new MockSite();
        var trending = (await site.Hub.Seerr.TrendingAsync(default)).Value!;
        Assert.Equal(["The Matrix", "Game Show", "Requested Movie", "Pending Movie"], trending.Select(t => t.Title).ToArray());
        Assert.DoesNotContain(trending, t => t.Title == "Adult Thing");
        Assert.Equal([DiscoverBadge.Available, DiscoverBadge.PartlyAvailable, DiscoverBadge.Requested, DiscoverBadge.Pending], trending.Select(t => t.Badge).ToArray());
        Assert.Equal(1999, trending[0].Year);
        Assert.True(trending[1].IsTv);
        Assert.Equal("/matrix.jpg", trending[0].PosterPath);
        Assert.Null(trending[3].PosterPath);
    }

    [Fact]
    public async Task Popular_lists_use_the_kind_of_their_row_when_Seerr_does_not_say()
    {
        using var site = new MockSite();
        var movies = (await site.Hub.Seerr.PopularMoviesAsync(default)).Value!;
        Assert.All(movies, m => Assert.False(m.IsTv));
        var tv = (await site.Hub.Seerr.PopularTvAsync(default)).Value!;
        Assert.All(tv, m => Assert.True(m.IsTv));
        Assert.Equal("Fresh Show", tv[1].Title);
        Assert.Equal(DiscoverBadge.None, tv[1].Badge);
    }

    [Fact]
    public async Task Search_sends_the_words_escaped_and_hides_adult_titles_and_people()
    {
        using var site = new MockSite();
        var found = (await site.Hub.Seerr.SearchAsync("the matrix & more", default)).Value!;
        Assert.Equal("The Matrix", Assert.Single(found).Title);
        Assert.Empty((await site.Hub.Seerr.SearchAsync("   ", default)).Value!);
    }

    [Fact]
    public async Task A_show_detail_lists_real_seasons_with_their_own_badges()
    {
        using var site = new MockSite();
        var tv = (await site.Hub.Seerr.DetailAsync(1399, true, default)).Value!;
        Assert.Equal([1, 2, 3], tv.Seasons.Select(s => s.Number).ToArray());
        Assert.Equal([DiscoverBadge.Available, DiscoverBadge.Requested, DiscoverBadge.None], tv.Seasons.Select(s => s.Badge).ToArray());
        Assert.Equal(57, tv.RuntimeMinutes);
        Assert.Equal("Seven kingdoms.", tv.Item.Overview);
        var movie = (await site.Hub.Seerr.DetailAsync(603, false, default)).Value!;
        Assert.Equal(136, movie.RuntimeMinutes);
        Assert.Empty(movie.Seasons);
    }

    [Fact]
    public async Task A_movie_request_posts_the_movie_and_says_requested()
    {
        using var site = new MockSite();
        var r = await site.Hub.Seerr.RequestAsync(603, false, null, default);
        Assert.Equal(RequestOutcome.Sent, r.Outcome);
        Assert.Equal("{\"mediaType\":\"movie\",\"mediaId\":603}", site.SeerrRequestBody);
        Assert.Equal(["seerr POST /api/v1/request"], site.Log.Where(l => l.Contains("POST")).ToArray());
    }

    [Fact]
    public async Task A_show_request_asks_for_all_seasons_or_the_chosen_ones()
    {
        using var site = new MockSite();
        await site.Hub.Seerr.RequestAsync(1399, true, null, default);
        Assert.Equal("{\"mediaType\":\"tv\",\"mediaId\":1399,\"seasons\":\"all\"}", site.SeerrRequestBody);
        await site.Hub.Seerr.RequestAsync(1399, true, [3, 1], default);
        Assert.Equal("{\"mediaType\":\"tv\",\"mediaId\":1399,\"seasons\":[1,3]}", site.SeerrRequestBody);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "Request for this media already exists", "It has already been requested.")]
    [InlineData(HttpStatusCode.Forbidden, "You have reached your request limit", "You've reached the request limit for now.")]
    [InlineData(HttpStatusCode.Forbidden, "You do not have permission to make requests", "This Seerr account isn't allowed to request that.")]
    [InlineData(HttpStatusCode.InternalServerError, "", "Seerr said no.")]
    [InlineData(HttpStatusCode.BadRequest, "Season 9 does not exist", "Season 9 does not exist.")]
    public async Task Seerr_refusals_are_shown_in_plain_words(HttpStatusCode code, string message, string expected)
    {
        using var site = new MockSite();
        site.SeerrRequestHandler = _ => new HttpResponseMessage(code) { Content = new StringContent(message.Length == 0 ? "{}" : "{\"message\":\"" + message + "\"}", Encoding.UTF8, "application/json") };
        var r = await site.Hub.Seerr.RequestAsync(603, false, null, default);
        Assert.Equal(RequestOutcome.Refused, r.Outcome);
        Assert.Equal("That request didn't go through. " + expected, r.Message);
    }

    [Fact]
    public async Task A_rejected_key_or_a_dead_server_is_said_plainly_when_requesting()
    {
        using var site = new MockSite();
        site.SeerrRequestHandler = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized);
        var rejected = await site.Hub.Seerr.RequestAsync(603, false, null, default);
        Assert.Equal(RequestOutcome.KeyRejected, rejected.Outcome);
        Assert.Contains("Update it in web Settings", rejected.Message);
        site.Down(MediaService.Seerr);
        var down = await site.Hub.Seerr.RequestAsync(603, false, null, default);
        Assert.Equal(RequestOutcome.CantReach, down.Outcome);
    }
}

public class MediaReadOnlyTests
{
    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("PATCH")]
    public async Task The_gate_refuses_everything_but_GET_before_it_leaves_the_box(string method)
    {
        var inner = new Counting();
        using var http = new HttpClient(new ReadOnlyHandler(inner, _ => false));
        await Assert.ThrowsAsync<ReadOnlyViolationException>(() => http.SendAsync(new HttpRequestMessage(new HttpMethod(method), "http://radarr.test/api/v3/movie/1")));
        Assert.Equal(0, inner.Calls);
        (await http.GetAsync("http://radarr.test/api/v3/system/status")).Dispose();
        Assert.Equal(1, inner.Calls);
    }

    private sealed class Counting : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private static bool Allows(object client, HttpMethod method, string url)
    {
        var m = client.GetType().GetMethod("AllowWrite", BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (bool)m.Invoke(client, [new HttpRequestMessage(method, url)])!;
    }

    [Fact]
    public void Radarr_Sonarr_Lidarr_and_SABnzbd_allow_no_write_at_all()
    {
        using var site = new MockSite();
        foreach (var c in new object[] { site.Hub.Radarr, site.Hub.Sonarr, site.Hub.Lidarr, site.Hub.Sab })
        {
            Assert.False(Allows(c, HttpMethod.Post, "http://radarr.test:7878/api/v3/command"));
            Assert.False(Allows(c, HttpMethod.Post, "http://qb.test:8081/api/v2/auth/login"));
            Assert.False(Allows(c, HttpMethod.Delete, "http://radarr.test:7878/api/v3/queue/1"));
        }
    }

    [Fact]
    public void qBittorrent_allows_only_its_sign_in_post()
    {
        using var site = new MockSite();
        Assert.True(Allows(site.Hub.Qbit, HttpMethod.Post, "http://qb.test:8081/api/v2/auth/login"));
        Assert.False(Allows(site.Hub.Qbit, HttpMethod.Post, "http://qb.test:8081/api/v2/torrents/delete"));
        Assert.False(Allows(site.Hub.Qbit, HttpMethod.Post, "http://qb.test:8081/api/v2/torrents/pause"));
        Assert.False(Allows(site.Hub.Qbit, HttpMethod.Delete, "http://qb.test:8081/api/v2/auth/login"));
    }

    [Fact]
    public void Seerr_allows_only_the_request_post()
    {
        using var site = new MockSite();
        Assert.True(Allows(site.Hub.Seerr, HttpMethod.Post, "http://seerr.test:5055/api/v1/request"));
        Assert.False(Allows(site.Hub.Seerr, HttpMethod.Post, "http://seerr.test:5055/api/v1/request/5/approve"));
        Assert.False(Allows(site.Hub.Seerr, HttpMethod.Post, "http://seerr.test:5055/api/v1/settings/main"));
        Assert.False(Allows(site.Hub.Seerr, HttpMethod.Delete, "http://seerr.test:5055/api/v1/request/5"));
    }

    [Fact]
    public void A_sub_path_address_moves_the_one_allowed_write_with_it()
    {
        using var site = new MockSite();
        site.Host.Files.Save(new MediaConnection(MediaService.Seerr, "http://seerr.test:5055/seerr", "k"));
        Assert.True(Allows(site.Hub.Seerr, HttpMethod.Post, "http://seerr.test:5055/seerr/api/v1/request"));
        Assert.False(Allows(site.Hub.Seerr, HttpMethod.Post, "http://seerr.test:5055/api/v1/request"));
    }

    [Fact]
    public void No_client_has_a_public_call_that_could_change_anything()
    {
        var allowed = new HashSet<string> { "StatusAsync", "CalendarAsync", "RecentAsync", "MissingAsync", "QueueAsync", "TrendingAsync", "PopularMoviesAsync", "PopularTvAsync", "SearchAsync", "DetailAsync", "RequestAsync", "get_Connection", "get_Configured", "get_Service", "get_Timeout", "ToString", "Equals", "GetHashCode", "GetType" };
        foreach (var type in new[] { typeof(ArrClient), typeof(SabClient), typeof(QbitClient), typeof(SeerrClient) })
        {
            var names = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Select(m => m.Name).ToList();
            Assert.All(names, n => Assert.True(allowed.Contains(n) || n == "DayText" || n == "ParseItem" || n == "BadgeOf" || n == "Plain", type.Name + "." + n));
            Assert.DoesNotContain(names, n => n.Contains("Delete") || n.Contains("Pause") || n.Contains("Remove") || n.Contains("Search") && type != typeof(SeerrClient) || n.Contains("Command"));
        }

        // Only Seerr can ask for anything to be made.
        Assert.Contains(typeof(SeerrClient).GetMethods().Select(m => m.Name), n => n == "RequestAsync");
        Assert.DoesNotContain(typeof(ArrClient).GetMethods().Select(m => m.Name), n => n == "RequestAsync");
        Assert.DoesNotContain(typeof(QbitClient).GetMethods().Select(m => m.Name), n => n == "RequestAsync");
    }

    [Fact]
    public async Task Loading_every_tab_with_every_service_never_writes_anything_but_the_one_sign_in()
    {
        using var site = new MockSite();
        await site.Hub.CalendarAsync();
        await site.Hub.RecentAsync();
        await site.Hub.MissingAsync();
        await site.Hub.DownloadsAsync();
        await site.Hub.DiscoverAsync();
        await site.Hub.SearchAsync("matrix");
        await site.Hub.ProbeAsync();
        var writes = site.Log.Where(l => !l.Contains(" GET ")).Distinct().ToList();
        Assert.Equal(["qbittorrent POST /api/v2/auth/login"], writes);
        Assert.Empty(site.SeerrPosts);
    }
}
