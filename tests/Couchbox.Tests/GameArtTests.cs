using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Couchbox.Launcher.Apps;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Couchbox.Tests;

public class ArtMatchingTests
{
    private static readonly ArtNameIndex Snes = ArtNameLists.For("snes")!;
    private static readonly ArtNameIndex Nes = ArtNameLists.For("nes")!;

    private static ArtNameIndex Index(params string[] names) => new(names);

    [Fact]
    public void The_shipped_lists_load_and_other_systems_have_none()
    {
        Assert.True(Nes.Count > 10_000);
        Assert.True(Snes.Count > 1_000);
        Assert.Null(ArtNameLists.For("gba"));
        Assert.Equal("Nintendo_-_Nintendo_Entertainment_System", ArtSystems.Find("nes")!.Repo);
        Assert.Equal(3, ArtSystems.Find("nes")!.ScreenScraperId);
        Assert.Equal(4, ArtSystems.Find("snes")!.ScreenScraperId);
        Assert.Null(ArtSystems.Find("gba"));
    }

    [Fact]
    public void An_exact_name_wins_even_with_other_candidates_and_ignores_case()
    {
        Assert.Equal("Super Mario World (USA)", Snes.Match("Super Mario World (USA)"));
        Assert.Equal("Super Mario World (USA)", Snes.Match("super mario world (usa)"));
        Assert.Equal("Super Mario World (Europe)", Index("Super Mario World (USA)", "Super Mario World (Europe)").Match("Super Mario World (Europe)"));
    }

    [Fact]
    public void A_plain_title_finds_the_usa_picture_in_the_real_lists()
    {
        Assert.Equal("Super Mario World (USA)", Snes.Match("Super Mario World"));
        Assert.Equal("Legend of Zelda, The (USA)", Nes.Match("The Legend of Zelda"));
        Assert.Equal("Legend of Zelda, The (USA)", Nes.Match("Legend of Zelda, The"));
    }

    [Fact]
    public void An_unknown_game_has_no_match()
    {
        Assert.Null(Snes.Match("Definitely Not A Real Game Name 12345"));
        Assert.Null(Snes.Match(""));
        Assert.Null(Index("A (USA)").Match("(USA)"));
    }

    [Fact]
    public void The_replaced_characters_are_written_the_way_libretro_writes_them()
    {
        Assert.Equal("Zelda_ A Link_ Part 1", ArtNameIndex.Sanitize("Zelda: A Link? Part 1"));
        Assert.Equal("a_b_c_d_e_f_g_h_i_j_k_l", ArtNameIndex.Sanitize("a&b*c/d:e`f<g>h?i\\j|k\"l"));
        var index = Index("Legend of Zelda_ A Link to the Past, The (USA)");
        Assert.Equal("Legend of Zelda_ A Link to the Past, The (USA)", index.Match("Legend of Zelda: A Link to the Past, The (USA)"));
        Assert.Equal("Legend of Zelda_ A Link to the Past, The (USA)", index.Match("The Legend of Zelda: A Link to the Past"));
    }

    [Fact]
    public void Articles_move_both_ways()
    {
        Assert.Equal("Adventure, An (USA)", Index("Adventure, An (USA)").Match("An Adventure"));
        Assert.Equal("The Thing (USA)", Index("The Thing (USA)").Match("Thing, The"));
        Assert.Equal("Hero, A (USA)", Index("Hero, A (USA)").Match("A Hero (Japan)"));
    }

    [Fact]
    public void Untagged_beats_hacks_and_translations()
    {
        var index = Index("Foo (USA) [h1]", "Foo [T+Fre]", "Foo", "Foo (Japan)");
        Assert.Equal("Foo", Index("Foo [T+Fre]", "Foo", "Foo [h]").Match("Foo (Beta)"));
        Assert.Equal("Foo (Japan)", index.Match("Foo (Beta)"));
        Assert.Equal("Foo [T+Fre]", Index("Foo [T+Fre]", "Foo [h]").Match("Foo"));
    }

    [Fact]
    public void The_region_of_the_game_file_is_preferred_then_the_usual_order()
    {
        var index = Index("Game (Japan)", "Game (Europe)", "Game (USA)", "Game (World)", "Game (USA, Europe)", "Game (Brazil)");
        Assert.Equal("Game (Japan)", index.Match("Game (Japan) (Rev 1)"));
        Assert.Equal("Game (Europe)", index.Match("Game (E)"));
        Assert.Equal("Game (USA)", index.Match("Game (Unl)"));
        Assert.Equal("Game (USA, Europe)", Index("Game (Japan)", "Game (USA, Europe)", "Game (Europe)", "Game (World)").Match("Game"));
        Assert.Equal("Game (World)", Index("Game (Japan)", "Game (Europe)", "Game (World)").Match("Game"));
        Assert.Equal("Game (Europe)", Index("Game (Japan)", "Game (Europe)", "Game (Brazil)").Match("Game"));
        Assert.Equal("Game (Japan)", Index("Game (Brazil)", "Game (Japan)").Match("Game"));
    }

    [Fact]
    public void Fewer_tags_then_name_order_break_ties()
    {
        Assert.Equal("Game (USA)", Index("Game (USA) (Rev 1)", "Game (USA)").Match("Game"));
        Assert.Equal("Game (Aaa)", Index("Game (Bbb)", "Game (Aaa)").Match("Game"));
    }

    [Fact]
    public void Dots_and_underscores_in_the_file_name_still_match()
    {
        Assert.Equal("Super Mario Bros. (World)", Index("Super Mario Bros. (World)").Match("Super_Mario_Bros"));
    }
}

public class ArtSymlinkTests
{
    [Theory]
    [InlineData("Foo (USA).png", "Foo%20%28USA%29.png")]
    [InlineData("./Foo.png\n", "Foo.png")]
    [InlineData("sub/Foo.png", "sub/Foo.png")]
    public void A_target_inside_the_folder_is_followed(string body, string expected)
    {
        Assert.Equal(expected, GameArtResolver.SymlinkTarget(body));
    }

    [Theory]
    [InlineData("../Named_Snaps/Foo.png")]
    [InlineData("/etc/Foo.png")]
    [InlineData("a/../../Foo.png")]
    [InlineData("C:\\Foo.png")]
    [InlineData("https://evil.example/Foo.png")]
    [InlineData("Foo.txt")]
    [InlineData("")]
    public void Anything_outside_is_refused(string body)
    {
        Assert.Null(GameArtResolver.SymlinkTarget(body));
    }
}

public sealed class FakeNow : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => Now;
}

public sealed class FakeHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

    public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        _respond = respond;
    }

    public ConcurrentQueue<string> Urls { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Urls.Enqueue(request.RequestUri!.AbsoluteUri);
        return Task.FromResult(_respond(request));
    }
}

public class GameArtResolverTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private static readonly byte[] Jpg = [0xFF, 0xD8, 0xFF, 0xE0, 9, 9];

    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-art-");
    private readonly FakeNow _now = new();
    private readonly ConcurrentQueue<string> _logs = new();
    private readonly List<GameArtResolver> _resolvers = [];

    public GameArtResolverTests()
    {
        Paths = new GamesPaths { ArtDir = Path.Combine(_tmp.FullName, "art") };
        Login = new ScreenScraperLoginStore(Path.Combine(_tmp.FullName, "ss", "login.json"));
        Directory.CreateDirectory(Path.Combine(_tmp.FullName, "share", "SNES"));
    }

    private GamesPaths Paths { get; }

    private ScreenScraperLoginStore Login { get; }

    private string Share => Path.Combine(_tmp.FullName, "share", "SNES");

    public void Dispose()
    {
        foreach (var r in _resolvers)
        {
            r.Dispose();
        }

        _tmp.Delete(recursive: true);
    }

    private GameEntry Rom(string fileName = "Super Mario World (USA).sfc", string system = "snes", string? folder = null)
    {
        var path = Path.Combine(folder ?? Share, fileName);
        if (!File.Exists(path))
        {
            File.WriteAllBytes(path, Encoding.ASCII.GetBytes("123456789"));
        }

        return new GameEntry(GameTitles.Clean(fileName), system, system.ToUpperInvariant(), "core", path);
    }

    private GameArtResolver Make(FakeHandler handler, GameArtOptions? options = null)
    {
        var r = new GameArtResolver(
            Paths,
            Login,
            new HttpClient(handler),
            _now,
            line => _logs.Enqueue(line),
            options ?? new GameArtOptions { FileTimeout = TimeSpan.FromSeconds(5) });
        _resolvers.Add(r);
        return r;
    }

    private static async Task Idle(GameArtResolver r)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        await Task.Delay(20);
        while (r.Pending > 0 && DateTime.UtcNow < until)
        {
            await Task.Delay(10);
        }

        Assert.Equal(0, r.Pending);
    }

    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    private static HttpResponseMessage Text(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private static HttpResponseMessage Status(HttpStatusCode code) => new(code);

    private string BoxFile(string name, string system = "snes") => Path.Combine(Paths.ArtDir, system, name);

    private async Task<GameArtResolver> Run(FakeHandler handler, GameEntry game, GameArtOptions? options = null)
    {
        var r = Make(handler, options);
        r.Request([game]);
        await Idle(r);
        return r;
    }

    // ---- the order of places ---------------------------------------------------------

    [Fact]
    public async Task A_download_is_saved_beside_the_games_first()
    {
        var game = Rom();
        var handler = new FakeHandler(_ => Ok(Png));
        var r = await Run(handler, game);

        var saved = Path.Combine(Share, "boxart", "Super Mario World (USA).png");
        Assert.Equal(Png, File.ReadAllBytes(saved));
        Assert.Equal("/games-art/" + GameArtResolver.KeyFor(game), r.ArtUrl(game));
        Assert.True(r.TryGet(GameArtResolver.KeyFor(game), out var file));
        Assert.Equal(saved, file.Path);
        Assert.Equal("image/png", file.ContentType);
        Assert.Empty(Directory.GetFiles(Path.Combine(Share, "boxart"), ".*"));
        Assert.False(Directory.Exists(Paths.ArtDir));
        var url = Assert.Single(handler.Urls);
        Assert.Equal("https://raw.githubusercontent.com/libretro-thumbnails/Nintendo_-_Super_Nintendo_Entertainment_System/HEAD/Named_Boxarts/Super%20Mario%20World%20%28USA%29.png", url);
    }

    [Fact]
    public async Task A_jpeg_keeps_its_extension()
    {
        var game = Rom();
        var r = await Run(new FakeHandler(_ => Ok(Jpg)), game);
        Assert.True(r.TryGet(GameArtResolver.KeyFor(game), out var file));
        Assert.EndsWith(".jpg", file.Path);
        Assert.Equal("image/jpeg", file.ContentType);
    }

    [Fact]
    public async Task A_share_that_cannot_take_the_picture_falls_back_to_the_box()
    {
        // "boxart" is a plain file, so the folder cannot be made (stands in for a read-only share).
        File.WriteAllText(Path.Combine(Share, "boxart"), "not a folder");
        var game = Rom();
        var r = await Run(new FakeHandler(_ => Ok(Png)), game);

        Assert.True(r.TryGet(GameArtResolver.KeyFor(game), out var file));
        Assert.Equal(BoxFile("Super Mario World (USA).png"), file.Path);
        Assert.Equal(Png, File.ReadAllBytes(file.Path));
        Assert.Equal("not a folder", File.ReadAllText(Path.Combine(Share, "boxart")));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file.Path)!, ".*"));
    }

    [Theory]
    [InlineData("Super Mario World (USA).png")]
    [InlineData("boxart/Super Mario World (USA).jpg")]
    [InlineData("images/Super Mario World (USA)-image.PNG")]
    [InlineData("images/Super Mario World (USA).jpeg")]
    [InlineData("media/box2dfront/Super Mario World (USA).png")]
    [InlineData("covers/Super Mario World (USA).png")]
    public async Task Your_own_picture_is_used_first_and_nothing_is_downloaded(string relative)
    {
        var own = Path.Combine(Share, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(own)!);
        File.WriteAllBytes(own, [7, 7, 7]);
        var boxCache = BoxFile("Super Mario World (USA).png");
        Directory.CreateDirectory(Path.GetDirectoryName(boxCache)!);
        File.WriteAllBytes(boxCache, Png);

        var game = Rom();
        var handler = new FakeHandler(_ => Ok(Png));
        var r = await Run(handler, game);

        Assert.True(r.TryGet(GameArtResolver.KeyFor(game), out var file));
        Assert.Equal(own, file.Path, ignoreCase: false);
        Assert.Equal(new byte[] { 7, 7, 7 }, File.ReadAllBytes(own));
        Assert.Equal(Png, File.ReadAllBytes(boxCache));
        Assert.Empty(handler.Urls);
    }

    [Fact]
    public async Task Next_to_the_game_beats_boxart_and_the_box_cache_beats_a_download()
    {
        var game = Rom();
        Directory.CreateDirectory(Path.Combine(Share, "boxart"));
        File.WriteAllBytes(Path.Combine(Share, "boxart", "Super Mario World (USA).png"), [2]);
        File.WriteAllBytes(Path.Combine(Share, "Super Mario World (USA).jpg"), [1]);
        var r = await Run(new FakeHandler(_ => Ok(Png)), game);
        Assert.True(r.TryGet(GameArtResolver.KeyFor(game), out var file));
        Assert.Equal(Path.Combine(Share, "Super Mario World (USA).jpg"), file.Path);

        var other = Rom("Contra (USA).sfc");
        Directory.CreateDirectory(Path.Combine(Paths.ArtDir, "snes"));
        File.WriteAllBytes(BoxFile("Contra (USA).jpg"), Jpg);
        var handler = new FakeHandler(_ => Ok(Png));
        var r2 = await Run(handler, other);
        Assert.True(r2.TryGet(GameArtResolver.KeyFor(other), out var cached));
        Assert.Equal(BoxFile("Contra (USA).jpg"), cached.Path);
        Assert.Empty(handler.Urls);
    }

    [Fact]
    public void Saving_never_replaces_a_file_that_is_there_and_never_touches_a_stale_partial()
    {
        var dir = Path.Combine(_tmp.FullName, "w");
        Directory.CreateDirectory(dir);
        var final = Path.Combine(dir, "A.png");
        File.WriteAllBytes(final, [9, 9]);
        Assert.Equal(final, GameArtFiles.WriteNew(dir, "A", ".png", Png));
        Assert.Equal(new byte[] { 9, 9 }, File.ReadAllBytes(final));
        Assert.Equal(new[] { "A.png" }, Directory.GetFiles(dir).Select(Path.GetFileName));

        // A partial left by someone else: our save fails (the caller falls back) and the partial is untouched.
        var stale = Path.Combine(dir, ".B.png" + GameArtFiles.PartialSuffix);
        File.WriteAllBytes(stale, [5]);
        Assert.ThrowsAny<IOException>(() => GameArtFiles.WriteNew(dir, "B", ".png", Png));
        Assert.Equal(new byte[] { 5 }, File.ReadAllBytes(stale));
        Assert.False(File.Exists(Path.Combine(dir, "B.png")));
    }

    [Fact]
    public async Task A_picture_that_appears_while_saving_is_kept_as_it_is()
    {
        var game = Rom();
        // The download itself puts someone else's picture where ours would go.
        var handler = new FakeHandler(_ =>
        {
            Directory.CreateDirectory(Path.Combine(Share, "boxart"));
            File.WriteAllBytes(Path.Combine(Share, "boxart", "Super Mario World (USA).png"), [4, 4]);
            return Ok(Png);
        });
        var r = await Run(handler, game);
        Assert.True(r.TryGet(GameArtResolver.KeyFor(game), out var file));
        Assert.Equal(new byte[] { 4, 4 }, File.ReadAllBytes(file.Path));
        Assert.Empty(Directory.GetFiles(Path.Combine(Share, "boxart"), ".*"));
    }

    [Fact]
    public async Task Long_names_are_saved_on_the_box_under_a_short_safe_name()
    {
        var name = new string('x', 300);
        Assert.True(GameArtFiles.SafeBase(name).Length <= 150);
        Assert.NotEqual(GameArtFiles.SafeBase(name), GameArtFiles.SafeBase(name + "y"));
        Assert.Equal("a_b_c", GameArtFiles.SafeBase("a/b\\c"));
        Assert.Equal("a_b", GameArtFiles.SafeBase("a\u0001b"));
        await Task.CompletedTask;
    }

    // ---- downloads -------------------------------------------------------------------

    [Fact]
    public async Task A_git_symlink_is_followed_once_inside_the_folder()
    {
        var game = Rom();
        var handler = new FakeHandler(req => req.RequestUri!.AbsolutePath.EndsWith("Super%20Mario%20World%20%28USA%29.png")
            ? Text("Super Mario World (Europe).png")
            : Ok(Png));
        var r = await Run(handler, game);
        Assert.NotNull(r.ArtUrl(game));
        Assert.Equal(2, handler.Urls.Count);
        Assert.EndsWith("/Named_Boxarts/Super%20Mario%20World%20%28Europe%29.png", handler.Urls.Last());
    }

    [Fact]
    public async Task A_symlink_to_a_symlink_or_outside_the_folder_is_a_miss()
    {
        var game = Rom();
        var again = new FakeHandler(_ => Text("Other.png"));
        var r = await Run(again, game);
        Assert.Null(r.ArtUrl(game));
        Assert.Equal(2, again.Urls.Count);

        var game2 = Rom("Contra III - The Alien Wars (USA).sfc");
        var outside = new FakeHandler(_ => Text("../Named_Snaps/Contra (USA).png"));
        var r2 = await Run(outside, game2);
        Assert.Null(r2.ArtUrl(game2));
        Assert.Single(outside.Urls);
    }

    [Fact]
    public async Task Something_that_is_not_a_picture_is_never_saved()
    {
        var game = Rom();
        var r = await Run(new FakeHandler(_ => Ok(Encoding.ASCII.GetBytes("<html>nope</html>"))), game);
        Assert.Null(r.ArtUrl(game));
        Assert.False(Directory.Exists(Path.Combine(Share, "boxart")));
        Assert.False(File.Exists(BoxFile("Super Mario World (USA).png")));
    }

    [Fact]
    public async Task A_picture_over_five_megabytes_is_not_saved()
    {
        var big = new byte[GameArtFiles.MaxImageBytes + 10];
        Array.Copy(Png, big, Png.Length);
        var game = Rom();
        var r = await Run(new FakeHandler(_ => Ok(big)), game);
        Assert.Null(r.ArtUrl(game));
        Assert.False(Directory.Exists(Path.Combine(Share, "boxart")));
    }

    [Fact]
    public async Task A_system_without_a_list_gets_no_download_but_still_finds_your_own_picture()
    {
        var folder = Path.Combine(_tmp.FullName, "share", "GBA");
        Directory.CreateDirectory(folder);
        var game = Rom("Game (USA).gba", "gba", folder);
        var handler = new FakeHandler(_ => Ok(Png));
        var r = await Run(handler, game);
        Assert.Null(r.ArtUrl(game));
        Assert.Empty(handler.Urls);

        File.WriteAllBytes(Path.Combine(folder, "Game (USA).png"), Png);
        r.Request([game]);
        await Idle(r);

        // Games with no art are looked at again on the next visit, so a picture you add shows up.
        Assert.NotNull(r.ArtUrl(game));
    }

    [Fact]
    public async Task A_game_is_not_queued_twice_and_known_art_is_kept_between_requests()
    {
        var game = Rom();
        var handler = new FakeHandler(_ => Ok(Png));
        var r = Make(handler);
        var found = new List<string>();
        r.ArtFound += found.Add;
        r.Request([game, game]);
        r.Request([game]);
        await Idle(r);
        r.Request([game]);
        await Idle(r);
        Assert.Single(handler.Urls);
        Assert.Equal(new[] { GameArtResolver.KeyFor(game) }, found);
    }

    [Fact]
    public async Task A_cancelled_page_drops_work_that_has_not_started()
    {
        var game = Rom();
        var handler = new FakeHandler(_ => Ok(Png));
        var r = Make(handler);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        r.Request([game], cts.Token);
        await Idle(r);
        Assert.Empty(handler.Urls);
        Assert.Null(r.ArtUrl(game));

        r.Request([game]);
        await Idle(r);
        Assert.NotNull(r.ArtUrl(game));
    }

    // ---- misses and network failures -------------------------------------------------

    [Fact]
    public async Task A_miss_is_remembered_on_the_box_only_and_retried_after_seven_days()
    {
        var game = Rom();
        var handler = new FakeHandler(_ => Status(HttpStatusCode.NotFound));
        var r = await Run(handler, game);
        Assert.Null(r.ArtUrl(game));
        Assert.Single(handler.Urls);
        var marker = BoxFile("Super Mario World (USA).miss");
        Assert.StartsWith("libretro ", File.ReadAllText(marker));
        Assert.DoesNotContain("screenscraper", File.ReadAllText(marker));
        Assert.Equal(["Super Mario World (USA).sfc"], Directory.GetFiles(Share).Select(Path.GetFileName).ToArray());
        Assert.False(Directory.Exists(Path.Combine(Share, "boxart")));

        // A new launcher run, six days later: not asked. Eight days later: asked again.
        _now.Now += TimeSpan.FromDays(6);
        var h2 = new FakeHandler(_ => Status(HttpStatusCode.NotFound));
        await Run(h2, game);
        Assert.Empty(h2.Urls);

        _now.Now += TimeSpan.FromDays(2);
        var h3 = new FakeHandler(_ => Ok(Png));
        var r3 = await Run(h3, game);
        Assert.Single(h3.Urls);
        Assert.NotNull(r3.ArtUrl(game));
    }

    [Fact]
    public async Task A_game_with_no_name_in_the_list_is_a_miss_without_any_request()
    {
        var game = Rom("Totally Unknown Homebrew 99.sfc");
        var handler = new FakeHandler(_ => Ok(Png));
        var r = await Run(handler, game);
        Assert.Null(r.ArtUrl(game));
        Assert.Empty(handler.Urls);
        Assert.True(File.Exists(BoxFile("Totally Unknown Homebrew 99.miss")));
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("dns")]
    [InlineData("server")]
    public async Task Offline_is_not_a_miss_and_is_tried_again_next_time(string kind)
    {
        var game = Rom();
        var calls = 0;
        var handler = new FakeHandler(_ =>
        {
            calls++;
            return kind switch
            {
                "timeout" => throw new TaskCanceledException("timed out"),
                "dns" => throw new HttpRequestException("no such host"),
                _ => Status(HttpStatusCode.BadGateway),
            };
        });
        var r = await Run(handler, game);
        Assert.Null(r.ArtUrl(game));
        Assert.False(Directory.Exists(Paths.ArtDir));
        Assert.False(Directory.Exists(Path.Combine(Share, "boxart")));
        Assert.Empty(_logs.Where(l => l.Contains("no such host") || l.Contains("timed out")));

        // The same launcher run, the next time the grid opens: asked again, and now it works.
        var again = new FakeHandler(_ => Ok(Png));
        var r2 = await Run(again, game);
        Assert.NotNull(r2.ArtUrl(game));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task The_same_resolver_asks_again_after_a_network_failure()
    {
        var game = Rom();
        var online = false;
        var handler = new FakeHandler(_ => online ? Ok(Png) : throw new HttpRequestException("down"));
        var r = Make(handler);
        r.Request([game]);
        await Idle(r);
        Assert.Null(r.ArtUrl(game));
        online = true;
        r.Request([game]);
        await Idle(r);
        Assert.NotNull(r.ArtUrl(game));
    }

    // ---- games inside a .zip or .7z ----------------------------------------------------

    private GameEntry Archived(string archiveName = "smw.zip", string inner = "Super Mario World (USA).sfc", string? crc = "0A0B0C0D")
    {
        var path = Path.Combine(Share, archiveName);
        File.WriteAllBytes(path, [1, 2, 3, 4, 5]);
        return new GameEntry(GameTitles.Clean(archiveName), "snes", "SNES", "core", path, inner, 1234, crc);
    }

    [Fact]
    public async Task An_archived_game_uses_the_picture_named_after_the_archive_first()
    {
        var game = Archived();
        File.WriteAllBytes(Path.Combine(Share, "smw.png"), Png);
        File.WriteAllBytes(Path.Combine(Share, "Super Mario World (USA).jpg"), Jpg);
        var handler = new FakeHandler(_ => Status(HttpStatusCode.NotFound));
        var r = await Run(handler, game);
        Assert.True(r.TryGet(GameArtResolver.KeyFor(game), out var file));
        Assert.Equal(Path.Combine(Share, "smw.png"), file.Path);
        Assert.Empty(handler.Urls);
    }

    [Fact]
    public async Task An_archived_game_falls_back_to_the_picture_named_after_the_inner_file()
    {
        var game = Archived();
        Directory.CreateDirectory(Path.Combine(Share, "boxart"));
        File.WriteAllBytes(Path.Combine(Share, "boxart", "Super Mario World (USA).png"), Png);
        var handler = new FakeHandler(_ => Status(HttpStatusCode.NotFound));
        var r = await Run(handler, game);
        Assert.True(r.TryGet(GameArtResolver.KeyFor(game), out var file));
        Assert.Equal(Path.Combine(Share, "boxart", "Super Mario World (USA).png"), file.Path);
        Assert.Empty(handler.Urls);
    }

    [Fact]
    public async Task An_archived_game_finds_the_saved_art_on_the_box_by_the_inner_name()
    {
        var game = Archived();
        Directory.CreateDirectory(Path.Combine(Paths.ArtDir, "snes"));
        File.WriteAllBytes(BoxFile("Super Mario World (USA).png"), Png);
        var handler = new FakeHandler(_ => Status(HttpStatusCode.NotFound));
        var r = await Run(handler, game);
        Assert.True(r.TryGet(GameArtResolver.KeyFor(game), out var file));
        Assert.Equal(BoxFile("Super Mario World (USA).png"), file.Path);
        Assert.Empty(handler.Urls);
    }

    [Fact]
    public async Task An_archived_game_is_matched_to_libretro_by_the_inner_name_and_saved_under_the_archive_name()
    {
        var game = Archived();
        var handler = new FakeHandler(_ => Ok(Png));
        var r = await Run(handler, game);
        var url = Assert.Single(handler.Urls);
        Assert.EndsWith("/Named_Boxarts/Super%20Mario%20World%20%28USA%29.png", url);
        Assert.True(r.TryGet(GameArtResolver.KeyFor(game), out var file));
        Assert.Equal(Path.Combine(Share, "boxart", "smw.png"), file.Path);
    }

    [Fact]
    public async Task An_archived_game_is_sent_to_ScreenScraper_with_the_inner_name_size_and_crc_from_the_header()
    {
        Assert.True(Login.Save(DevId, DevPassword));
        var game = Archived(inner: "Folder/Not In The List.sfc");
        var handler = ScreenScraperWorld();
        await Run(handler, game);
        var api = Assert.Single(handler.Urls, u => u.Contains("jeuInfos"));
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(api).Query);
        Assert.Equal("Not In The List.sfc", query["romnom"]);
        Assert.Equal("1234", query["romtaille"]);
        Assert.Equal("0A0B0C0D", query["crc"]);
    }

    [Fact]
    public async Task An_archive_header_without_a_crc_sends_no_crc()
    {
        Assert.True(Login.Save(DevId, DevPassword));
        var game = Archived(inner: "Not In The List.sfc", crc: null);
        var handler = ScreenScraperWorld();
        await Run(handler, game);
        var api = Assert.Single(handler.Urls, u => u.Contains("jeuInfos"));
        Assert.DoesNotContain("crc=", api);
        Assert.Contains("romtaille=1234", api);
    }

    // ---- ScreenScraper ----------------------------------------------------------------

    private const string DevId = "devid-XYZ";
    private const string DevPassword = "devpass-SECRET";
    private const string User = "household-user";
    private const string UserPassword = "userpass-SECRET";

    private static string Medias(params (string Type, string Region, string Url)[] medias) =>
        "{\"response\":{\"jeu\":{\"medias\":[" + string.Join(',', medias.Select(m =>
            $"{{\"type\":\"{m.Type}\",\"region\":\"{m.Region}\",\"url\":\"{m.Url}\"}}")) + "]}}}";

    [Fact]
    public void The_crc_matches_the_standard_check_value()
    {
        Assert.Equal("CBF43926", GameArtFiles.Crc32Hex(new MemoryStream(Encoding.ASCII.GetBytes("123456789"))));
    }

    [Fact]
    public void The_request_carries_the_login_only_in_its_query()
    {
        var system = ArtSystems.Find("snes")!;
        var url = GameArtResolver.ScreenScraperRequest(
            "https://api.screenscraper.fr/api2/jeuInfos.php",
            new ScreenScraperLogin(DevId, DevPassword, User, UserPassword),
            system,
            "Super Mario World (USA).sfc",
            1234,
            "CBF43926");
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query);
        Assert.Equal(DevId, query["devid"]);
        Assert.Equal(DevPassword, query["devpassword"]);
        Assert.Equal("Couchbox", query["softname"]);
        Assert.Equal("json", query["output"]);
        Assert.Equal(User, query["ssid"]);
        Assert.Equal(UserPassword, query["sspassword"]);
        Assert.Equal("4", query["systemeid"]);
        Assert.Equal("rom", query["romtype"]);
        Assert.Equal("Super Mario World (USA).sfc", query["romnom"]);
        Assert.Equal("1234", query["romtaille"]);
        Assert.Equal("CBF43926", query["crc"]);

        var plain = GameArtResolver.ScreenScraperRequest("https://x.example/a", new ScreenScraperLogin(DevId, DevPassword), system, "a.sfc", null, null);
        Assert.DoesNotContain("ssid", plain);
        Assert.DoesNotContain("crc", plain);
        Assert.DoesNotContain("romtaille", plain);
    }

    [Theory]
    [InlineData("us", "https://m/us")]
    [InlineData("wor", "https://m/wor")]
    [InlineData("jp", "https://m/jp")]
    public void The_best_region_box_is_picked(string wanted, string expected)
    {
        var all = new[] { ("box-2D", "jp", "https://m/jp"), ("box-2D", "wor", "https://m/wor"), ("box-2D", "us", "https://m/us"), ("box-3D", "us", "https://m/3d") };
        var json = Medias(all.Where(m => wanted switch { "us" => true, "wor" => m.Item2 != "us", _ => m.Item2 == "jp" || m.Item1 == "box-3D" }).ToArray());
        Assert.Equal(expected, GameArtResolver.PickBox2D(json));
    }

    [Fact]
    public void Only_https_box_2d_pictures_count_and_bad_json_is_nothing()
    {
        Assert.Null(GameArtResolver.PickBox2D(Medias(("box-2D", "us", "http://m/a"))));
        Assert.Null(GameArtResolver.PickBox2D(Medias(("ss", "us", "https://m/a"))));
        Assert.Equal("https://m/z", GameArtResolver.PickBox2D(Medias(("box-2D", "xx", "https://m/z"), ("box-2D", "yy", "https://m/w"))));
        Assert.Null(GameArtResolver.PickBox2D("Erreur : Rom non trouvee"));
        Assert.Null(GameArtResolver.PickBox2D("{\"response\":{}}"));
        Assert.Null(GameArtResolver.PickBox2D("[]"));
    }

    private FakeHandler ScreenScraperWorld(Func<HttpRequestMessage, HttpResponseMessage>? api = null)
    {
        return new FakeHandler(req =>
        {
            var host = req.RequestUri!.Host;
            if (host == "raw.githubusercontent.com")
            {
                return Status(HttpStatusCode.NotFound);
            }

            if (host == "api.screenscraper.fr")
            {
                return api?.Invoke(req) ?? Text(Medias(("box-2D", "us", "https://media.screenscraper.example/pic?ssid=" + User + "&sspassword=" + UserPassword)));
            }

            return Ok(Png);
        });
    }

    [Fact]
    public async Task ScreenScraper_is_used_after_libretro_misses_and_nothing_secret_is_logged()
    {
        Assert.True(Login.Save(DevId, DevPassword, User, UserPassword));
        var game = Rom();
        var handler = ScreenScraperWorld();
        var r = await Run(handler, game);

        Assert.NotNull(r.ArtUrl(game));
        var api = Assert.Single(handler.Urls, u => u.StartsWith("https://api.screenscraper.fr/api2/jeuInfos.php?"));
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(api).Query);
        Assert.Equal(DevId, query["devid"]);
        Assert.Equal("CBF43926", query["crc"]);
        Assert.Equal("9", query["romtaille"]);
        Assert.Equal("Super Mario World (USA).sfc", query["romnom"]);

        var logs = string.Join('\n', _logs);
        foreach (var secret in new[] { DevId, DevPassword, User, UserPassword, "screenscraper.fr", "media.screenscraper" })
        {
            Assert.DoesNotContain(secret, logs);
        }

        Assert.DoesNotContain(DevPassword, Login.Load()!.ToString());
        Assert.DoesNotContain(UserPassword, Login.Load()!.ToString());
        Assert.DoesNotContain(DevPassword, string.Join('\n', Directory.EnumerateFiles(_tmp.FullName, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith("login.json"))
            .Select(f => Path.GetFileName(f))));
    }

    [Fact]
    public async Task A_big_game_file_is_sent_without_a_crc()
    {
        Assert.True(Login.Save(DevId, DevPassword));
        var game = Rom();
        var handler = ScreenScraperWorld();
        await Run(handler, game, new GameArtOptions { FileTimeout = TimeSpan.FromSeconds(5), MaxCrcBytes = 4 });
        var api = Assert.Single(handler.Urls, u => u.Contains("jeuInfos"));
        Assert.DoesNotContain("crc=", api);
        Assert.Contains("romtaille=9", api);
        Assert.DoesNotContain("ssid=", api);
    }

    [Fact]
    public async Task ScreenScraper_is_never_asked_without_a_login()
    {
        var game = Rom();
        var handler = ScreenScraperWorld();
        var r = await Run(handler, game);
        Assert.Null(r.ArtUrl(game));
        Assert.DoesNotContain(handler.Urls, u => u.Contains("screenscraper"));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.Unauthorized, true)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData((HttpStatusCode)429, false)]
    [InlineData((HttpStatusCode)430, false)]
    [InlineData((HttpStatusCode)431, false)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    public async Task ScreenScraper_errors_only_lose_that_step(HttpStatusCode code, bool remembered)
    {
        Assert.True(Login.Save(DevId, DevPassword));
        var game = Rom();
        var r = await Run(ScreenScraperWorld(_ => Status(code)), game);
        Assert.Null(r.ArtUrl(game));
        var marker = BoxFile("Super Mario World (USA).miss");
        Assert.True(File.Exists(marker));
        Assert.Contains("libretro", File.ReadAllText(marker));
        Assert.Equal(remembered, File.ReadAllText(marker).Contains("screenscraper"));
    }

    [Fact]
    public async Task Bad_json_from_ScreenScraper_is_a_miss()
    {
        Assert.True(Login.Save(DevId, DevPassword));
        var game = Rom();
        var r = await Run(ScreenScraperWorld(_ => Text("Erreur : Jeu non trouve")), game);
        Assert.Null(r.ArtUrl(game));
        Assert.Contains("screenscraper", File.ReadAllText(BoxFile("Super Mario World (USA).miss")));
    }

    [Fact]
    public async Task A_ScreenScraper_miss_is_retried_once_a_login_is_saved_later()
    {
        var game = Rom();
        // First run, no login: libretro misses.
        await Run(ScreenScraperWorld(), game);
        var marker = BoxFile("Super Mario World (USA).miss");
        Assert.DoesNotContain("screenscraper", File.ReadAllText(marker));

        // A login is saved afterwards: ScreenScraper is tried now, libretro is not (its miss is fresh).
        _now.Now += TimeSpan.FromMinutes(5);
        Assert.True(Login.Save(DevId, DevPassword));
        File.SetLastWriteTimeUtc(Login.FilePath, _now.Now.UtcDateTime - TimeSpan.FromMinutes(3));
        var h2 = ScreenScraperWorld(_ => Status(HttpStatusCode.NotFound));
        await Run(h2, game);
        Assert.Single(h2.Urls);
        Assert.Contains("jeuInfos", h2.Urls.Single());
        Assert.Contains("screenscraper", File.ReadAllText(marker));
        Assert.Contains("libretro", File.ReadAllText(marker));

        // Nothing changed since: not asked again.
        _now.Now += TimeSpan.FromMinutes(5);
        var h3 = ScreenScraperWorld();
        await Run(h3, game);
        Assert.Empty(h3.Urls);

        // The login is saved again (a new one): asked again, and this time it works.
        File.SetLastWriteTimeUtc(Login.FilePath, _now.Now.UtcDateTime + TimeSpan.FromMinutes(2));
        var h4 = ScreenScraperWorld();
        var r4 = await Run(h4, game);
        Assert.Contains(h4.Urls, u => u.Contains("jeuInfos"));
        Assert.NotNull(r4.ArtUrl(game));
    }

    [Fact]
    public async Task A_game_that_found_nothing_is_asked_again_in_the_same_run_after_a_login_is_saved()
    {
        var game = Rom();
        var handler = ScreenScraperWorld();
        var r = Make(handler);
        r.Request([game]);
        await Idle(r);
        Assert.Null(r.ArtUrl(game));

        _now.Now += TimeSpan.FromMinutes(5);
        Assert.True(Login.Save(DevId, DevPassword));
        File.SetLastWriteTimeUtc(Login.FilePath, _now.Now.UtcDateTime - TimeSpan.FromMinutes(3));
        r.Request([game]);
        await Idle(r);
        Assert.NotNull(r.ArtUrl(game));
    }

    // ---- the endpoint ----------------------------------------------------------------

    private static DefaultHttpContext Context(out MemoryStream body)
    {
        var ctx = new DefaultHttpContext();
        body = new MemoryStream();
        ctx.Response.Body = body;
        return ctx;
    }

    [Fact]
    public async Task The_endpoint_serves_known_keys_with_type_and_cache_headers()
    {
        var game = Rom();
        var r = await Run(new FakeHandler(_ => Ok(Png)), game);
        var ctx = Context(out var body);
        await GameArtEndpoint.ServeAsync(ctx, r, GameArtResolver.KeyFor(game), TimeSpan.FromSeconds(5));
        Assert.Equal(200, ctx.Response.StatusCode);
        Assert.Equal("image/png", ctx.Response.ContentType);
        Assert.Equal("private, max-age=3600", ctx.Response.Headers.CacheControl.ToString());
        Assert.Equal(Png, body.ToArray());
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("../../etc/passwd")]
    [InlineData("/etc/passwd")]
    [InlineData("")]
    public async Task The_endpoint_answers_404_for_an_unknown_key_and_never_reads_a_path(string key)
    {
        var r = Make(new FakeHandler(_ => Ok(Png)));
        var ctx = Context(out var body);
        await GameArtEndpoint.ServeAsync(ctx, r, key, TimeSpan.FromSeconds(1));
        Assert.Equal(404, ctx.Response.StatusCode);
        Assert.Equal(0, body.Length);
    }

    [Fact]
    public async Task The_endpoint_answers_404_when_the_picture_has_gone()
    {
        var game = Rom();
        var r = await Run(new FakeHandler(_ => Ok(Png)), game);
        Assert.True(r.TryGet(GameArtResolver.KeyFor(game), out var file));
        File.Delete(file.Path);
        var ctx = Context(out _);
        await GameArtEndpoint.ServeAsync(ctx, r, GameArtResolver.KeyFor(game), TimeSpan.FromSeconds(5));
        Assert.Equal(404, ctx.Response.StatusCode);
    }

    [Fact]
    public void Keys_do_not_show_the_path_and_differ_per_game()
    {
        var a = Rom();
        var b = Rom("Contra (USA).sfc");
        Assert.NotEqual(GameArtResolver.KeyFor(a), GameArtResolver.KeyFor(b));
        Assert.Matches("^[0-9a-f]{24}$", GameArtResolver.KeyFor(a));
    }
}

public class ScreenScraperLoginTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-ss-");

    public void Dispose() => _tmp.Delete(recursive: true);

    private string File_ => Path.Combine(_tmp.FullName, "screenscraper", "login.json");

    [Fact]
    public void A_login_is_saved_loaded_and_removed()
    {
        var store = new ScreenScraperLoginStore(File_);
        Assert.False(store.HasLogin);
        Assert.Null(store.Load());
        Assert.Null(store.SavedAt);

        Assert.True(store.Save("dev", "devpw", "me", "mepw"));
        Assert.True(store.HasLogin);
        var login = store.Load()!;
        Assert.Equal(("dev", "devpw", "me", "mepw"), (login.DevId, login.DevPassword, login.User, login.UserPassword));
        Assert.NotNull(store.SavedAt);

        Assert.True(store.Save("dev2", "devpw2"));
        Assert.Null(store.Load()!.User);
        Assert.Equal("dev2", store.Load()!.DevId);

        store.Remove();
        Assert.False(store.HasLogin);
        store.Remove();
        Assert.Equal(["screenscraper"], Directory.GetDirectories(_tmp.FullName).Select(Path.GetFileName).ToArray());
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(File_)!));
    }

    [Theory]
    [InlineData("", "pw", null, null)]
    [InlineData("dev", "", null, null)]
    [InlineData("dev", "pw", "user", null)]
    [InlineData("dev", "pw", null, "pw")]
    public void An_incomplete_login_is_refused(string dev, string pw, string? user, string? userPw)
    {
        var store = new ScreenScraperLoginStore(File_);
        Assert.False(store.Save(dev, pw, user, userPw));
        Assert.False(store.HasLogin);
    }

    [Fact]
    public void A_broken_file_is_no_login()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
        File.WriteAllText(File_, "{ not json");
        Assert.Null(new ScreenScraperLoginStore(File_).Load());
        File.WriteAllText(File_, "{\"DevId\":\"\",\"DevPassword\":\"x\"}");
        Assert.Null(new ScreenScraperLoginStore(File_).Load());
    }

    [Fact]
    public void The_text_form_never_shows_a_password()
    {
        var login = new ScreenScraperLogin("dev-id-1", "dev-pw-secret", "user-1", "user-pw-secret");
        var text = login.ToString() + $"{login}";
        Assert.DoesNotContain("secret", text);
        Assert.DoesNotContain("dev-id-1", text);
    }

    [Fact]
    public void The_folder_and_file_are_private_to_the_launcher_user()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var store = new ScreenScraperLoginStore(File_);
        Assert.True(store.Save("dev", "pw"));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(File_)!));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(File_));
        Assert.True(store.Save("dev", "pw2"));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(File_));
    }
}

public class GameScannerArtFolderTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-scan-");

    public void Dispose() => _tmp.Delete(recursive: true);

    [Fact]
    public async Task Picture_folders_are_not_searched_for_games()
    {
        var systems = TestCatalog.Build().Find("games")!.GameSystems;
        foreach (var dir in new[] { "boxart", "Images", "MEDIA", "covers", "downloaded_images", "real", "real/boxart" })
        {
            Directory.CreateDirectory(Path.Combine(_tmp.FullName, dir));
            File.WriteAllText(Path.Combine(_tmp.FullName, dir, "In " + dir.Replace('/', '-') + ".nes"), "x");
        }

        var result = await GameScanner.ScanAsync(_tmp.FullName, systems);
        Assert.Equal(["In real"], result.Games.Select(g => g.Title).ToArray());
    }

    [Fact]
    public void A_game_keeps_its_whole_file_name_for_art()
    {
        var game = new GameEntry("Super Mario World", "snes", "SNES", "c", "/g/SNES/Super Mario World (USA) [!].sfc");
        Assert.Equal("Super Mario World (USA) [!]", game.FileBase);
        Assert.Equal("Super Mario World (USA) [!].sfc", game.FileName);
    }
}
