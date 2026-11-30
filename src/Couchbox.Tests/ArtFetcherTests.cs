using Couchbox.Games;
using Xunit;

namespace Couchbox.Tests;

public class ArtFetcherTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0];

    [Fact]
    public void Thumbnail_urls_use_the_libretro_server_and_the_canonical_name()
    {
        var url = ArtFetcher.BoxUrl("Nintendo - Super Nintendo Entertainment System", "Quest (USA)");
        Assert.StartsWith("https://thumbnails.libretro.com/", url);
        Assert.Contains("Named_Boxarts", url);
        Assert.Contains("Nintendo%20-%20Super%20Nintendo%20Entertainment%20System", url);
        Assert.Contains("Quest%20%28USA%29.png", url);
        Assert.Contains("Named_Snaps", ArtFetcher.SnapUrl("Sony - PlayStation", "Saga"));
    }

    [Fact]
    public async Task A_box_is_saved_and_a_miss_falls_through_to_a_snap()
    {
        var root = Path.Combine(Path.GetTempPath(), "couchbox-art-" + Guid.NewGuid().ToString("N"));
        try
        {
            var box = new ArtFetcher(Client(url => url.Contains("Named_Boxarts") ? Png : null));
            box.Enqueue("quest", "Nintendo - Super Nintendo Entertainment System", "Quest (USA)", root);
            var snap = new ArtFetcher(Client(url => url.Contains("Named_Snaps") ? Png : null));
            snap.Enqueue("saga", "Sony - PlayStation", "Saga (USA)", root);
            var none = new ArtFetcher(Client(_ => null));
            none.Enqueue("wave", "Nintendo - Wii", "Wave (USA)", root);
            await Task.Delay(400);
            Assert.True(File.Exists(ArtFetcher.ArtPath(root, "quest")));
            Assert.True(File.Exists(ArtFetcher.ArtPath(root, "saga")));
            Assert.False(File.Exists(ArtFetcher.ArtPath(root, "wave")));
            Assert.True(File.Exists(ArtFetcher.ArtPath(root, "wave") + ".miss"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Only_two_downloads_run_at_once()
    {
        var current = 0;
        var max = 0;
        var release = new TaskCompletionSource();
        var http = Client(_ => null, async () =>
        {
            var now = Interlocked.Increment(ref current);
            int seen;
            do
            {
                seen = max;
            }
            while (Interlocked.CompareExchange(ref max, Math.Max(seen, now), seen) != seen);
            await release.Task;
            Interlocked.Decrement(ref current);
            return Png;
        });
        var fetcher = new ArtFetcher(http);
        var root = Path.Combine(Path.GetTempPath(), "couchbox-art-" + Guid.NewGuid().ToString("N"));
        try
        {
            fetcher.Enqueue("a", "Nintendo - NES", "A", root);
            fetcher.Enqueue("b", "Nintendo - NES", "B", root);
            fetcher.Enqueue("c", "Nintendo - NES", "C", root);
            await Task.Delay(200);
            Assert.Equal(2, Volatile.Read(ref max));
            release.TrySetResult();
            await Task.Delay(400);
            Assert.True(File.Exists(ArtFetcher.ArtPath(root, "c")));
        }
        finally
        {
            release.TrySetResult();
            Directory.Delete(root, true);
        }
    }

    private static HttpClient Client(Func<string, byte[]?> body, Func<Task<byte[]?>>? gate = null)
    {
        return new HttpClient(new Stub(async request =>
        {
            var bytes = gate is null ? body(request.RequestUri!.AbsoluteUri) : await gate();
            return bytes is null
                ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
                : new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bytes),
                };
        }));
    }

    private sealed class Stub(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handle(request);
    }
}
