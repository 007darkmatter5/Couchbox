using System.Net;
using System.Text;
using Couchbox.Apps.Media;
using Couchbox.Launcher.Apps;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Couchbox.Tests;

public class MediaInputTests
{
    [Theory]
    [InlineData("http://192.168.1.50:7878", "http://192.168.1.50:7878")]
    [InlineData("  HTTP://Radarr.Local:7878/  ", "http://radarr.local:7878")]
    [InlineData("https://box.example.com/radarr/", "https://box.example.com/radarr")]
    [InlineData("http://192.168.1.50:8989/sonarr", "http://192.168.1.50:8989/sonarr")]
    public void Good_addresses_are_cleaned_and_a_sub_path_is_kept(string typed, string expected)
    {
        Assert.True(MediaInput.TryUrl(typed, out var url, out _));
        Assert.Equal(expected, url);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("192.168.1.50:7878")]
    [InlineData("ftp://x.test")]
    [InlineData("http://")]
    [InlineData("http://a b.test")]
    [InlineData("javascript:alert(1)")]
    public void Bad_addresses_say_how_to_type_one(string typed)
    {
        Assert.False(MediaInput.TryUrl(typed, out _, out var message));
        Assert.Equal(MediaInput.UrlMessage, message);
    }

    [Theory]
    [InlineData("http://x.test:7878/?apikey=abc")]
    [InlineData("http://user:pass@x.test:7878")]
    [InlineData("http://x.test:7878/#frag")]
    public void An_address_with_a_query_or_a_login_inside_it_is_refused(string typed)
    {
        Assert.False(MediaInput.TryUrl(typed, out _, out var message));
        Assert.Equal(MediaInput.UrlQueryMessage, message);
    }

    [Fact]
    public void Keys_are_one_line_without_spaces_and_passwords_may_have_spaces()
    {
        Assert.True(MediaInput.TrySecret("  abcDEF0123  ", false, out var key, out _));
        Assert.Equal("abcDEF0123", key);
        Assert.False(MediaInput.TrySecret("abc def", false, out _, out var m1));
        Assert.Contains("no spaces", m1);
        Assert.False(MediaInput.TrySecret("", false, out _, out var m2));
        Assert.Equal(MediaInput.KeyMessage, m2);
        Assert.False(MediaInput.TrySecret("line\nbreak", false, out _, out _));
        Assert.False(MediaInput.TrySecret(new string('a', 300), false, out _, out _));
        Assert.True(MediaInput.TrySecret("pass word ", true, out var pw, out _));
        Assert.Equal("pass word ", pw);
        Assert.False(MediaInput.TrySecret("tab\tin", true, out _, out _));
    }

    [Fact]
    public void An_empty_poster_address_is_fine_and_a_bad_one_is_not()
    {
        Assert.True(MediaInput.TryImageBase("", out var none, out _));
        Assert.Null(none);
        Assert.True(MediaInput.TryImageBase("http://images.test:9/t/p/w342/", out var ok, out _));
        Assert.Equal("http://images.test:9/t/p/w342", ok);
        Assert.False(MediaInput.TryImageBase("nope", out _, out var message));
        Assert.Equal(MediaInput.ImageBaseMessage, message);
    }
}

public class MediaSecretStorageTests
{
    [Fact]
    public void Saved_connections_round_trip_and_each_service_is_its_own_entry()
    {
        using var site = new MockSite();
        foreach (var s in MediaServices.All)
        {
            var c = site.Host.Files.Load(s)!;
            Assert.Equal(MockSite.Urls[s], c.Url);
            if (s == MediaService.Qbittorrent)
            {
                Assert.Equal(MockSite.QbUser, c.User);
                Assert.Equal(MockSite.QbPass, c.Password);
                Assert.Null(c.Key);
            }
            else
            {
                Assert.Equal(MockSite.KeyFor(s), c.Key);
            }
        }

        Assert.Equal(6, site.Host.Files.Configured().Count);
        Assert.True(site.Host.Files.Forget(MediaService.Lidarr));
        Assert.Null(site.Host.Files.Load(MediaService.Lidarr));
        Assert.Equal(5, site.Host.Files.Configured().Count);
    }

    [Fact]
    public void The_folder_is_owner_only_and_the_file_is_600()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var site = new MockSite();
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(site.Host.Files.Dir));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(site.Host.Files.Dir, MediaFiles.ConnectionsFile)));
        Assert.Equal(Path.Combine(site.Dir, "media", "keep"), site.Host.Files.Dir);
        Assert.Empty(Directory.GetFiles(site.Host.Files.Dir, "*.tmp"));
    }

    [Fact]
    public void Saving_one_service_leaves_the_others_and_Seerr_options_are_kept_with_Seerr()
    {
        using var site = new MockSite(configure: false);
        site.Host.Files.Save(new MediaConnection(MediaService.Radarr, "http://r.test", "k1"));
        site.Host.Files.Save(new MediaConnection(MediaService.Seerr, "http://s.test", "k2"), new SeerrOptions(true, false, "http://img.test/t"));
        site.Host.Files.Save(new MediaConnection(MediaService.Radarr, "http://r2.test", "k3"));
        Assert.Equal("http://r2.test", site.Host.Files.Load(MediaService.Radarr)!.Url);
        Assert.Equal(new SeerrOptions(true, false, "http://img.test/t"), site.Host.Files.LoadSeerrOptions());
        Assert.Equal(SeerrOptions.Default, new MockSite(configure: false).Host.Files.LoadSeerrOptions());
    }

    [Fact]
    public void A_damaged_file_means_nothing_is_connected_instead_of_a_crash()
    {
        using var site = new MockSite(configure: false);
        Directory.CreateDirectory(site.Host.Files.Dir);
        File.WriteAllText(Path.Combine(site.Host.Files.Dir, MediaFiles.ConnectionsFile), "{ not json");
        Assert.Empty(site.Host.Files.Configured());
        File.WriteAllText(Path.Combine(site.Host.Files.Dir, MediaFiles.ConnectionsFile), "{\"radarr\":{\"url\":\"nonsense\",\"key\":\"x\"},\"qbittorrent\":{\"url\":\"http://q.test\"}}");
        Assert.Empty(site.Host.Files.Configured());
    }

    [Fact]
    public void The_remove_question_keeps_or_forgets_all_connections()
    {
        using var site = new MockSite();
        var choice = site.Host.RemoveChoice;
        Assert.Equal("media", choice.AppId);
        Assert.Equal("Remove, keep connections", choice.KeepLabel);
        Assert.Equal("Remove and forget connections", choice.ForgetLabel);
        Assert.Contains("Forget them too?", choice.Question);
        Assert.True(site.Host.Files.Has(MediaService.Radarr));
        choice.Forget();
        Assert.False(Directory.Exists(site.Host.Files.Dir));
        Assert.Empty(site.Host.Files.Configured());
        choice.Forget(); // never throws when there is nothing left
    }

    [Fact]
    public void Removing_the_app_without_forgetting_leaves_the_keep_folder_so_a_reinstall_is_connected()
    {
        using var site = new MockSite();
        var other = new MediaHost(site.Dir);
        Assert.Equal(6, other.Files.Configured().Count);
    }

    [Fact]
    public void A_connection_never_prints_its_key_or_password()
    {
        var c = new MediaConnection(MediaService.Radarr, "http://r.test", "SUPERSECRETKEY");
        var q = new MediaConnection(MediaService.Qbittorrent, "http://q.test", null, "me", "SUPERSECRETPASS");
        Assert.DoesNotContain("SUPERSECRET", c.ToString());
        Assert.DoesNotContain("SUPERSECRET", q.ToString());
        Assert.DoesNotContain("SUPERSECRET", $"{c} {q}");
    }

    [Fact]
    public async Task Nothing_reaches_the_console_logs_or_error_text_whether_services_work_fail_or_refuse_the_key()
    {
        var oldOut = Console.Out;
        var oldErr = Console.Error;
        var captured = new StringWriter();
        Console.SetOut(captured);
        Console.SetError(captured);
        var texts = new List<string>();
        try
        {
            using var site = new MockSite();
            await site.Hub.CalendarAsync();
            site.WrongKey(MediaService.Radarr);
            site.Down(MediaService.Sonarr);
            site.Clock.Now = site.Clock.Now.AddMinutes(10);
            var r = await site.Hub.CalendarAsync();
            texts.AddRange(r.Badges);
            texts.AddRange((await site.Hub.DownloadsAsync()).Result.Badges);
            site.WrongKey(MediaService.Seerr);
            texts.Add((await site.Hub.TestAsync(new MediaConnection(MediaService.Seerr, MockSite.Urls[MediaService.Seerr], "NOTTHEKEY"))).Message);
            texts.Add((await site.Hub.RequestAsync(new DiscoverItem(1, false, "x", null, null, null, null, DiscoverBadge.None, false), null)).Message);
            site.RightKey(MediaService.Seerr);
            texts.AddRange(site.Log);
            Assert.True(site.Host.Files.Save(new MediaConnection(MediaService.Radarr, "http://r.test", "k")));
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldErr);
        }

        var all = captured + string.Join("\n", texts);
        Assert.DoesNotContain(MockSite.Key, all);
        Assert.DoesNotContain(MockSite.QbPass, all);
        Assert.DoesNotContain("SID-SECRET", all);
        Assert.DoesNotContain("apikey", all, StringComparison.OrdinalIgnoreCase);
    }
}

public class MediaWebPageTests
{
    private static FormCollection Form(params (string, string)[] pairs) => new(pairs.ToDictionary(p => p.Item1, p => new StringValues(p.Item2)));

    private static MediaWebPart Part(MockSite site) => new(site.Hub, new AppsPaths());

    [Fact]
    public void The_page_has_one_card_per_service_and_never_shows_a_saved_key_or_password()
    {
        using var site = new MockSite();
        var health = MediaServices.All.ToDictionary(s => s, _ => ServiceHealth.Ok);
        var html = Part(site).Render("<input type=\"hidden\" name=\"csrf\" value=\"t\">", health, null);
        foreach (var name in new[] { "Radarr", "Sonarr", "Lidarr", "SABnzbd", "qBittorrent", "Seerr" })
        {
            Assert.Contains("<h2>" + name + "</h2>", html);
        }

        Assert.DoesNotContain(MockSite.Key, html);
        Assert.DoesNotContain(MockSite.QbPass, html);
        Assert.Contains("A key is saved. Leave this empty to keep it.", html);
        Assert.Contains("A password is saved. Leave this empty to keep it.", html);
        Assert.Contains("Connected", html);
        Assert.Contains("Test connection", html);
        Assert.Contains("Forget", html);
        Assert.Contains("Allow requests from the TV", html);
        Assert.Contains("All seasons", html);
        Assert.Contains("Ask which seasons", html);
        Assert.Contains(MockSite.Urls[MediaService.Radarr], html);
        Assert.DoesNotContain("type=\"text\" name=\"key\"", html);
    }

    [Fact]
    public void A_service_that_is_not_set_up_says_so_and_has_no_Forget_button()
    {
        using var site = new MockSite(configure: false);
        var html = Part(site).Render("", new Dictionary<MediaService, ServiceHealth>(), null);
        Assert.Contains("Not set up", html);
        Assert.DoesNotContain("Forget</button>", html);
        Assert.Contains("Paste the key here", html);
    }

    [Fact]
    public void The_status_line_follows_what_the_service_said()
    {
        using var site = new MockSite();
        var part = Part(site);
        var html = part.Render("", new Dictionary<MediaService, ServiceHealth> { [MediaService.Radarr] = ServiceHealth.KeyRejected, [MediaService.Sonarr] = ServiceHealth.CantReach, [MediaService.Qbittorrent] = ServiceHealth.KeyRejected }, null);
        Assert.Contains("Key not accepted", html);
        Assert.Contains("Can&#39;t reach", html.Replace("Can't reach", "Can&#39;t reach"));
        Assert.Contains("Login not accepted", html);
    }

    [Fact]
    public void A_test_result_shows_in_its_own_card_in_plain_words_and_keeps_what_was_typed()
    {
        using var site = new MockSite();
        var typed = Form(("url", "http://typed.test:1"), ("key", "TYPEDSECRETVALUE"));
        var html = Part(site).Render("", new Dictionary<MediaService, ServiceHealth>(), (MediaService.Radarr, false, "The API key was not accepted."), typed);
        Assert.Contains("The API key was not accepted.", html);
        Assert.Contains("http://typed.test:1", html);
        Assert.DoesNotContain("TYPEDSECRETVALUE", html);
    }

    [Fact]
    public void Typed_details_are_checked_and_a_blank_key_keeps_the_saved_one()
    {
        using var site = new MockSite();
        var part = Part(site);
        var (c, problem, _) = part.Typed(MediaService.Radarr, Form(("url", "http://new.test:7878/radarr/"), ("key", "")));
        Assert.Null(problem);
        Assert.Equal("http://new.test:7878/radarr", c!.Url);
        Assert.Equal(MockSite.KeyFor(MediaService.Radarr), c.Key);
        var (typed, _, _) = part.Typed(MediaService.Radarr, Form(("url", "http://new.test:7878"), ("key", "brandnewkey")));
        Assert.Equal("brandnewkey", typed!.Key);
        var (none, bad, _) = part.Typed(MediaService.Radarr, Form(("url", "nonsense"), ("key", "x")));
        Assert.Null(none);
        Assert.Equal(MediaInput.UrlMessage, bad);
        var (spaced, spaceProblem, _) = part.Typed(MediaService.Radarr, Form(("url", "http://a.test"), ("key", "a b")));
        Assert.Null(spaced);
        Assert.Contains("no spaces", spaceProblem);
    }

    [Fact]
    public void Without_a_saved_key_a_blank_box_asks_for_one()
    {
        using var site = new MockSite(configure: false);
        var (c, problem, _) = Part(site).Typed(MediaService.Sonarr, Form(("url", "http://s.test:8989"), ("key", "")));
        Assert.Null(c);
        Assert.Equal(MediaInput.KeyMessage, problem);
        var (q, qProblem, _) = Part(site).Typed(MediaService.Qbittorrent, Form(("url", "http://q.test:8081"), ("username", "me"), ("password", "")));
        Assert.Null(q);
        Assert.Equal(MediaInput.PasswordMessage, qProblem);
    }

    [Fact]
    public void qBittorrent_needs_a_user_name_and_a_blank_password_keeps_the_saved_one()
    {
        using var site = new MockSite();
        var part = Part(site);
        var (none, problem, _) = part.Typed(MediaService.Qbittorrent, Form(("url", "http://q.test:8081"), ("username", "  "), ("password", "x")));
        Assert.Null(none);
        Assert.Equal(MediaInput.UserMessage, problem);
        var (kept, _, _) = part.Typed(MediaService.Qbittorrent, Form(("url", "http://q.test:8081"), ("username", "someone"), ("password", "")));
        Assert.Equal("someone", kept!.User);
        Assert.Equal(MockSite.QbPass, kept.Password);
    }

    [Fact]
    public void Seerr_options_come_from_the_card_and_the_poster_address_is_checked()
    {
        using var site = new MockSite();
        var part = Part(site);
        var (_, _, options) = part.Typed(MediaService.Seerr, Form(("url", "http://s.test:5055"), ("key", ""), ("tvSeasons", "ask"), ("allowRequests", "on"), ("imageBase", "http://img.test/t/p/w342")));
        Assert.Equal(new SeerrOptions(true, true, "http://img.test/t/p/w342"), options);
        var (_, _, off) = part.Typed(MediaService.Seerr, Form(("url", "http://s.test:5055"), ("key", ""), ("tvSeasons", "all")));
        Assert.Equal(new SeerrOptions(false, false, null), off);
        var (bad, problem, _) = part.Typed(MediaService.Seerr, Form(("url", "http://s.test:5055"), ("key", ""), ("imageBase", "nonsense")));
        Assert.Null(bad);
        Assert.Equal(MediaInput.ImageBaseMessage, problem);
    }

    [Fact]
    public async Task Test_connection_says_what_it_found_for_every_service()
    {
        using var site = new MockSite();
        foreach (var s in MediaServices.All)
        {
            var typed = s == MediaService.Qbittorrent ? new MediaConnection(s, MockSite.Urls[s], null, MockSite.QbUser, MockSite.QbPass) : new MediaConnection(s, MockSite.Urls[s], MockSite.KeyFor(s));
            var (ok, message) = await site.Hub.TestAsync(typed);
            Assert.True(ok, s + ": " + message);
            Assert.StartsWith("Connected to " + MediaServices.Name(s), message);
        }

        var radarr = await site.Hub.TestAsync(new MediaConnection(MediaService.Radarr, MockSite.Urls[MediaService.Radarr], "wrong"));
        Assert.Equal((false, "The API key was not accepted."), radarr);
        var qb = await site.Hub.TestAsync(new MediaConnection(MediaService.Qbittorrent, MockSite.Urls[MediaService.Qbittorrent], null, MockSite.QbUser, "wrong"));
        Assert.Equal((false, "The username or password was not accepted."), qb);
        site.Down(MediaService.Sonarr);
        var sonarr = await site.Hub.TestAsync(new MediaConnection(MediaService.Sonarr, MockSite.Urls[MediaService.Sonarr], MockSite.KeyFor(MediaService.Sonarr)));
        Assert.Equal((false, "Can't reach that address."), sonarr);
    }

    [Fact]
    public async Task Test_connection_tests_what_was_typed_without_saving_it()
    {
        using var site = new MockSite();
        var before = site.Host.Files.Load(MediaService.Radarr)!;
        await site.Hub.TestAsync(new MediaConnection(MediaService.Radarr, "http://other.test:1", "something"));
        Assert.Equal(before, site.Host.Files.Load(MediaService.Radarr));
    }

    [Theory]
    [InlineData("/media/radarr/test")]
    [InlineData("/media/qbittorrent/save")]
    [InlineData("/media/seerr/forget")]
    public void Form_posts_of_this_part_go_back_to_its_page_when_they_expire(string path)
    {
        using var site = new MockSite();
        Assert.Equal("/media", Part(site).PageForPost(path));
    }

    [Theory]
    [InlineData("/media/nothing/test")]
    [InlineData("/media/radarr/delete")]
    [InlineData("/media")]
    [InlineData("/home-assistant/test")]
    public void Other_paths_are_not_this_part_s(string path)
    {
        using var site = new MockSite();
        Assert.Null(Part(site).PageForPost(path));
    }

    [Fact]
    public void The_part_brings_one_Settings_tile_and_belongs_to_media()
    {
        using var site = new MockSite();
        var part = Part(site);
        Assert.Equal("media", part.AppId);
        Assert.Equal("Media", part.Name);
        Assert.Equal(["/media"], part.Routes);
        var tile = Assert.Single(part.Tiles);
        Assert.Equal("/media", tile.Tile.Href);
    }
}

public class MediaPosterTests
{
    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new InvalidOperationException("the disk copy should have been used");
    }

    private static async Task<(byte[], string)?> Get(MockSite site, PosterRef poster)
    {
        var url = site.Hub.Posters.Register(poster)!;
        return await site.Hub.Posters.GetAsync(url[(url.LastIndexOf('/') + 1)..], default);
    }

    [Fact]
    public async Task A_listed_poster_is_fetched_from_its_service_with_the_key_added_by_the_launcher()
    {
        using var site = new MockSite();
        var got = await Get(site, new PosterRef(MediaService.Radarr, "/api/v3/mediacover/11/poster-250.jpg"));
        Assert.NotNull(got);
        Assert.Equal("image/png", got!.Value.Item2);
        Assert.Equal(MockSite.Png, got.Value.Item1);
        Assert.Contains("radarr GET /api/v3/mediacover/11/poster-250.jpg", site.Log);
    }

    [Fact]
    public async Task It_is_not_an_open_proxy_only_posters_that_were_listed_are_served()
    {
        using var site = new MockSite();
        Assert.Null(await site.Hub.Posters.GetAsync("0123456789abcdef", default));
        Assert.Null(await site.Hub.Posters.GetAsync("../../etc/passwd", default));
        Assert.Null(await site.Hub.Posters.GetAsync("", default));
        Assert.Empty(site.Log);
        Assert.Null(site.Hub.Posters.Register(new PosterRef(MediaService.Radarr, "http://evil.test/x.jpg")));
        Assert.Null(site.Hub.Posters.Register(new PosterRef(MediaService.Radarr, "/api/../../admin")));
        Assert.Null(site.Hub.Posters.Register(null));
        Assert.Equal(0, site.Hub.Posters.KnownCount);
    }

    [Fact]
    public async Task A_second_ask_comes_from_memory_and_a_new_launcher_reads_the_disk_copy()
    {
        using var site = new MockSite();
        var poster = new PosterRef(MediaService.Sonarr, "/api/v3/mediacover/2/poster-250.jpg");
        await Get(site, poster);
        await Get(site, poster);
        Assert.Single(site.LogFor(MediaService.Sonarr));
        Assert.True(Directory.GetFiles(Path.Combine(site.Dir, "media", "cache", "posters")).Length == 1);
        var again = new MediaHost(site.Dir, () => true, site.Clock, _ => new NoNetwork());
        var url = again.Hub.Posters.Register(poster)!;
        Assert.NotNull(await again.Hub.Posters.GetAsync(url[(url.LastIndexOf('/') + 1)..], default));
    }

    [Fact]
    public async Task Seerr_posters_come_from_the_picture_address_and_never_carry_the_key()
    {
        using var site = new MockSite();
        site.Host.Files.SaveSeerrOptions(new SeerrOptions(false, true, "http://seerr.test:5055/t/p/w342"));
        var got = await Get(site, new PosterRef(MediaService.Seerr, "/matrix.jpg", true));
        Assert.NotNull(got);
        Assert.Contains("seerr GET /t/p/w342/matrix.jpg", site.Log);
        Assert.False(site.ImageHadKey);
    }

    [Fact]
    public async Task Something_that_is_not_a_picture_is_never_served_and_a_dead_service_gives_nothing()
    {
        using var site = new MockSite();
        site.Down(MediaService.Lidarr);
        Assert.Null(await Get(site, new PosterRef(MediaService.Lidarr, "/api/v1/mediacover/album/1/cover-250.jpg")));
        Assert.Null(await Get(site, new PosterRef(MediaService.Seerr, "/api/v1/status")));
        Assert.Null(PosterProxy.TypeOf(Encoding.UTF8.GetBytes("<html>login page</html>")));
        Assert.Null(PosterProxy.TypeOf([1, 2, 3]));
        Assert.Equal("image/jpeg", PosterProxy.TypeOf([0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0, 0, 0, 0, 0]));
        Assert.Equal("image/png", PosterProxy.TypeOf(MockSite.Png));
    }

    [Fact]
    public async Task The_disk_cache_removes_the_oldest_pictures_first_when_it_is_over_its_limit()
    {
        using var site = new MockSite();
        var dir = Path.Combine(site.Dir, "media", "cache", "posters");
        Directory.CreateDirectory(dir);
        for (var i = 0; i < 5; i++)
        {
            var file = Path.Combine(dir, i.ToString("x16"));
            await File.WriteAllBytesAsync(file, new byte[1000]);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-10 + i));
        }

        site.Hub.Posters.Prune(2500);
        var left = Directory.GetFiles(dir).Select(Path.GetFileName).Order().ToArray();
        Assert.Equal([3.ToString("x16"), 4.ToString("x16")], left);
        Assert.True(site.Hub.Posters.DiskBytes() <= 2500);
        Assert.Equal(200L * 1024 * 1024, PosterProxy.MaxDiskBytes);
    }

    [Theory]
    [InlineData("0123456789abcdef", true)]
    [InlineData("0123456789ABCDEF", false)]
    [InlineData("0123456789abcde", false)]
    [InlineData("../123456789abcd", false)]
    public void Poster_ids_are_sixteen_lowercase_hex_digits(string id, bool valid) => Assert.Equal(valid, PosterProxy.ValidId(id));
}

public class MediaQrTests
{
    [Fact]
    public void A_code_for_an_address_has_the_three_finder_squares_and_the_timing_lines()
    {
        var code = QrCode.Encode("http://192.168.1.50")!;
        var n = code.GetLength(0);
        Assert.Equal(25, n); // version 2 holds this address at level M
        foreach (var (x, y) in new[] { (0, 0), (n - 7, 0), (0, n - 7) })
        {
            for (var d = 0; d < 7; d++)
            {
                Assert.True(code[y, x + d] && code[y + 6, x + d] && code[y + d, x] && code[y + d, x + 6]);
            }

            Assert.True(code[y + 3, x + 3]);
            Assert.False(code[y + 1, x + 1]);
        }

        for (var i = 8; i < n - 8; i++)
        {
            Assert.Equal(i % 2 == 0, code[6, i]);
            Assert.Equal(i % 2 == 0, code[i, 6]);
        }

        Assert.True(code[n - 8, 8]); // the one fixed dark square
    }

    [Fact]
    public void The_same_text_gives_the_same_code_and_longer_text_gives_a_bigger_one()
    {
        Assert.Equal(QrCode.ToSvg(QrCode.Encode("http://a.test")!), QrCode.ToSvg(QrCode.Encode("http://a.test")!));
        Assert.True(QrCode.Encode(new string('a', 150))!.GetLength(0) > QrCode.Encode("a")!.GetLength(0));
        Assert.Null(QrCode.Encode(new string('a', 400)));
    }

    [Fact]
    public void The_drawing_is_an_SVG_with_a_quiet_border()
    {
        var svg = QrCode.ToSvg(QrCode.Encode("http://couchbox.local")!);
        Assert.StartsWith("<svg", svg);
        Assert.Contains("viewBox=\"0 0 ", svg);
        Assert.Contains("fill=\"#fff\"", svg);
    }

    [Fact]
    public void A_known_code_matches_the_reference_picture_that_a_phone_camera_decoded()
    {
        var code = QrCode.Encode("http://192.168.1.50")!;
        var rows = Enumerable.Range(0, code.GetLength(0)).Select(y => new string(Enumerable.Range(0, code.GetLength(0)).Select(x => code[y, x] ? '#' : '.').ToArray())).ToArray();
        Assert.Equal(QrGolden.Rows, rows);
    }
}

internal static class QrGolden
{
    // The picture of http://192.168.1.50 (level M), checked by decoding it with a QR reader.
    public static readonly string[] Rows =
    [
        "#######.##...#.#..#######",
        "#.....#......#....#.....#",
        "#.###.#..#....#...#.###.#",
        "#.###.#.##..##..#.#.###.#",
        "#.###.#.#....#.#..#.###.#",
        "#.....#.###.###.#.#.....#",
        "#######.#.#.#.#.#.#######",
        "........#.###..##........",
        "#...#.###.#..##.######..#",
        ".##.##...#.##.##.#.###.#.",
        ".##.#.##....######.#.##..",
        "####.#.#.##..#...##.#.##.",
        "..###.#..#.###.#..#..####",
        "##.###..#.#..###...##..#.",
        "....#.#........##.##.##..",
        "..####.#.#..#.#####..###.",
        "##.#..######.##########..",
        "........###.#..##...#.#..",
        "#######.#..####.#.#.##...",
        "#.....#..#.#.#.##...###.#",
        "#.###.#.#.#.##..#####.#.#",
        "#.###.#..#...##.#.#..####",
        "#.###.#...#.....#.#....#.",
        "#.....#..#..#.#..#.#####.",
        "#######.####.##..##...###",
    ];
}
