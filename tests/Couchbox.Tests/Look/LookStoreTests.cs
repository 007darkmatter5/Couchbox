using Couchbox.Launcher.Look;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Couchbox.Tests.Look;

public sealed class LookStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cbx-look-" + Guid.NewGuid().ToString("N"));

    private string Dir => Path.Combine(_root, "look"); // not created: the store must make it

    private LookStore Store() => new(new LookPaths { Directory = Dir });

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private static byte[] SmallPng(byte r) => TestPictures.Png(8, 8, TestPictures.Solid(r, 0, 0));

    private static byte[] BigJpeg() => TestPictures.Jpeg(2400, 1400, TestPictures.Solid(0, 90, 0));

    private string[] Files() => Directory.Exists(Dir) ? Directory.GetFiles(Dir).Select(f => Path.GetFileName(f)!).OrderBy(n => n).ToArray() : [];

    [Fact]
    public void No_picture_means_null()
    {
        Assert.Null(Store().Current);
    }

    [Fact]
    public async Task Save_makes_the_folder_and_keeps_a_small_png_as_it_is()
    {
        var store = Store();
        var png = SmallPng(200);
        Assert.Equal(LookFailure.None, await store.SaveAsync(png));
        Assert.Equal(["background.png"], Files());
        Assert.Equal(png, File.ReadAllBytes(Path.Combine(Dir, "background.png")));
        var current = store.Current!;
        Assert.Equal("image/png", current.ContentType);
        Assert.Equal(Path.Combine(Dir, "background.png"), current.Path);
        Assert.False(string.IsNullOrEmpty(current.Version));
    }

    [Fact]
    public async Task A_big_picture_is_saved_smaller_as_a_jpeg()
    {
        var store = Store();
        Assert.Equal(LookFailure.None, await store.SaveAsync(BigJpeg()));
        Assert.Equal(["background.jpg"], Files());
        Assert.Equal("image/jpeg", store.Current!.ContentType);
        var back = TestPictures.Decode(File.ReadAllBytes(store.Current.Path));
        Assert.Equal((1920, 1120), (back.Width, back.Height));
    }

    [Fact]
    public async Task A_new_picture_replaces_the_old_one_and_the_version_changes()
    {
        var store = Store();
        await store.SaveAsync(SmallPng(10));
        var first = store.Current!.Version;
        await store.SaveAsync(SmallPng(250));
        Assert.Equal(["background.png"], Files());
        Assert.Equal(SmallPng(250), File.ReadAllBytes(store.Current!.Path));
        Assert.NotEqual(first, store.Current.Version);
    }

    [Fact]
    public async Task The_other_extension_is_removed()
    {
        var store = Store();
        await store.SaveAsync(SmallPng(10));
        Assert.Equal(LookFailure.None, await store.SaveAsync(BigJpeg()));
        Assert.Equal(["background.jpg"], Files());

        Assert.Equal(LookFailure.None, await store.SaveAsync(SmallPng(20)));
        Assert.Equal(["background.png"], Files());
    }

    [Fact]
    public async Task A_failed_save_leaves_the_old_picture_alone()
    {
        var store = Store();
        var png = SmallPng(77);
        await store.SaveAsync(png);
        var before = store.Current!;

        Assert.Equal(LookFailure.NotAPicture, await store.SaveAsync("not a picture at all"u8.ToArray()));
        Assert.Equal(LookFailure.TooBigFile, await store.SaveAsync(new byte[13 * 1024 * 1024]));
        Assert.Equal(LookFailure.TooManyPixels, await store.SaveAsync(TestPictures.PngHeaderOnly(20000, 20000)));
        Assert.Equal(LookFailure.Unreadable, await store.SaveAsync(TestPictures.Png(600, 400, TestPictures.Gradient).AsSpan(0, 300).ToArray()));

        Assert.Equal(before, store.Current);
        Assert.Equal(png, File.ReadAllBytes(before.Path));
        Assert.Equal(["background.png"], Files());
    }

    [Fact]
    public async Task A_failed_first_save_leaves_nothing_behind()
    {
        var store = Store();
        Assert.Equal(LookFailure.NotAPicture, await store.SaveAsync("hello"u8.ToArray()));
        Assert.Null(store.Current);
        Assert.Empty(Files());
    }

    [Fact]
    public async Task A_slow_decode_gives_up_after_the_limit_and_changes_nothing()
    {
        var png = SmallPng(5);
        var paths = new LookPaths { Directory = Dir };
        await new LookStore(paths).SaveAsync(png);

        var slow = new LookStore(paths, TimeSpan.FromMilliseconds(100), b =>
        {
            Thread.Sleep(5000);
            return BackgroundImage.Process(SmallPng(99));
        });
        var started = DateTime.UtcNow;
        Assert.Equal(LookFailure.Unreadable, await slow.SaveAsync(SmallPng(99)));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromMilliseconds(3000));
        Assert.Equal(png, File.ReadAllBytes(slow.Current!.Path));
    }

    [Fact]
    public async Task Reset_removes_the_picture_and_is_fine_with_none()
    {
        var store = Store();
        await store.ResetAsync(); // no folder, no files, no error
        await store.SaveAsync(SmallPng(10));
        await store.ResetAsync();
        Assert.Null(store.Current);
        Assert.Empty(Files());
        await store.ResetAsync();
    }

    [Fact]
    public async Task Reset_removes_both_extensions()
    {
        var store = Store();
        Directory.CreateDirectory(Dir);
        File.WriteAllBytes(Path.Combine(Dir, "background.jpg"), [1]);
        File.WriteAllBytes(Path.Combine(Dir, "background.png"), [1]);
        await store.ResetAsync();
        Assert.Empty(Files());
    }

    [Fact]
    public async Task Changed_is_raised_after_a_good_save_and_after_a_reset_only()
    {
        var store = Store();
        var count = 0;
        store.Changed += () => count++;
        await store.SaveAsync("junk"u8.ToArray());
        Assert.Equal(0, count);
        await store.SaveAsync(SmallPng(1));
        Assert.Equal(1, count);
        await store.ResetAsync();
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task Concurrent_saves_end_with_one_whole_picture_and_no_leftovers()
    {
        var store = Store();
        var inputs = Enumerable.Range(1, 8).Select(i => SmallPng((byte)(i * 20))).ToList();
        var results = await Task.WhenAll(inputs.Select(p => Task.Run(() => store.SaveAsync(p))));
        Assert.All(results, r => Assert.Equal(LookFailure.None, r));
        Assert.Equal(["background.png"], Files());
        var saved = File.ReadAllBytes(store.Current!.Path);
        Assert.Contains(inputs, p => p.SequenceEqual(saved));
    }

    [Fact]
    public async Task Concurrent_mixed_saves_and_resets_never_leave_two_pictures()
    {
        var store = Store();
        var jobs = new List<Task>();
        for (var i = 0; i < 6; i++)
        {
            var n = i;
            jobs.Add(Task.Run(() => store.SaveAsync(n % 2 == 0 ? SmallPng((byte)n) : TestPictures.Jpeg(2100, 1200, TestPictures.Solid(0, 0, (byte)n)))));
            if (i % 3 == 2)
            {
                jobs.Add(Task.Run(() => store.ResetAsync()));
            }
        }

        await Task.WhenAll(jobs);
        Assert.True(Files().Length <= 1, string.Join(",", Files()));
    }

    [Fact]
    public void The_folder_can_be_set_with_an_environment_variable()
    {
        var old = Environment.GetEnvironmentVariable("COUCHBOX_LOOK_DIR");
        try
        {
            Environment.SetEnvironmentVariable("COUCHBOX_LOOK_DIR", null);
            Assert.Equal("/var/lib/couchbox/look", new LookPaths().Directory);
            Environment.SetEnvironmentVariable("COUCHBOX_LOOK_DIR", Dir);
            Assert.Equal(Dir, LookPaths.Default.Directory);
        }
        finally
        {
            Environment.SetEnvironmentVariable("COUCHBOX_LOOK_DIR", old);
        }
    }

    // ---- the endpoint ----------------------------------------------------------------

    private static DefaultHttpContext Context(out MemoryStream body, string? ifNoneMatch = null)
    {
        var ctx = new DefaultHttpContext();
        body = new MemoryStream();
        ctx.Response.Body = body;
        if (ifNoneMatch is not null)
        {
            ctx.Request.Headers.IfNoneMatch = ifNoneMatch;
        }

        return ctx;
    }

    [Fact]
    public async Task The_endpoint_says_404_when_there_is_no_picture()
    {
        var ctx = Context(out var body);
        await LookEndpoint.ServeAsync(ctx, Store());
        Assert.Equal(404, ctx.Response.StatusCode);
        Assert.Equal(0, body.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_endpoint_serves_the_file_with_type_and_etag(bool jpeg)
    {
        var store = Store();
        await store.SaveAsync(jpeg ? BigJpeg() : SmallPng(3));
        var ctx = Context(out var body);
        await LookEndpoint.ServeAsync(ctx, store);
        Assert.Equal(200, ctx.Response.StatusCode);
        Assert.Equal(jpeg ? "image/jpeg" : "image/png", ctx.Response.ContentType);
        Assert.Equal("\"" + store.Current!.Version + "\"", ctx.Response.Headers.ETag.ToString());
        Assert.Equal("no-cache", ctx.Response.Headers.CacheControl.ToString());
        Assert.Equal(File.ReadAllBytes(store.Current.Path), body.ToArray());
        Assert.Equal(body.Length, ctx.Response.ContentLength);
    }

    [Fact]
    public async Task The_endpoint_says_304_when_the_etag_matches_and_200_after_a_change()
    {
        var store = Store();
        await store.SaveAsync(SmallPng(3));
        var etag = "\"" + store.Current!.Version + "\"";

        var same = Context(out var body, etag);
        await LookEndpoint.ServeAsync(same, store);
        Assert.Equal(304, same.Response.StatusCode);
        Assert.Equal(0, body.Length);
        Assert.Equal(etag, same.Response.Headers.ETag.ToString());

        var inList = Context(out _, "\"other\", " + etag);
        await LookEndpoint.ServeAsync(inList, store);
        Assert.Equal(304, inList.Response.StatusCode);

        await store.SaveAsync(SmallPng(4));
        var changed = Context(out var newBody, etag);
        await LookEndpoint.ServeAsync(changed, store);
        Assert.Equal(200, changed.Response.StatusCode);
        Assert.True(newBody.Length > 0);
    }

    // ---- the image and the program ---------------------------------------------------

    private static string Repo(string rel) => File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), rel));

    [Fact]
    public void The_image_makes_and_repairs_the_look_folder()
    {
        var text = Repo("image/mkosi.extra/etc/tmpfiles.d/couchbox.conf");
        Assert.Contains("d /var/lib/couchbox/look 0700 couch couch -", text);
        Assert.Contains("Z /var/lib/couchbox/look - couch couch -", text);
    }

    [Fact]
    public void The_program_registers_the_store_and_maps_the_endpoint_on_the_tv_host()
    {
        var program = Repo("src/Couchbox.Launcher/Program.cs");
        // 0.6.27: the store is registered together with rotating backgrounds, in one place (it needs the rotation hooked in).
        Assert.Contains("RotationWiring.AddRotatingBackgrounds(builder.Services)", program);
        Assert.Contains("new LookStore(sp.GetRequiredService<LookPaths>())", Repo("src/Couchbox.Launcher/Look/Rotation/RotationWiring.cs"));
        Assert.Contains("Couchbox.Launcher.Look.LookEndpoint.Map(app);", program);
    }

    [Fact]
    public void The_packages_are_the_two_managed_ones()
    {
        var csproj = Repo("src/Couchbox.Launcher/Couchbox.Launcher.csproj");
        Assert.Contains("\"StbImageSharp\" Version=\"2.30.15\"", csproj);
        Assert.Contains("\"StbImageWriteSharp\" Version=\"1.16.7\"", csproj);
    }

    [Fact]
    public void The_kiosk_browser_may_load_the_launcher_origin_the_picture_comes_from()
    {
        // The picture is an <img> from http://127.0.0.1:8080/look/background, the same origin the page and /games-art use.
        var policy = Repo("image/mkosi.extra/etc/chromium/policies/managed/couchbox.json");
        Assert.Contains("\"http://127.0.0.1:8080/\"", policy);
    }
}
