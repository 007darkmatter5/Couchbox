using Couchbox.Apps.Media;
using Couchbox.Launcher.Focus;
using System.Net.Http;
using Xunit;

namespace Couchbox.Tests;

public class MediaScreenTests
{
    private static async Task<MediaViewModel> Open(MockSite site, Func<IReadOnlyList<string>>? web = null)
    {
        var vm = new MediaViewModel(site.Hub, web, site.Clock);
        await vm.Work;
        return vm;
    }

    private static void Press(MediaViewModel vm, params NavCommand[] keys)
    {
        foreach (var k in keys)
        {
            vm.Handle(k);
        }
    }

    private static MockSite Only(params MediaService[] services)
    {
        var site = new MockSite(configure: false);
        foreach (var s in services)
        {
            site.Configure(s);
        }

        return site;
    }

    // ---- tabs and the opening tab ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task It_opens_on_Discover_when_Seerr_is_set_up()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        Assert.Equal(MediaTab.Discover, vm.Tab);
        Assert.Equal([MediaTab.Discover, MediaTab.ComingSoon, MediaTab.Downloading, MediaTab.Recent, MediaTab.Missing], vm.Tabs);
    }

    [Fact]
    public async Task It_opens_on_Coming_soon_without_Seerr_and_shows_only_the_tabs_that_have_a_service()
    {
        using var site = Only(MediaService.Radarr, MediaService.Sabnzbd);
        using var vm = await Open(site);
        Assert.Equal(MediaTab.ComingSoon, vm.Tab);
        Assert.DoesNotContain(MediaTab.Discover, vm.Tabs);
    }

    [Fact]
    public async Task With_nothing_connected_it_shows_the_connect_card_and_OK_opens_settings()
    {
        using var site = new MockSite(configure: false);
        using var vm = await Open(site, () => ["http://couchbox.local", "http://192.168.1.50"]);
        Assert.True(vm.NotSetUp);
        Assert.Null(vm.Tab);
        Assert.Empty(vm.Tabs);
        var asked = 0;
        vm.SettingsRequested += () => asked++;
        Assert.True(vm.Handle(NavCommand.Select));
        Assert.Equal(1, asked);
        Assert.False(vm.Handle(NavCommand.Back));
        Assert.Equal(["http://couchbox.local", "http://192.168.1.50"], vm.WebAddresses);
        Assert.Empty(site.Log);
    }

    [Fact]
    public async Task Left_and_Right_on_the_tab_bar_and_LB_RB_switch_tabs_and_stop_at_the_ends()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        Press(vm, NavCommand.Right);
        await vm.Work;
        Assert.Equal(MediaTab.ComingSoon, vm.Tab);
        Press(vm, NavCommand.PageNext);
        await vm.Work;
        Assert.Equal(MediaTab.Downloading, vm.Tab);
        Press(vm, NavCommand.PagePrevious, NavCommand.PagePrevious, NavCommand.PagePrevious);
        await vm.Work;
        Assert.Equal(MediaTab.Discover, vm.Tab);
        for (var i = 0; i < 10; i++)
        {
            Press(vm, NavCommand.PageNext);
        }

        Assert.Equal(MediaTab.Missing, vm.Tab);
    }

    [Fact]
    public async Task The_gear_is_after_the_last_tab_and_opens_settings()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        var asked = 0;
        vm.SettingsRequested += () => asked++;
        for (var i = 0; i < 9; i++)
        {
            Press(vm, NavCommand.Right);
        }

        Assert.Equal(vm.GearIndex, vm.TopIndex);
        Press(vm, NavCommand.Select);
        Assert.Equal(1, asked);
    }

    // ---- Back and Home -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Back_closes_the_detail_then_goes_to_the_tab_bar_then_leaves_for_Couchbox_Home()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        Press(vm, NavCommand.Down, NavCommand.Down, NavCommand.Select);
        Assert.Equal(MediaMode.Detail, vm.Mode);
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(MediaMode.Browse, vm.Mode);
        Assert.Equal(MediaZone.Body, vm.Zone);
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(MediaZone.Top, vm.Zone);
        Assert.False(vm.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task Home_and_the_Guide_key_are_never_used_by_the_page_so_the_launcher_goes_Home()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        foreach (var where in new Action[] { () => { }, () => Press(vm, NavCommand.Down, NavCommand.Down), () => Press(vm, NavCommand.Select) })
        {
            where();
            Assert.False(vm.Handle(NavCommand.Home));
            Assert.False(vm.Handle(NavCommand.OpenSettings));
        }
    }

    [Fact]
    public async Task Back_from_every_tab_ends_at_Home()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        foreach (var tab in vm.Tabs)
        {
            vm.SetTab(tab);
            await vm.Work;
            Press(vm, NavCommand.Down);
            Assert.True(vm.Handle(NavCommand.Back), tab.ToString());
            Assert.False(vm.Handle(NavCommand.Back), tab.ToString());
        }
    }

    [Fact]
    public async Task Close_stops_refreshing_and_closes_anything_open()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        vm.SetTab(MediaTab.Downloading);
        await vm.Work;
        Assert.True(vm.PollingActive);
        vm.Close();
        Assert.False(vm.PollingActive);
        Assert.Empty(site.Clock.Live);
    }

    // ---- Discover ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Discover_has_a_Search_button_then_Trending_Popular_movies_and_Popular_TV_with_badges_and_no_adult_titles()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        Assert.Equal([null, "Trending", "Popular movies", "Popular TV"], vm.Lines.Select(l => l.Heading).ToArray());
        Assert.Equal(TileKind.Search, vm.Lines[0].Tiles[0].Kind);
        var trending = vm.Lines[1].Tiles;
        Assert.Equal(["The Matrix", "Game Show", "Requested Movie", "Pending Movie"], trending.Select(t => t.Title).ToArray());
        Assert.Equal(["Available", "Partly available", "Requested", "Pending"], trending.Select(t => t.Badge).ToArray());
        Assert.All(trending.Where(t => t.Title != "Pending Movie"), t => Assert.StartsWith("/media-data/poster/", t.PosterUrl));
        Assert.DoesNotContain(vm.Lines.SelectMany(l => l.Tiles), t => t.Title == "Adult Thing");
        // Everything answered, so there is no offline badge.
        Assert.Empty(vm.Badges);
        Assert.False(vm.AllOffline);
    }

    [Fact]
    public async Task Search_opens_the_on_screen_keyboard_and_shows_the_results_and_Back_steps_out()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        Press(vm, NavCommand.Down, NavCommand.Select);
        Assert.Equal(MediaMode.Keyboard, vm.Mode);
        foreach (var c in "matrix")
        {
            Assert.True(vm.HandleText(c.ToString()));
        }

        var (row, col) = FindKey(vm.Keyboard!, KeyAction.Done);
        vm.ClickKey(row, col);
        await vm.Work;
        Assert.Equal(MediaMode.Browse, vm.Mode);
        Assert.Equal("matrix", vm.SearchQuery);
        Assert.Equal("Results for “matrix”", vm.Lines[1].Heading);
        Assert.Equal(["The Matrix"], vm.Lines.Skip(1).SelectMany(l => l.Tiles).Select(t => t.Title).ToArray());
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Null(vm.SearchQuery);
        Assert.Equal("Trending", vm.Lines[1].Heading);
    }

    private static (int, int) FindKey(KeyboardModel k, KeyAction action)
    {
        for (var r = 0; r < k.Rows.Count; r++)
        {
            for (var c = 0; c < k.Rows[r].Count; c++)
            {
                if (k.Rows[r][c].Action == action)
                {
                    return (r, c);
                }
            }
        }

        throw new InvalidOperationException();
    }

    [Fact]
    public async Task Back_on_the_keyboard_cancels_and_changes_nothing()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        Press(vm, NavCommand.Down, NavCommand.Select);
        vm.HandleText("a");
        Press(vm, NavCommand.Back);
        Assert.Equal(MediaMode.Browse, vm.Mode);
        Assert.Null(vm.SearchQuery);
        Assert.DoesNotContain(site.Log, l => l.Contains("/search"));
    }

    private static async Task OpenDetailOf(MediaViewModel vm, string title)
    {
        for (var l = 0; l < vm.Lines.Count; l++)
        {
            for (var c = 0; c < vm.Lines[l].Tiles.Count; c++)
            {
                if (vm.Lines[l].Tiles[c].Title == title)
                {
                    vm.FocusAndPress(l, c);
                    await vm.Work;
                    return;
                }
            }
        }

        throw new InvalidOperationException(title);
    }

    [Fact]
    public async Task A_movie_detail_has_Request_and_one_press_sends_it_straight_away_and_shows_Requested()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        await OpenDetailOf(vm, "Popular One");
        Assert.Equal(["Request", "Close"], vm.DetailButtons);
        vm.Handle(NavCommand.Select);
        await vm.Work;
        Assert.Equal("{\"mediaType\":\"movie\",\"mediaId\":800}", site.SeerrRequestBody);
        Assert.Equal("Requested", vm.Detail!.Badge);
        Assert.StartsWith("Requested.", vm.Notice);
        Assert.False(vm.NoticeBad);
        Assert.Equal(["Close"], vm.DetailButtons);
        vm.Handle(NavCommand.Back);
        Assert.Contains(vm.Lines.SelectMany(l => l.Tiles), t => t.Title == "Popular One" && t.Badge == "Requested");
    }

    [Fact]
    public async Task A_show_request_with_All_seasons_sends_every_season_in_one_press()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        await OpenDetailOf(vm, "Fresh Show");
        site.SeerrRequestBody = "";
        vm.Handle(NavCommand.Select);
        await vm.Work;
        Assert.Contains("\"seasons\":\"all\"", site.SeerrRequestBody);
        Assert.Equal("Requested", vm.Detail!.Badge);
    }

    [Fact]
    public async Task With_Ask_which_seasons_the_picker_starts_on_All_seasons_and_sends_only_the_picked_ones()
    {
        using var site = new MockSite();
        site.Host.Files.SaveSeerrOptions(new SeerrOptions(true, true, null));
        using var vm = await Open(site);
        await OpenDetailOf(vm, "Game Show");
        Assert.Equal(["Request", "Close"], vm.DetailButtons);
        vm.Handle(NavCommand.Select);
        Assert.Equal(MediaMode.Picker, vm.Mode);
        Assert.Equal(0, vm.PickerIndex);
        Assert.Equal(["All seasons", "Season 1 · 10 episodes", "Season 2 · 10 episodes", "Season 3 · 10 episodes", "Request the seasons I picked"], vm.PickerRows.Select(r => r.Label).ToArray());
        Assert.Equal(["Available", "Requested"], vm.PickerRows.Where(r => r.Badge is not null).Select(r => r.Badge!).ToArray());
        // Season 1 is already available and cannot be picked; season 3 can.
        Press(vm, NavCommand.Down, NavCommand.Select);
        Assert.False(vm.IsPicked(1));
        Press(vm, NavCommand.Down, NavCommand.Down, NavCommand.Select);
        Assert.True(vm.IsPicked(3));
        Press(vm, NavCommand.Down, NavCommand.Select);
        await vm.Work;
        Assert.Equal("{\"mediaType\":\"tv\",\"mediaId\":1399,\"seasons\":[3]}", site.SeerrRequestBody);
        Assert.Equal(MediaMode.Detail, vm.Mode);
    }

    [Fact]
    public async Task The_picker_asks_to_pick_a_season_first_and_OK_on_All_seasons_sends_them_all_and_Back_returns_to_the_detail()
    {
        using var site = new MockSite();
        site.Host.Files.SaveSeerrOptions(new SeerrOptions(true, true, null));
        using var vm = await Open(site);
        await OpenDetailOf(vm, "Game Show");
        Press(vm, NavCommand.Select, NavCommand.Down, NavCommand.Down, NavCommand.Down, NavCommand.Down, NavCommand.Select);
        Assert.Equal("Pick at least one season first.", vm.Notice);
        Assert.Equal(MediaMode.Picker, vm.Mode);
        Assert.Empty(site.SeerrPosts);
        Press(vm, NavCommand.Back);
        Assert.Equal(MediaMode.Detail, vm.Mode);
        Press(vm, NavCommand.Select, NavCommand.Select);
        await vm.Work;
        Assert.Contains("\"seasons\":\"all\"", site.SeerrRequestBody);
        Assert.Single(site.SeerrPosts);
    }

    [Fact]
    public async Task Request_is_hidden_and_nothing_is_ever_sent_when_requests_from_the_TV_are_off()
    {
        using var site = new MockSite();
        site.Host.Files.SaveSeerrOptions(new SeerrOptions(false, false, null));
        using var vm = await Open(site);
        await OpenDetailOf(vm, "Popular One");
        Assert.Equal(["Close"], vm.DetailButtons);
        await vm.SendAsync(new DiscoverItem(800, false, "Popular One", 2025, null, null, null, DiscoverBadge.None, false), null);
        Assert.Empty(site.SeerrPosts);
        Assert.Equal(MediaViewModel.RequestOffText, vm.Notice);
    }

    [Fact]
    public async Task Request_is_hidden_for_titles_that_are_already_available_requested_or_pending()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        foreach (var title in new[] { "The Matrix", "Requested Movie", "Pending Movie" })
        {
            await OpenDetailOf(vm, title);
            Assert.Equal(["Close"], vm.DetailButtons);
            vm.Handle(NavCommand.Back);
        }

        // A show that is only partly there can still ask for more.
        await OpenDetailOf(vm, "Game Show");
        Assert.Equal(["Request", "Close"], vm.DetailButtons);
    }

    [Fact]
    public async Task A_refusal_from_Seerr_is_shown_in_plain_words_and_the_title_is_not_marked_requested()
    {
        using var site = new MockSite();
        site.SeerrRequestHandler = _ => new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden) { Content = new StringContent("{\"message\":\"You have reached your request limit\"}") };
        using var vm = await Open(site);
        await OpenDetailOf(vm, "Popular One");
        vm.Handle(NavCommand.Select);
        await vm.Work;
        Assert.Equal("That request didn't go through. You've reached the request limit for now.", vm.Notice);
        Assert.True(vm.NoticeBad);
        Assert.Null(vm.Detail!.Badge);
    }

    [Fact]
    public async Task The_detail_loads_runtime_seasons_and_overview_from_Seerr()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        await OpenDetailOf(vm, "Game Show");
        Assert.Equal("Seven kingdoms.", vm.Detail!.Overview);
        Assert.Contains("3 seasons", vm.Detail.Facts);
        Assert.Contains("57 min", vm.Detail.Facts);
        Assert.False(vm.Detail.Loading);
    }

    // ---- Coming soon, Recently added, Missing, details -------------------------------------------------------------------------------

    [Fact]
    public async Task Coming_soon_merges_the_three_arrs_under_Today_This_week_Next_week_and_Later_with_labels_and_the_Downloaded_mark()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        vm.SetTab(MediaTab.ComingSoon);
        await vm.Work;
        Assert.Equal(["Today", "This week", "Next week", "Later"], vm.Lines.Where(l => l.Heading is not null).Select(l => l.Heading!).ToArray());
        var tiles = vm.Lines.SelectMany(l => l.Tiles).ToList();
        Assert.Equal(["Today Movie", "Night Show", "Winter Songs", "Midweek Movie", "New Show", "Next Week Movie", "Old Tunes", "Later Movie"], tiles.Select(t => t.Title).ToArray());
        Assert.Equal("TV · Today · 8:00 PM", tiles.Single(t => t.Title == "Night Show").Extra);
        Assert.Equal("Music · Tomorrow", tiles.Single(t => t.Title == "Winter Songs").Extra);
        Assert.Equal("Movies · Today", tiles.Single(t => t.Title == "Today Movie").Extra);
        Assert.True(tiles.Single(t => t.Title == "Midweek Movie").Mark);
        Assert.DoesNotContain(tiles, t => t.Title == "Far Away Movie");
        Assert.All(tiles, t => Assert.All(new[] { t.Kind }, k => Assert.Equal(TileKind.Agenda, k)));
    }

    [Fact]
    public async Task Recently_added_is_a_newest_first_poster_grid_with_how_long_ago()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        vm.SetTab(MediaTab.Recent);
        await vm.Work;
        var tiles = vm.Lines.SelectMany(l => l.Tiles).ToList();
        Assert.Equal(["Night Show", "Fresh Movie", "Winter Songs", "Yesterday Movie"], tiles.Select(t => t.Title).ToArray());
        Assert.Equal("30 minutes ago", tiles[0].Extra);
        Assert.Equal("2 hours ago", tiles[1].Extra);
        Assert.Equal("Yesterday", tiles[3].Extra);
        Assert.All(vm.Lines, l => Assert.Equal(LineStyle.Grid, l.Style));
    }

    [Fact]
    public async Task A_poster_outside_Discover_opens_a_detail_card_and_Back_closes_it()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        vm.SetTab(MediaTab.ComingSoon);
        await vm.Work;
        Press(vm, NavCommand.Down, NavCommand.Select);
        Assert.Equal(MediaMode.Detail, vm.Mode);
        Assert.Equal("Today Movie", vm.Detail!.Title);
        Assert.Contains("Not downloaded yet", vm.Detail.Facts);
        Assert.Equal("Out today.", vm.Detail.Overview);
        Assert.Equal(["Close"], vm.DetailButtons);
        Press(vm, NavCommand.Back);
        Assert.Equal(MediaMode.Browse, vm.Mode);
    }

    // ---- Downloading ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Downloading_shows_total_speed_and_count_and_one_row_per_download_with_progress_speed_and_eta()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        vm.SetTab(MediaTab.Downloading);
        await vm.Work;
        Assert.StartsWith("Downloading at 7.0 MB/s · ", vm.Summary);
        var rows = vm.Lines.Select(l => l.Tiles.Single()).ToList();
        var movie = rows.Single(r => r.Title == "Download Movie");
        Assert.Equal(75, movie.Percent);
        Assert.Equal("4.5 MB/s", movie.Speed);
        Assert.Equal("8 min left", movie.Eta);
        Assert.StartsWith("/media-data/poster/", movie.PosterUrl);
        // The torrent is also in Radarr's queue: shown once, with the nice name.
        Assert.Single(rows, r => r.Title == "Torrent Movie");
        Assert.DoesNotContain(rows, r => r.Title is "Torrent.Movie" or "Download.Movie.2026.1080p");
        Assert.Contains(rows, r => r.Title == "Stalled.Thing" && r.Badge == "Stuck");
        Assert.Contains(rows, r => r.Title == "Night Show" && r.Badge == "Importing");
    }

    [Fact]
    public async Task Downloading_refreshes_every_3_seconds_only_while_it_is_on_screen()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        Assert.False(vm.PollingActive);
        vm.SetTab(MediaTab.Downloading);
        await vm.Work;
        Assert.True(vm.PollingActive);
        Assert.Equal(TimeSpan.FromSeconds(3), vm.PollingEvery);
        var timer = Assert.Single(site.Clock.Live);
        Assert.Equal(TimeSpan.FromSeconds(3), timer.Period);
        site.ClearLog();
        site.Clock.Now = site.Clock.Now.AddSeconds(3);
        timer.Fire();
        await vm.Work;
        Assert.Contains(site.Log, l => l.StartsWith("sabnzbd GET /api"));
        Assert.Contains(site.Log, l => l.StartsWith("qbittorrent GET /api/v2/torrents/info"));
        site.Clock.Now = site.Clock.Now.AddSeconds(3);
        timer.Fire();
        await vm.Work;
        // Leaving the tab stops the refresh and no more calls are made for it.
        vm.SetTab(MediaTab.Recent);
        await vm.Work;
        Assert.False(vm.PollingActive);
        Assert.Empty(site.Clock.Live);
        site.ClearLog();
        vm.Tick();
        await vm.Work;
        Assert.DoesNotContain(site.Log, l => l.Contains("/queue") || l.Contains("mode=queue") || l.Contains("torrents/info"));
    }

    [Fact]
    public async Task With_nothing_in_the_queue_it_says_so_and_only_GET_calls_are_made()
    {
        using var site = Only(MediaService.Radarr);
        using var vm = await Open(site);
        vm.SetTab(MediaTab.Downloading);
        await vm.Work;
        Assert.Equal("Nothing is downloading right now.", vm.EmptyText);
        Assert.DoesNotContain(site.Log, l => !l.Contains(" GET "));
    }

    // ---- offline and key rejected ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task One_service_offline_gives_a_small_badge_and_the_others_still_load()
    {
        using var site = new MockSite();
        site.Down(MediaService.Sonarr);
        using var vm = await Open(site);
        vm.SetTab(MediaTab.ComingSoon);
        await vm.Work;
        Assert.Equal(["Sonarr offline"], vm.Badges.ToArray());
        Assert.False(vm.AllOffline);
        var titles = vm.Lines.SelectMany(l => l.Tiles).Select(t => t.Title).ToList();
        Assert.Contains("Today Movie", titles);
        Assert.Contains("Winter Songs", titles);
        Assert.DoesNotContain("Night Show", titles);
    }

    [Fact]
    public async Task The_last_good_load_stays_but_greyed_while_a_service_is_offline_and_comes_back_when_it_is_up()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        vm.SetTab(MediaTab.ComingSoon);
        await vm.Work;
        Assert.Contains(vm.Lines.SelectMany(l => l.Tiles), t => t.Title == "Night Show" && !t.Stale);
        site.Clock.Now = site.Clock.Now.AddMinutes(5);
        site.Down(MediaService.Sonarr);
        await vm.LoadAsync();
        Assert.Equal(["Sonarr offline"], vm.Badges.ToArray());
        Assert.Contains(vm.Lines.SelectMany(l => l.Tiles), t => t.Title == "Night Show" && t.Stale);
        Assert.Contains(vm.Lines.SelectMany(l => l.Tiles), t => t.Title == "Today Movie" && !t.Stale);
        site.Up(MediaService.Sonarr);
        site.Clock.Now = site.Clock.Now.AddMinutes(5);
        await vm.LoadAsync();
        Assert.Empty(vm.Badges);
        Assert.Contains(vm.Lines.SelectMany(l => l.Tiles), t => t.Title == "Night Show" && !t.Stale);
    }

    [Fact]
    public async Task A_dead_server_is_left_alone_for_a_few_seconds_so_the_refresh_never_waits_on_it()
    {
        using var site = new MockSite();
        site.Down(MediaService.Sabnzbd);
        using var vm = await Open(site);
        vm.SetTab(MediaTab.Downloading);
        await vm.Work;
        var first = site.LogFor(MediaService.Sabnzbd).Count();
        site.Clock.Now = site.Clock.Now.AddSeconds(3);
        await vm.LoadAsync(quiet: true);
        Assert.Equal(first, site.LogFor(MediaService.Sabnzbd).Count());
        site.Clock.Now = site.Clock.Now.AddSeconds(10);
        await vm.LoadAsync(quiet: true);
        Assert.True(site.LogFor(MediaService.Sabnzbd).Count() > first);
        Assert.Contains("SABnzbd offline", vm.Badges);
    }

    [Fact]
    public async Task A_rejected_key_says_so_and_names_the_fix()
    {
        using var site = new MockSite();
        site.WrongKey(MediaService.Radarr);
        site.WrongKey(MediaService.Qbittorrent);
        using var vm = await Open(site);
        vm.SetTab(MediaTab.Recent);
        await vm.Work;
        Assert.Equal(["Radarr didn't accept the saved key. Update it in web Settings."], vm.Badges.ToArray());
        vm.SetTab(MediaTab.Downloading);
        await vm.Work;
        Assert.Contains("qBittorrent didn't accept the saved login. Update it in web Settings.", vm.Badges);
        Assert.Contains("Radarr didn't accept the saved key. Update it in web Settings.", vm.Badges);
    }

    [Fact]
    public async Task When_every_service_is_offline_it_says_so_and_tries_again_by_itself()
    {
        using var site = new MockSite();
        foreach (var s in MediaServices.All)
        {
            site.Down(s);
        }

        using var vm = await Open(site);
        Assert.True(vm.AllOffline);
        Assert.Equal("Can't reach your media apps right now. Trying again…", MediaViewModel.AllOfflineText);
        Assert.True(vm.PollingActive);
        Assert.Equal(TimeSpan.FromSeconds(10), vm.PollingEvery);
        site.Up(MediaService.Seerr);
        site.Clock.Now = site.Clock.Now.AddSeconds(30);
        vm.Tick();
        await vm.Work;
        Assert.False(vm.AllOffline);
        Assert.False(vm.PollingActive);
        Assert.Contains(vm.Lines.SelectMany(l => l.Tiles), t => t.Title == "The Matrix");
    }

    [Fact]
    public async Task Discover_with_Seerr_offline_shows_one_badge_and_the_Search_button_only()
    {
        using var site = Only(MediaService.Seerr);
        site.Down(MediaService.Seerr);
        using var vm = await Open(site);
        Assert.Equal(["Seerr offline"], vm.Badges.ToArray());
        Assert.False(vm.HasContent);
        Assert.True(vm.AllOffline);
    }

    // ---- poster and Media settings ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Poster_addresses_on_the_TV_page_never_carry_a_key_or_a_service_address()
    {
        using var site = new MockSite();
        using var vm = await Open(site);
        foreach (var tab in vm.Tabs)
        {
            vm.SetTab(tab);
            await vm.Work;
            foreach (var url in vm.Lines.SelectMany(l => l.Tiles).Select(t => t.PosterUrl).Where(u => u is not null))
            {
                Assert.Matches("^/media-data/poster/[0-9a-f]{16}$", url!);
            }
        }
    }

    [Fact]
    public async Task Media_settings_on_the_TV_shows_each_service_status_with_no_key()
    {
        using var site = Only(MediaService.Radarr, MediaService.Sonarr, MediaService.Qbittorrent);
        site.Down(MediaService.Sonarr);
        site.WrongKey(MediaService.Qbittorrent);
        var model = new MediaSettingsViewModel(site.Hub, () => ["http://192.168.1.50"]);
        await model.Work;
        var rows = model.Rows.ToDictionary(r => r.Service, r => r.Status);
        Assert.Equal("Connected", rows[MediaService.Radarr]);
        Assert.Equal("Can't reach", rows[MediaService.Sonarr]);
        Assert.Equal("Login not accepted", rows[MediaService.Qbittorrent]);
        Assert.Equal("Not set up", rows[MediaService.Lidarr]);
        Assert.Equal(6, rows.Count);
        Assert.DoesNotContain(rows.Values, v => v.Contains(MockSite.Key));
        Assert.False(model.Handle(NavCommand.Back));
        Assert.Contains("web page", MediaSettingsViewModel.Note);
    }

    [Fact]
    public async Task A_change_of_connections_makes_the_screens_start_over()
    {
        using var site = Only(MediaService.Radarr);
        using var vm = await Open(site);
        Assert.Equal(MediaTab.ComingSoon, vm.Tab);
        site.Configure(MediaService.Seerr);
        await vm.Work;
        Assert.Contains(MediaTab.Discover, vm.Tabs);
        site.Host.Files.ForgetAll();
        await Task.Yield();
        Assert.True(vm.NotSetUp);
    }
}
