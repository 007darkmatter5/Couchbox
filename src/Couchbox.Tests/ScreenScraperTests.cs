using Couchbox.Games;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Games;
using Xunit;

namespace Couchbox.Tests;

public class ScreenScraperTests
{
    [Fact]
    public void The_request_uses_the_household_id_and_no_baked_in_one()
    {
        var url = ScreenScraper.InfoUrl(new ScrapeRequest(
            "household", "secret-word", null, null, "snes", "Quest", 0x1234abcd, 4096, null));
        Assert.NotNull(url);
        Assert.StartsWith("https://api.screenscraper.fr/api2/jeuInfos.php?", url);
        Assert.Contains("devid=household", url);
        Assert.Contains("devpassword=secret-word", url);
        Assert.Contains("softname=Couchbox", url);
        Assert.Contains("systemeid=4", url);
        Assert.Contains("crc=1234abcd", url);
        Assert.DoesNotContain("ssid=", url);
        Assert.Null(ScreenScraper.InfoUrl(new ScrapeRequest("", "", null, null, "snes", "Quest", null, null, null)));
    }

    [Fact]
    public void A_reply_fills_the_text_and_points_at_box_art()
    {
        const string json = """
            {"response":{"jeu":{
              "dates":[{"region":"us","text":"1994"}],
              "joueurs":{"text":"2"},
              "genres":[{"noms":[{"langue":"en","text":"Platform"}]}],
              "classifications":[{"type":"ESRB","text":"E"}],
              "medias":[
                {"type":"box-2D","url":"https://example.test/box.png"},
                {"type":"ss","url":"https://example.test/snap.jpg"}
              ]
            }}}
            """;
        var parsed = ScreenScraper.Parse(json);
        Assert.NotNull(parsed);
        Assert.Equal(1994, parsed.Year);
        Assert.Equal(2, parsed.Players);
        Assert.Equal("Platform", parsed.Genre);
        Assert.Equal("E", parsed.Rating);
        Assert.Equal("https://example.test/box.png", parsed.BoxUrl);
        Assert.Equal("https://example.test/snap.jpg", parsed.SnapUrl);
        Assert.Null(ScreenScraper.Parse("{\"response\":{}}"));
    }

    [Fact]
    public void Saved_credentials_keep_the_password_in_the_file_only()
    {
        var path = Path.Combine(Path.GetTempPath(), "couchbox-ss-" + Guid.NewGuid().ToString("N"));
        ScreenScraperStore.Write(path, "household", "secret-word", "", "");
        var text = File.ReadAllText(path);
        Assert.Contains("devpassword=secret-word", text);
        Assert.True(ScreenScraperStore.IsSaved(path));
        Assert.False(ScreenScraperStore.IsSaved(path + ".missing"));
    }

    [Fact]
    public async Task Libretro_art_stays_when_screenscraper_adds_the_text()
    {
        var root = Path.Combine(Path.GetTempPath(), "couchbox-ss-art-" + Guid.NewGuid().ToString("N"));
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2 };
        ScrapeResult? seen = null;
        var http = new HttpClient(new Handler(url =>
        {
            if (url.Contains("Named_Boxarts", StringComparison.Ordinal))
            {
                return (png, null);
            }

            if (url.Contains("jeuInfos.php", StringComparison.Ordinal))
            {
                return (null, """{"response":{"jeu":{"dates":[{"region":"us","text":"1991"}],"medias":[{"type":"box-2D","url":"https://example.test/other.png"}]}}}""");
            }

            return (null, null);
        }));
        try
        {
            var fetcher = new ArtFetcher(http);
            var request = new ScrapeRequest("household", "secret-word", null, null, "snes", "Quest", null, null, hit => seen = hit);
            fetcher.Enqueue("quest", "Nintendo - Super Nintendo Entertainment System", "Quest", root, request);
            await Task.Delay(500);
            Assert.Equal(1991, seen?.Year);
            Assert.True(File.Exists(ArtFetcher.ArtPath(root, "quest")));
            Assert.Equal(png, await File.ReadAllBytesAsync(ArtFetcher.ArtPath(root, "quest")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void The_pad_can_save_a_developer_id_without_showing_the_password_as_a_label()
    {
        var pad = new ScreenScraperPad();
        pad.Apply(NavCommand.Select);
        Assert.True(pad.KeyboardOpen);
        pad.Focus("key:a");
        pad.Apply(NavCommand.Select);
        pad.Focus("key:done");
        pad.Apply(NavCommand.Select);
        Assert.False(pad.KeyboardOpen);
        Assert.Contains("a", pad.Targets().Single(item => item.Id == "ss-dev").Label);
        pad.Apply(NavCommand.Down);
        Assert.Equal("ss-devpass", pad.FocusId);
        Assert.Equal("Developer password", pad.Targets().Single(item => item.Id == "ss-devpass").Label);
    }

    [Fact]
    public void Every_named_core_has_a_pinned_checksum()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        FileInfo? lockFile = null;
        while (dir is not null && lockFile is null)
        {
            var candidate = Path.Combine(dir.FullName, "config", "cores.lock");
            if (File.Exists(candidate))
            {
                lockFile = new FileInfo(candidate);
            }

            dir = dir.Parent;
        }

        Assert.NotNull(lockFile);
        var pinned = File.ReadAllLines(lockFile.FullName)
            .Select(line => line.Split(' ', 2)[0])
            .ToHashSet(StringComparer.Ordinal);
        foreach (var core in RetroArchPlan.CoreLibraries)
        {
            Assert.Contains(core, pinned);
        }
    }

    private sealed class Handler : HttpMessageHandler
    {
        private readonly Func<string, (byte[]? Bytes, string? Text)> _reply;

        public Handler(Func<string, (byte[]? Bytes, string? Text)> reply) => _reply = reply;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (bytes, text) = _reply(request.RequestUri?.AbsoluteUri ?? "");
            if (bytes is null && text is null)
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
            }

            var message = new HttpResponseMessage(System.Net.HttpStatusCode.OK);
            message.Content = bytes is not null
                ? new ByteArrayContent(bytes)
                : new StringContent(text ?? "");
            return Task.FromResult(message);
        }
    }
}
