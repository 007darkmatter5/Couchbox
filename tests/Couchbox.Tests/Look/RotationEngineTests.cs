using Couchbox.Launcher.Look;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Couchbox.Tests.Look;

/// <summary>The rotation brain with a hand-moved clock: timing, shuffle, the stash, the disk guard and what Home is served.</summary>
public sealed class RotationEngineTests : IDisposable
{
    private readonly RotationRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private LookStore Store(RotationEngine engine)
    {
        var store = new LookStore(new LookPaths { Directory = _rig.LookDir });
        engine.Changed += store.RaiseChanged;
        _rig.Settings.Changed += store.RaiseChanged; // as the launcher wires it
        store.Rotation = engine;
        return store;
    }

    private static async Task<(int Status, byte[] Body, string ETag)> Serve(LookStore store, string? ifNoneMatch = null)
    {
        var ctx = new DefaultHttpContext();
        ctx.Response.Body = new MemoryStream();
        if (ifNoneMatch is not null)
        {
            ctx.Request.Headers.IfNoneMatch = ifNoneMatch;
        }

        await LookEndpoint.ServeAsync(ctx, store);
        return (ctx.Response.StatusCode, ((MemoryStream)ctx.Response.Body).ToArray(), ctx.Response.Headers.ETag.ToString());
    }

    [Fact]
    public async Task While_off_nothing_is_fetched_nothing_is_written_and_the_single_picture_is_served()
    {
        var net = _rig.Net;
        net.Handler = _ => FakeNet.Status(500);
        var sources = new IRotationSource[]
        {
            new NasaSource(_rig.Http, _rig.Gate(), _rig.Clock),
            new WikimediaSource(_rig.Http, _rig.Gate(), _rig.Clock),
        };
        var engine = _rig.Engine(sources);
        var store = Store(engine);
        var single = TestPictures.Png(8, 8, TestPictures.Solid(200, 0, 0));
        Assert.Equal(LookFailure.None, await store.SaveAsync(single));

        await RotationRig.Ticks(engine, 5);
        _rig.Clock.Advance(TimeSpan.FromDays(3));
        await RotationRig.Ticks(engine, 5);

        Assert.Equal(0, net.Calls);
        Assert.False(Directory.Exists(_rig.CacheDir)); // not even the stash folder was made
        Assert.Null(engine.CurrentPicture);
        Assert.Null(engine.StatusLine);
        Assert.Null(store.Credit);
        var served = await Serve(store);
        Assert.Equal(200, served.Status);
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(_rig.LookDir, "background.png")), served.Body);
    }

    [Fact]
    public async Task The_hosted_service_does_nothing_at_all_while_off()
    {
        _rig.Net.Handler = _ => FakeNet.Status(500);
        var engine = _rig.Engine(new NasaSource(_rig.Http, _rig.Gate(), _rig.Clock));
        var service = new RotationService(engine, _rig.Settings);
        await service.StartAsync(default);
        service.Nudge();
        await Task.Delay(150);
        await service.StopAsync(default);
        Assert.Equal(0, _rig.Net.Calls);
    }

    [Fact]
    public async Task Turning_it_on_shows_the_first_picture_as_soon_as_one_is_ready_with_its_credit()
    {
        var stub = new StubSource(RotationSourceKind.Nasa);
        var engine = _rig.Engine(stub);
        var store = Store(engine);
        var changes = 0;
        store.Changed += () => changes++;
        _rig.TurnOn();
        var before = changes; // turning on tells Home, too (the settings store)

        await engine.TickAsync(default);

        Assert.NotNull(engine.CurrentPicture);
        Assert.Equal("Photo by Tester 1 on Nasa", store.Credit);
        Assert.Equal("Showing: Photo by Tester 1 on Nasa", engine.StatusLine);
        Assert.Equal("image/jpeg", store.Current!.ContentType);
        Assert.True(File.Exists(store.Current.Path));
        Assert.Equal(before + 1, changes); // Home was told once when the first picture came
        var served = await Serve(store);
        Assert.Equal(200, served.Status);
        Assert.Equal(await File.ReadAllBytesAsync(store.Current.Path), served.Body);
    }

    [Fact]
    public async Task Rotation_never_overwrites_the_single_picture_and_turning_off_goes_straight_back_to_it()
    {
        var engine = _rig.Engine(new StubSource(RotationSourceKind.Nasa));
        var store = Store(engine);
        Assert.Equal(LookFailure.None, await store.SaveAsync(TestPictures.Png(8, 8, TestPictures.Solid(200, 0, 0))));
        var singleBytes = await File.ReadAllBytesAsync(Path.Combine(_rig.LookDir, "background.png"));
        var singleServed = await Serve(store);

        _rig.TurnOn();
        await RotationRig.Ticks(engine, 3);
        var rotated = await Serve(store);
        Assert.NotEqual(singleServed.Body, rotated.Body);
        Assert.Equal(singleBytes, await File.ReadAllBytesAsync(Path.Combine(_rig.LookDir, "background.png")));
        Assert.NotNull(store.Single);

        var changed = 0;
        store.Changed += () => changed++;
        Assert.True(_rig.Settings.Update(s => s with { Enabled = false }));
        Assert.True(changed >= 1); // Home is told at once
        Assert.Null(store.Credit);
        Assert.Equal(singleBytes, (await Serve(store)).Body);
        Assert.Equal(singleServed.ETag, (await Serve(store)).ETag);
    }

    [Fact]
    public async Task The_etag_changes_on_every_rotation_so_Home_refreshes_without_a_reload()
    {
        var engine = _rig.Engine(new StubSource(RotationSourceKind.Nasa));
        var store = Store(engine);
        _rig.TurnOn(s => s with { Frequency = RotationFrequency.Every15Minutes });
        await RotationRig.Ticks(engine, 8);
        var first = await Serve(store);
        Assert.Equal(304, (await Serve(store, first.ETag)).Status);

        _rig.Clock.Advance(TimeSpan.FromMinutes(16));
        await engine.TickAsync(default);
        var second = await Serve(store, first.ETag);
        Assert.Equal(200, second.Status);
        Assert.NotEqual(first.ETag, second.ETag);
    }

    [Fact]
    public async Task Rotation_fires_the_look_changed_event_Home_listens_to()
    {
        var engine = _rig.Engine(new StubSource(RotationSourceKind.Nasa));
        var store = Store(engine);
        _rig.TurnOn(s => s with { Frequency = RotationFrequency.Every15Minutes });
        await RotationRig.Ticks(engine, 8);
        var count = 0;
        store.Changed += () => count++;
        _rig.Clock.Advance(TimeSpan.FromMinutes(20));
        await engine.TickAsync(default);
        Assert.Equal(1, count);
    }

    // ---- timing -------------------------------------------------------------------------------

    [Theory]
    [InlineData(RotationFrequency.Every15Minutes, 15)]
    [InlineData(RotationFrequency.EveryHour, 60)]
    [InlineData(RotationFrequency.Every6Hours, 360)]
    [InlineData(RotationFrequency.OnceADay, 1440)]
    public async Task The_picture_changes_when_the_interval_has_passed_and_not_before(RotationFrequency frequency, int minutes)
    {
        var engine = _rig.Engine(new StubSource(RotationSourceKind.Nasa));
        var store = Store(engine);
        _rig.TurnOn(s => s with { Frequency = frequency });
        await RotationRig.Ticks(engine, 8);
        var count = 0;
        store.Changed += () => count++;
        var shown = store.Current!.Version;

        _rig.Clock.Advance(TimeSpan.FromMinutes(minutes - 1));
        await engine.TickAsync(default);
        Assert.Equal(shown, store.Current!.Version);
        Assert.Equal(0, count);

        _rig.Clock.Advance(TimeSpan.FromMinutes(1));
        await engine.TickAsync(default);
        Assert.NotEqual(shown, store.Current!.Version);
        Assert.Equal(1, count);

        // The clock starts again from that change.
        await engine.TickAsync(default);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task A_restart_does_not_reset_the_clock()
    {
        var first = _rig.Engine(new StubSource(RotationSourceKind.Nasa));
        _rig.TurnOn();
        await RotationRig.Ticks(first, 8);
        var shown = _rig.Cache.Current!.Key;

        _rig.Clock.Advance(TimeSpan.FromMinutes(30));
        var second = _rig.Restart(new StubSource(RotationSourceKind.Nasa));
        await RotationRig.Ticks(second, 3);
        Assert.Equal(shown, _rig.Cache.Current!.Key);

        _rig.Clock.Advance(TimeSpan.FromMinutes(31));
        await second.TickAsync(default);
        Assert.NotEqual(shown, _rig.Cache.Current!.Key);
    }

    [Fact]
    public async Task Each_start_rotates_once_at_start_and_never_on_a_timer()
    {
        var engine = _rig.Engine(new StubSource(RotationSourceKind.Nasa));
        _rig.TurnOn(s => s with { Frequency = RotationFrequency.EachStart });
        await RotationRig.Ticks(engine, 8);
        var shown = _rig.Cache.Current!.Key;
        Assert.NotNull(shown);

        _rig.Clock.Advance(TimeSpan.FromDays(10));
        await RotationRig.Ticks(engine, 5);
        Assert.Equal(shown, _rig.Cache.Current!.Key); // no timer

        // The launcher starts again: one change, then still.
        var restarted = _rig.Restart(new StubSource(RotationSourceKind.Nasa));
        await restarted.TickAsync(default);
        var afterStart = _rig.Cache.Current!.Key;
        Assert.NotEqual(shown, afterStart);
        _rig.Clock.Advance(TimeSpan.FromDays(10));
        await RotationRig.Ticks(restarted, 5);
        Assert.Equal(afterStart, _rig.Cache.Current!.Key);
    }

    [Fact]
    public async Task A_clock_that_jumps_back_does_not_freeze_the_picture()
    {
        var engine = _rig.Engine(new StubSource(RotationSourceKind.Nasa));
        _rig.TurnOn();
        await RotationRig.Ticks(engine, 8);
        var shown = _rig.Cache.Current!.Key;
        _rig.Clock.Advance(TimeSpan.FromDays(-5));
        await engine.TickAsync(default);
        Assert.NotEqual(shown, _rig.Cache.Current!.Key);
    }

    // ---- the stash ----------------------------------------------------------------------------

    [Fact]
    public async Task Pictures_are_fetched_ahead_up_to_five_unseen_and_no_more()
    {
        var stub = new StubSource(RotationSourceKind.Nasa);
        var engine = _rig.Engine(stub);
        _rig.TurnOn();
        await RotationRig.Ticks(engine, 20);
        Assert.Equal(5, engine.WaitingCount);
        Assert.Equal(6, _rig.Cache.Items.Count); // five waiting and the one on screen
        var fetches = stub.Fetches;
        await RotationRig.Ticks(engine, 5);
        Assert.Equal(fetches, stub.Fetches);
    }

    [Fact]
    public async Task Pictures_are_saved_small_and_in_the_cache_folder_only()
    {
        var engine = _rig.Engine(new StubSource(RotationSourceKind.Nasa));
        _rig.TurnOn();
        await RotationRig.Ticks(engine, 3);
        var pictures = Directory.GetFiles(_rig.CacheDir).Where(f => !f.EndsWith("index.json")).ToList();
        Assert.Equal(3, pictures.Count);
        Assert.All(pictures, f =>
        {
            Assert.Matches("\\.(jpg|png)$", f);
            Assert.True(new FileInfo(f).Length < BackgroundImage.MaxFileBytes);
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(f));
            }
        });
        Assert.False(File.Exists(Path.Combine(_rig.LookDir, "background.jpg")));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(_rig.CacheDir, "index.json")));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(_rig.CacheDir));
        }
    }

    [Fact]
    public void The_cache_prunes_by_count_oldest_first_and_never_the_one_on_screen()
    {
        var cache = new RotationCache(_rig.CacheDir, _rig.Clock, maxPictures: 4);
        var keys = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            Assert.True(cache.Add("id" + i, RotationSourceKind.Nasa, "Space", "c", null, [1, 2, 3], ".jpg"));
            keys.Add(cache.Items[^1].Key);
            _rig.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        cache.SetCurrent(keys[0]); // the oldest is on screen
        Assert.True(cache.Add("id4", RotationSourceKind.Nasa, "Space", "c", null, [1, 2, 3], ".jpg"));
        Assert.Equal(4, cache.Items.Count);
        Assert.Contains(cache.Items, i => i.Key == keys[0]);
        Assert.DoesNotContain(cache.Items, i => i.Key == keys[1]); // the oldest that was not on screen went
        Assert.False(File.Exists(Path.Combine(_rig.CacheDir, keys[1] + ".jpg")));
        Assert.True(File.Exists(Path.Combine(_rig.CacheDir, keys[0] + ".jpg")));
    }

    [Fact]
    public void The_cache_prunes_by_bytes_and_keeps_the_current_even_when_alone_over_the_limit()
    {
        var cache = new RotationCache(_rig.CacheDir, _rig.Clock, maxBytes: 1000);
        for (var i = 0; i < 5; i++)
        {
            Assert.True(cache.Add("id" + i, RotationSourceKind.Nasa, "Space", "c", null, new byte[300], ".jpg"));
            _rig.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.Equal(3, cache.Items.Count);
        Assert.True(cache.TotalBytes <= 1000);
        Assert.Equal(["id2", "id3", "id4"], cache.Items.Select(i => i.Id));

        cache.SetCurrent(cache.Items[0].Key);
        Assert.True(cache.Add("big", RotationSourceKind.Nasa, "Space", "c", null, new byte[900], ".jpg"));
        // 300 on screen + 900 does not fit in 1000: the newcomer goes, the one on screen stays.
        Assert.Equal(["id2"], cache.Items.Select(i => i.Id));
        Assert.True(File.Exists(cache.PathOf(cache.Current!)));
    }

    [Fact]
    public void The_limits_are_the_documented_ones_and_a_damaged_index_is_survived()
    {
        Assert.Equal(50, RotationLimits.MaxCachedPictures);
        Assert.Equal(300L * 1024 * 1024, RotationLimits.MaxCacheBytes);
        Assert.Equal(5, RotationLimits.PrefetchAhead);
        Assert.Equal(30, RotationLimits.RememberShown);
        Directory.CreateDirectory(_rig.CacheDir);
        File.WriteAllText(Path.Combine(_rig.CacheDir, "index.json"), "{ nope");
        File.WriteAllBytes(Path.Combine(_rig.CacheDir, "stray.jpg"), [1]);
        var cache = new RotationCache(_rig.CacheDir, _rig.Clock);
        Assert.Empty(cache.Items);
        Assert.False(File.Exists(Path.Combine(_rig.CacheDir, "stray.jpg")));
    }

    [Theory]
    [InlineData(500L << 20, 100L << 30, false)] // half a GB free
    [InlineData(1L << 30, 100L << 30, false)] // 1 GB, but only 1% free
    [InlineData(5L << 30, 100L << 30, false)] // 5% free
    [InlineData(10L << 30, 100L << 30, true)] // 10% free and over 1 GB
    [InlineData(2L << 30, 8L << 30, true)] // a small disk: 1 GB is the larger of 1 GB and 10%
    [InlineData(900L << 20, 8L << 30, false)]
    public void The_disk_guard_wants_one_gb_and_ten_percent_whichever_is_more(long free, long total, bool enough)
    {
        Assert.Equal(enough, DiskRoom.Enough((free, total)));
        Assert.False(DiskRoom.Enough(null));
    }

    [Fact]
    public async Task With_little_room_on_the_disk_nothing_is_downloaded_but_cached_pictures_keep_rotating()
    {
        var stub = new StubSource(RotationSourceKind.Nasa);
        var engine = _rig.Engine(stub);
        _rig.TurnOn(s => s with { Frequency = RotationFrequency.Every15Minutes });
        await RotationRig.Ticks(engine, 4);
        var fetches = stub.Fetches;
        var finds = stub.Finds;

        _rig.Room = (200L << 20, 100L << 30);
        _rig.Clock.Advance(TimeSpan.FromMinutes(20));
        await RotationRig.Ticks(engine, 3);

        Assert.Equal(fetches, stub.Fetches);
        Assert.Equal(finds, stub.Finds);
        Assert.Equal(4, _rig.Cache.Items.Count);
        Assert.True(_rig.Cache.LastChange > RotationRig.Start + TimeSpan.FromMinutes(15)); // still rotating what it has
    }

    [Fact]
    public async Task With_the_disk_size_unknown_nothing_is_downloaded()
    {
        var stub = new StubSource(RotationSourceKind.Nasa);
        _rig.Room = null;
        var engine = _rig.Engine(stub);
        _rig.TurnOn();
        await RotationRig.Ticks(engine, 3);
        Assert.Equal(0, stub.Fetches);
    }

    // ---- offline ------------------------------------------------------------------------------

    [Fact]
    public async Task With_the_internet_down_it_keeps_changing_among_all_the_cached_pictures()
    {
        var stub = new StubSource(RotationSourceKind.Nasa);
        var engine = _rig.Engine(stub);
        _rig.TurnOn(s => s with { Frequency = RotationFrequency.Every15Minutes });
        await RotationRig.Ticks(engine, 8);
        Assert.Equal(6, _rig.Cache.Items.Count);

        stub.Online = false;
        var seen = new HashSet<string> { _rig.Cache.Current!.Key };
        for (var i = 0; i < 12; i++)
        {
            var before = _rig.Cache.Current!.Key;
            _rig.Clock.Advance(TimeSpan.FromMinutes(16));
            await engine.TickAsync(default);
            Assert.NotEqual(before, _rig.Cache.Current!.Key);
            seen.Add(_rig.Cache.Current.Key);
        }

        // Not only the newest: every cached picture comes round.
        Assert.Equal(6, seen.Count);
    }

    [Fact]
    public async Task A_recently_shown_picture_is_not_picked_again_while_others_are_cached()
    {
        var engine = _rig.Engine(new StubSource(RotationSourceKind.Nasa));
        _rig.TurnOn(s => s with { Frequency = RotationFrequency.Every15Minutes });
        await RotationRig.Ticks(engine, 8);
        var order = new List<string> { _rig.Cache.Current!.Id };
        for (var i = 0; i < 5; i++)
        {
            _rig.Clock.Advance(TimeSpan.FromMinutes(16));
            await engine.TickAsync(default);
            order.Add(_rig.Cache.Current!.Id);
        }

        // Six pictures, six shows: each came round once before any came again.
        Assert.Equal(order.Count, order.Distinct().Count());
        Assert.True(_rig.Cache.RecentIds.Count <= RotationLimits.RememberShown);
    }

    [Fact]
    public async Task With_nothing_cached_and_nothing_reachable_Home_keeps_the_single_picture_and_the_status_says_waiting()
    {
        var stub = new StubSource(RotationSourceKind.Nasa) { Online = false };
        var engine = _rig.Engine(stub);
        var store = Store(engine);
        Assert.Equal(LookFailure.None, await store.SaveAsync(TestPictures.Png(8, 8, TestPictures.Solid(1, 2, 3))));
        _rig.TurnOn();
        await RotationRig.Ticks(engine, 3);

        Assert.Null(engine.CurrentPicture);
        Assert.Null(store.Credit);
        Assert.Equal("Waiting for pictures: Couchbox will try again soon.", engine.StatusLine);
        Assert.Equal(store.Single!.Version, store.Current!.Version);
    }

    [Fact]
    public async Task A_source_that_gives_nothing_does_not_stop_the_others()
    {
        var dead = new StubSource(RotationSourceKind.Nasa) { Online = false };
        var alive = new StubSource(RotationSourceKind.Wikimedia);
        var engine = _rig.Engine(dead, alive);
        _rig.TurnOn();
        await RotationRig.Ticks(engine, 4);
        Assert.Equal(4, _rig.Cache.Items.Count);
        Assert.All(_rig.Cache.Items, i => Assert.Equal(RotationSourceKind.Wikimedia, i.Source));
    }

    [Fact]
    public async Task Fetching_picks_among_the_sources_that_can_give_with_equal_chance()
    {
        var a = new StubSource(RotationSourceKind.Nasa);
        var b = new StubSource(RotationSourceKind.Wikimedia);
        var off = new StubSource(RotationSourceKind.Pexels); // not switched on
        var engine = _rig.Engine(a, b, off);
        _rig.TurnOn();
        await RotationRig.Ticks(engine, 40);
        Assert.Equal(0, off.Fetches);
        Assert.True(a.Fetches > 0 && b.Fetches > 0);
    }

    [Fact]
    public async Task A_picture_that_cannot_be_decoded_is_not_stashed_or_asked_for_again()
    {
        var engine = new RotationEngine(_rig.Settings, _rig.Cache, [new StubSource(RotationSourceKind.Nasa)], _rig.Clock, () => _rig.Room, new Random(1),
            _ => LookProcessed.Fail(LookFailure.NotAPicture));
        _rig.TurnOn();
        await RotationRig.Ticks(engine, 3);
        Assert.Empty(_rig.Cache.Items);
        Assert.Equal("Waiting for pictures: Couchbox will try again soon.", engine.StatusLine);
    }

    // ---- sources, themes and the one-time ping --------------------------------------------------

    [Fact]
    public async Task Cached_pictures_of_a_source_now_switched_off_wait_while_others_are_cached()
    {
        var a = new StubSource(RotationSourceKind.Nasa);
        var b = new StubSource(RotationSourceKind.Wikimedia);
        var engine = _rig.Engine(a, b);
        _rig.TurnOn(s => s with { Frequency = RotationFrequency.Every15Minutes });
        await RotationRig.Ticks(engine, 12);

        Assert.True(_rig.Settings.Update(s => s with { Nasa = false }));
        for (var i = 0; i < 6; i++)
        {
            _rig.Clock.Advance(TimeSpan.FromMinutes(16));
            await engine.TickAsync(default);
            Assert.Equal(RotationSourceKind.Wikimedia, _rig.Cache.Current!.Source);
        }
    }

    [Fact]
    public async Task Unsplash_is_told_only_when_its_picture_is_really_shown_and_only_once()
    {
        Assert.True(_rig.Keys.Save(RotationKeyKind.Unsplash, RotationFixtures.FakeUnsplashKey));
        var photoCalls = 0;
        _rig.Net.Handler = r =>
        {
            if (r.Uri.Host == "api.unsplash.com" && r.Uri.AbsolutePath == "/search/photos")
            {
                return FakeNet.Json(RotationFixtures.Unsplash);
            }

            if (r.Uri.Host == "images.unsplash.com")
            {
                photoCalls++;
                return FakeNet.Bytes(TestPictures.Jpeg(64, 36, TestPictures.Solid((byte)photoCalls, 5, 5)));
            }

            return FakeNet.Json("{\"url\":\"x\"}");
        };
        var source = new UnsplashSource(_rig.Http, _rig.Gate(), _rig.Gate(), _rig.Gate(), _rig.Keys, _rig.Clock);
        var engine = _rig.Engine(source);
        // Only Unsplash on; the two keyless sources off.
        _rig.TurnOn(s => s with { Nasa = false, Wikimedia = false, Unsplash = true, Frequency = RotationFrequency.Every15Minutes });

        // First tick: fetches a picture (prefetch) and, as nothing is on screen, shows it: the ping goes out now.
        await engine.TickAsync(default);
        var pings = _rig.Net.Seen.Where(r => r.Url.Contains("/download")).ToList();
        Assert.Single(pings);
        Assert.Equal("Client-ID " + RotationFixtures.FakeUnsplashKey, pings[0].Header("Authorization"));
        Assert.DoesNotContain(RotationFixtures.FakeUnsplashKey, pings[0].Url);

        // Further prefetches (nothing new shown) send no more pings.
        await RotationRig.Ticks(engine, 3);
        Assert.Single(_rig.Net.Seen.Where(r => r.Url.Contains("/download")));
        Assert.Equal(_rig.Cache.Items.Count - 1, _rig.Cache.Items.Count(i => !i.Shown));
    }

    [Fact]
    public async Task A_ping_url_is_kept_with_a_prefetched_picture_and_sent_when_it_is_shown_not_before()
    {
        var stub = new StubSource(RotationSourceKind.Unsplash, "https://api.unsplash.com/photos/p");
        var engine = _rig.Engine(stub);
        _rig.TurnOn(s => s with { Nasa = false, Wikimedia = false, Unsplash = true, Frequency = RotationFrequency.Every15Minutes });
        Assert.True(_rig.Keys.Save(RotationKeyKind.Unsplash, RotationFixtures.FakeUnsplashKey));
        _rig.Settings.Update(s => s with { Unsplash = true });
        await RotationRig.Ticks(engine, 4);
        Assert.Single(stub.Pings); // only the one shown so far
        Assert.Equal(3, _rig.Cache.Items.Count(i => i.ShownPing is not null));

        _rig.Clock.Advance(TimeSpan.FromMinutes(16));
        await engine.TickAsync(default);
        Assert.Equal(2, stub.Pings.Count);
        // One of the three waiting was shown (its ping cleared) and one more was fetched ahead.
        Assert.Equal(3, _rig.Cache.Items.Count(i => i.ShownPing is not null));
    }

    [Fact]
    public async Task Themes_are_picked_from_the_ticked_ones_and_the_custom_word()
    {
        var requested = new HashSet<string>();
        var themes = new ThemeSpy(requested);
        var engine = _rig.Engine(themes);
        _rig.TurnOn(s => s with { Themes = ["Ocean"], CustomWord = "dunes" });
        await RotationRig.Ticks(engine, 40);
        Assert.Equal(new HashSet<string> { "Ocean", "dunes" }, requested);
    }

    private sealed class ThemeSpy(HashSet<string> seen) : IRotationSource
    {
        public RotationSourceKind Kind => RotationSourceKind.Nasa;

        public bool CanGive(RotationSettings s) => s.Nasa;

        public IReadOnlyList<string> ThemesFor(RotationSettings s) => s.SearchThemes;

        public Task<IReadOnlyList<RotationCandidate>> FindAsync(RotationRequest request, CancellationToken ct)
        {
            seen.Add(request.Theme);
            return Task.FromResult<IReadOnlyList<RotationCandidate>>([]);
        }

        public Task<byte[]?> FetchAsync(RotationCandidate candidate, CancellationToken ct) => Task.FromResult<byte[]?>(null);

        public Task NotifyShownAsync(string pingUrl, CancellationToken ct) => Task.CompletedTask;
    }
}
