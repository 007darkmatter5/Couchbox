namespace Couchbox.Launcher.Apps;

/// <summary>
/// GET /games-art/KEY: a saved picture, by the opaque key the page was given. The request never names a
/// path: the key is looked up in memory, and an unknown key is a 404.
/// </summary>
public static class GameArtEndpoint
{
    public const int MaxServeBytes = 20 * 1024 * 1024;
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);

    public static void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/games-art/{key}", (HttpContext ctx, GameArtResolver art, string key) => ServeAsync(ctx, art, key, ReadTimeout));

    public static async Task ServeAsync(HttpContext ctx, GameArtResolver art, string key, TimeSpan timeout)
    {
        if (!art.TryGet(key, out var file))
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        // A share can hang: the read runs on a pool thread and we answer 503 if it does not come back.
        var read = Task.Run(() =>
        {
            try
            {
                using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return stream.Length > MaxServeBytes ? null : ReadAll(stream);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        });
        var done = await Task.WhenAny(read, Task.Delay(timeout, ctx.RequestAborted));
        if (done != read)
        {
            ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        var bytes = await read;
        if (bytes is null)
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        ctx.Response.StatusCode = StatusCodes.Status200OK;
        ctx.Response.ContentType = file.ContentType;
        ctx.Response.ContentLength = bytes.Length;
        ctx.Response.Headers.CacheControl = "private, max-age=3600";
        await ctx.Response.Body.WriteAsync(bytes, ctx.RequestAborted);
    }

    private static byte[] ReadAll(FileStream stream)
    {
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }
}
