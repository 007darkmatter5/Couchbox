namespace Couchbox.Launcher.Look;

/// <summary>
/// GET /look/background: the Home background picture. The kiosk browser may only load from the launcher itself,
/// so the launcher serves it. No path comes from the request: it is the one fixed file, or a 404.
/// </summary>
public static class LookEndpoint
{
    public static void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/look/background", (HttpContext ctx, LookStore store) => ServeAsync(ctx, store));

    public static async Task ServeAsync(HttpContext ctx, LookStore store)
    {
        var picture = store.Current;
        if (picture is null)
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var etag = "\"" + picture.Version + "\"";
        ctx.Response.Headers.ETag = etag;
        ctx.Response.Headers.CacheControl = "no-cache";

        if (Matches(ctx.Request.Headers.IfNoneMatch.ToString(), etag))
        {
            ctx.Response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }

        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(picture.Path, ctx.RequestAborted);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ctx.Response.Headers.Remove("ETag");
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        ctx.Response.StatusCode = StatusCodes.Status200OK;
        ctx.Response.ContentType = picture.ContentType;
        ctx.Response.ContentLength = bytes.Length;
        await ctx.Response.Body.WriteAsync(bytes, ctx.RequestAborted);
    }

    private static bool Matches(string header, string etag)
    {
        foreach (var part in header.Split(','))
        {
            var tag = part.Trim();
            if (tag == "*" || tag == etag || tag == "W/" + etag)
            {
                return true;
            }
        }

        return false;
    }
}
