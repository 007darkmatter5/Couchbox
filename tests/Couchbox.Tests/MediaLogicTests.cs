using Couchbox.Apps.Media;
using Xunit;

namespace Couchbox.Tests;

public class MediaTabTests
{
    private static MediaService[] Set(params MediaService[] s) => s;

    [Fact]
    public void Nothing_set_up_shows_no_tabs_and_no_opening_tab()
    {
        Assert.Empty(MediaLogic.VisibleTabs([]));
        Assert.Null(MediaLogic.OpeningTab([]));
    }

    [Fact]
    public void Only_Seerr_shows_only_Discover()
    {
        Assert.Equal([MediaTab.Discover], MediaLogic.VisibleTabs(Set(MediaService.Seerr)));
        Assert.Equal(MediaTab.Discover, MediaLogic.OpeningTab(Set(MediaService.Seerr)));
    }

    [Theory]
    [InlineData(MediaService.Radarr)]
    [InlineData(MediaService.Sonarr)]
    [InlineData(MediaService.Lidarr)]
    public void Any_arr_shows_the_four_arr_tabs_and_opens_on_Coming_soon(MediaService arr)
    {
        Assert.Equal([MediaTab.ComingSoon, MediaTab.Downloading, MediaTab.Recent, MediaTab.Missing], MediaLogic.VisibleTabs(Set(arr)));
        Assert.Equal(MediaTab.ComingSoon, MediaLogic.OpeningTab(Set(arr)));
    }

    [Theory]
    [InlineData(MediaService.Sabnzbd)]
    [InlineData(MediaService.Qbittorrent)]
    public void A_download_client_alone_shows_only_Downloading_and_opens_there(MediaService client)
    {
        Assert.Equal([MediaTab.Downloading], MediaLogic.VisibleTabs(Set(client)));
        Assert.Equal(MediaTab.Downloading, MediaLogic.OpeningTab(Set(client)));
    }

    [Fact]
    public void Seerr_with_an_arr_opens_on_Discover_with_all_five_tabs_in_order()
    {
        var all = MediaServices.All;
        Assert.Equal([MediaTab.Discover, MediaTab.ComingSoon, MediaTab.Downloading, MediaTab.Recent, MediaTab.Missing], MediaLogic.VisibleTabs(all));
        Assert.Equal(MediaTab.Discover, MediaLogic.OpeningTab(all));
        Assert.Equal(MediaTab.Discover, MediaLogic.OpeningTab(Set(MediaService.Seerr, MediaService.Radarr)));
    }

    [Fact]
    public void Tab_names_are_plain_words()
    {
        Assert.Equal(["Discover", "Coming soon", "Downloading", "Recently added", "Missing"], MediaLogic.AllTabs.Select(MediaLogic.TabName).ToArray());
    }
}

public class MediaCalendarTests
{
    private static MediaItem Item(string title, DateTimeOffset? date, MediaKind kind = MediaKind.Movie) =>
        new(MediaService.Radarr, kind, "k:" + title, title, null, null, null, null, null, date, false, null);

    private static readonly DateTimeOffset Now = new(2026, 12, 21, 21, 30, 0, TimeSpan.Zero); // Mon Dec 21, 3:30 PM Central

    [Fact]
    public void Items_fall_into_today_this_week_next_week_and_later()
    {
        var items = new[]
        {
            Item("later", new DateTimeOffset(2027, 1, 12, 0, 0, 0, TimeSpan.Zero)),
            Item("next", new DateTimeOffset(2026, 12, 29, 0, 0, 0, TimeSpan.Zero)),
            Item("today", new DateTimeOffset(2026, 12, 21, 0, 0, 0, TimeSpan.Zero)),
            Item("week", new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero)),
        };
        var groups = MediaLogic.GroupCalendar(items, Now, MediaClock.Central);
        Assert.Equal(["Today", "This week", "Next week", "Later"], groups.Select(g => g.Heading).ToArray());
        Assert.Equal(["today", "week", "next", "later"], groups.SelectMany(g => g.Items).Select(i => i.Title).ToArray());
    }

    [Fact]
    public void Week_edges_follow_a_Monday_start_and_empty_groups_are_left_out()
    {
        var items = new[]
        {
            Item("sunday", new DateTimeOffset(2026, 12, 27, 0, 0, 0, TimeSpan.Zero)),
            Item("monday", new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero)),
            Item("next-sunday", new DateTimeOffset(2027, 1, 3, 0, 0, 0, TimeSpan.Zero)),
            Item("next-monday", new DateTimeOffset(2027, 1, 4, 0, 0, 0, TimeSpan.Zero)),
        };
        var groups = MediaLogic.GroupCalendar(items, Now, MediaClock.Central);
        Assert.Equal(["This week", "Next week", "Later"], groups.Select(g => g.Heading).ToArray());
        Assert.Equal(["sunday"], groups[0].Items.Select(i => i.Title).ToArray());
        Assert.Equal(["monday", "next-sunday"], groups[1].Items.Select(i => i.Title).ToArray());
        Assert.Equal(["next-monday"], groups[2].Items.Select(i => i.Title).ToArray());
    }

    [Fact]
    public void Only_the_next_30_days_are_shown_and_undated_or_past_items_are_dropped()
    {
        var items = new[]
        {
            Item("day30", new DateTimeOffset(2027, 1, 20, 0, 0, 0, TimeSpan.Zero)),
            Item("day31", new DateTimeOffset(2027, 1, 21, 0, 0, 0, TimeSpan.Zero)),
            Item("yesterday", new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero)),
            Item("undated", null),
        };
        var shown = MediaLogic.GroupCalendar(items, Now, MediaClock.Central).SelectMany(g => g.Items).Select(i => i.Title).ToArray();
        Assert.Equal(["day30"], shown);
    }

    [Fact]
    public void An_episode_that_airs_at_night_UTC_is_on_the_box_s_own_day_but_a_release_date_is_not_shifted()
    {
        var episode = Item("show", new DateTimeOffset(2026, 12, 22, 2, 0, 0, TimeSpan.Zero), MediaKind.Show); // 8 PM Monday, Central
        var movie = Item("movie", new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero)); // a release date: Tuesday
        Assert.Equal(new DateOnly(2026, 12, 21), MediaLogic.DayOf(episode.Date!.Value, MediaClock.Central));
        Assert.Equal(new DateOnly(2026, 12, 22), MediaLogic.DayOf(movie.Date!.Value, MediaClock.Central));
        var groups = MediaLogic.GroupCalendar([episode, movie], Now, MediaClock.Central);
        Assert.Equal(["show"], groups[0].Items.Select(i => i.Title).ToArray());
        Assert.Equal("Today · 8:00 PM", MediaLogic.DateText(episode, Now, MediaClock.Central));
        Assert.Equal("Tomorrow", MediaLogic.DateText(movie, Now, MediaClock.Central));
    }

    [Fact]
    public void Items_on_one_day_are_ordered_by_time_then_title()
    {
        var day = new DateTimeOffset(2026, 12, 23, 20, 0, 0, TimeSpan.Zero);
        var items = new[] { Item("b", day), Item("a", day), Item("early", day.AddHours(-3)) };
        Assert.Equal(["early", "a", "b"], MediaLogic.GroupCalendar(items, Now, MediaClock.Central).Single().Items.Select(i => i.Title).ToArray());
    }

    [Theory]
    [InlineData(30, "Just now")]
    [InlineData(5 * 60, "5 minutes ago")]
    [InlineData(60 * 60 + 60, "1 hour ago")]
    [InlineData(2 * 3600, "2 hours ago")]
    public void Relative_times_for_recently_added(int secondsAgo, string expected)
    {
        Assert.Equal(expected, MediaLogic.Ago(Now.AddSeconds(-secondsAgo), Now, MediaClock.Central));
    }

    [Fact]
    public void Older_additions_say_yesterday_days_and_a_date()
    {
        Assert.Equal("Yesterday", MediaLogic.Ago(Now.AddDays(-1), Now, MediaClock.Central));
        Assert.Equal("3 days ago", MediaLogic.Ago(Now.AddDays(-3), Now, MediaClock.Central));
        Assert.Equal("Last week", MediaLogic.Ago(Now.AddDays(-8), Now, MediaClock.Central));
        Assert.Equal("Nov 1", MediaLogic.Ago(new DateTimeOffset(2026, 11, 1, 18, 0, 0, TimeSpan.Zero), Now, MediaClock.Central));
    }
}

public class MediaQueueTests
{
    private static DownloadItem D(string id, string name, MediaService source, double percent = 10, string status = "Downloading", long? speed = null, string? protocol = null, string? poster = null) =>
        new("k:" + id + name, id, name, null, percent, speed, null, status, source, poster is null ? null : new PosterRef(MediaService.Radarr, poster), null) { Protocol = protocol };

    private static QueueView View(long total, params DownloadItem[] items) => new(items, total, true);

    [Fact]
    public void The_same_download_in_a_client_and_an_arr_is_shown_once_with_the_arr_s_name_and_poster()
    {
        var sab = View(1000, D("nzo-1", "Raw.Name.1080p", MediaService.Sabnzbd, 40, speed: 1000));
        var arr = new[] { D("NZO-1", "Nice Movie", MediaService.Radarr, 40, protocol: "usenet", poster: "/p.jpg") };
        var merged = MediaLogic.MergeQueues(sab, null, arr);
        var item = Assert.Single(merged.Items);
        Assert.Equal("Nice Movie", item.Name);
        Assert.Equal("/p.jpg", item.Poster!.Path);
        Assert.Equal(40, item.Percent);
        Assert.Equal(1000, item.BytesPerSecond);
        Assert.Equal(MediaService.Sabnzbd, item.Source);
    }

    [Fact]
    public void Download_ids_match_without_regard_to_case_and_a_duplicate_inside_the_clients_is_dropped()
    {
        var qb = View(0, D("abc", "A", MediaService.Qbittorrent), D("ABC", "A again", MediaService.Qbittorrent));
        Assert.Single(MediaLogic.MergeQueues(null, qb, []).Items);
    }

    [Fact]
    public void Without_download_clients_the_arr_queues_stand_in()
    {
        var arr = new[] { D("x", "Movie", MediaService.Radarr, 30, protocol: "usenet"), D("y", "Show", MediaService.Sonarr, 60, protocol: "torrent") };
        var merged = MediaLogic.MergeQueues(null, null, arr);
        Assert.Equal(["Show", "Movie"], merged.Items.Select(i => i.Name).ToArray());
        Assert.False(merged.SpeedKnown);
    }

    [Fact]
    public void An_arr_item_the_working_client_does_not_list_is_left_out_but_importing_ones_stay()
    {
        var sab = View(500, D("nzo-1", "Listed", MediaService.Sabnzbd));
        var arr = new[]
        {
            D("gone", "Not in client", MediaService.Radarr, 5, protocol: "usenet"),
            D("imp", "Importing now", MediaService.Radarr, 100, status: "Importing", protocol: "usenet"),
            D("tor", "Torrent without client", MediaService.Sonarr, 5, protocol: "torrent"),
        };
        var names = MediaLogic.MergeQueues(sab, null, arr).Items.Select(i => i.Name).ToArray();
        Assert.Contains("Listed", names);
        Assert.Contains("Importing now", names);
        Assert.Contains("Torrent without client", names);
        Assert.DoesNotContain("Not in client", names);
    }

    [Fact]
    public void Total_speed_is_the_clients_sum_and_rows_are_ordered_by_status_then_progress()
    {
        var sab = View(1_000_000, D("1", "q", MediaService.Sabnzbd, 90, "Queued"), D("2", "run-low", MediaService.Sabnzbd, 10), D("3", "pause", MediaService.Sabnzbd, 99, "Paused"));
        var qb = View(500_000, D("4", "run-high", MediaService.Qbittorrent, 70), D("5", "stuck", MediaService.Qbittorrent, 20, "Stuck"));
        var merged = MediaLogic.MergeQueues(sab, qb, []);
        Assert.Equal(1_500_000, merged.TotalBytesPerSecond);
        Assert.Equal(["run-high", "run-low", "q", "stuck", "pause"], merged.Items.Select(i => i.Name).ToArray());
    }

    [Theory]
    [InlineData(500, "0 KB/s")]
    [InlineData(2048, "2 KB/s")]
    [InlineData(1572864, "1.5 MB/s")]
    [InlineData(47185920, "45 MB/s")]
    public void Speeds_read_in_kilobytes_or_megabytes(long bps, string expected) => Assert.Equal(expected, MediaLogic.Speed(bps));

    [Fact]
    public void Time_left_reads_in_plain_words()
    {
        Assert.Equal("", MediaLogic.Eta(null));
        Assert.Equal("Less than a minute left", MediaLogic.Eta(TimeSpan.FromSeconds(20)));
        Assert.Equal("12 min left", MediaLogic.Eta(TimeSpan.FromMinutes(12.5)));
        Assert.Equal("1 h 5 min left", MediaLogic.Eta(TimeSpan.FromMinutes(65)));
        Assert.Equal("2 d 3 h left", MediaLogic.Eta(TimeSpan.FromHours(51)));
    }
}

public class MediaMissingTests
{
    private static MediaItem I(MediaKind kind, string title) => new(MediaService.Radarr, kind, "k:" + title, title, null, null, null, null, null, null, false, null);

    private static readonly MediaItem[] All = [I(MediaKind.Movie, "m1"), I(MediaKind.Show, "s1"), I(MediaKind.Music, "a1"), I(MediaKind.Movie, "m2")];

    [Fact]
    public void Filters_pick_one_kind_or_everything()
    {
        Assert.Equal(["m1", "s1", "a1", "m2"], MediaLogic.ApplyFilter(All, MissingFilter.All).Select(i => i.Title).ToArray());
        Assert.Equal(["m1", "m2"], MediaLogic.ApplyFilter(All, MissingFilter.Movies).Select(i => i.Title).ToArray());
        Assert.Equal(["s1"], MediaLogic.ApplyFilter(All, MissingFilter.Tv).Select(i => i.Title).ToArray());
        Assert.Equal(["a1"], MediaLogic.ApplyFilter(All, MissingFilter.Music).Select(i => i.Title).ToArray());
    }

    [Fact]
    public void Chips_show_only_the_kinds_whose_service_is_set_up_and_none_when_there_is_just_one()
    {
        Assert.Equal([MissingFilter.All, MissingFilter.Movies, MissingFilter.Tv, MissingFilter.Music], MediaLogic.FilterChips([MediaService.Radarr, MediaService.Sonarr, MediaService.Lidarr]));
        Assert.Equal([MissingFilter.All, MissingFilter.Movies, MissingFilter.Music], MediaLogic.FilterChips([MediaService.Radarr, MediaService.Lidarr, MediaService.Seerr]));
        Assert.Equal([MissingFilter.All], MediaLogic.FilterChips([MediaService.Sonarr]));
    }

    [Fact]
    public async Task The_missing_tab_has_chips_that_filter_and_stay_read_only()
    {
        using var site = new MockSite();
        using var vm = new MediaViewModel(site.Hub, null, site.Clock);
        await vm.Work;
        vm.SetTab(MediaTab.Missing);
        await vm.Work;
        Assert.Equal(LineStyle.Chips, vm.Lines[0].Style);
        Assert.Equal(["All", "Movies", "TV", "Music"], vm.Lines[0].Tiles.Select(t => t.Title).ToArray());
        Assert.Equal(3, vm.Lines.Skip(1).SelectMany(l => l.Tiles).Count());
        vm.Handle(Couchbox.Launcher.Focus.NavCommand.Down); // into the page
        vm.Handle(Couchbox.Launcher.Focus.NavCommand.Right); // Movies
        vm.Handle(Couchbox.Launcher.Focus.NavCommand.Select);
        Assert.Equal(MissingFilter.Movies, vm.Filter);
        Assert.Equal(["Lost Movie"], vm.Lines.Skip(1).SelectMany(l => l.Tiles).Select(t => t.Title).ToArray());
        Assert.All(site.Log, l => Assert.Contains(" GET ", l.Replace("qbittorrent POST /api/v2/auth/login", " GET ")));
    }
}
