using System.Net;
using System.Text.RegularExpressions;

namespace Couchbox.Apps.Home;

/// <summary>
/// Camera pictures for the TV page. The browser only ever asks the launcher (/home-data/camera/camera.front_door); the launcher asks Home Assistant with the token
/// and hands back the picture. The token never leaves this class and is never put in an address the browser can see.
/// </summary>
public sealed class CameraProxy
{
    public static readonly Regex EntityPattern = new("^camera\\.[a-z0-9_]{1,80}$", RegexOptions.CultureInvariant);

    public const int MaxStillBytes = 8 * 1024 * 1024;

    private readonly Func<HaConnection?> _connection;
    private readonly HttpClient _http;

    public CameraProxy(Func<HaConnection?> connection, HttpMessageHandler? handler = null)
    {
        _connection = connection;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5) }, disposeHandler: handler is null)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    /// <summary>The current picture: bytes and type, or null when the camera has none (off, unknown name, Home Assistant away).</summary>
    public async Task<(byte[] Bytes, string Type)?> StillAsync(string entity, CancellationToken ct)
    {
        if (!EntityPattern.IsMatch(entity) || _connection() is not { } connection)
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, connection.Api("/api/camera_proxy/" + entity));
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + connection.Token);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return null;
            }

            var type = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!type.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            using var buffer = new MemoryStream();
            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await body.ReadAsync(chunk, timeout.Token)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > MaxStillBytes)
                {
                    return null;
                }
            }

            return (buffer.ToArray(), type);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            return null;
        }
    }

    /// <summary>The moving picture (Home Assistant's MJPEG stream), copied through as it arrives. False when it could not start.</summary>
    public async Task<bool> StreamAsync(string entity, HttpResponse output, CancellationToken ct)
    {
        if (!EntityPattern.IsMatch(entity) || _connection() is not { } connection)
        {
            return false;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, connection.Api("/api/camera_proxy_stream/" + entity));
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + connection.Token);
            using var first = CancellationTokenSource.CreateLinkedTokenSource(ct);
            first.CancelAfter(TimeSpan.FromSeconds(8));
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, first.Token);
            var type = response.Content.Headers.ContentType?.ToString() ?? "";
            if (response.StatusCode != HttpStatusCode.OK || !type.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            output.ContentType = type;
            output.Headers.CacheControl = "no-store";
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            var chunk = new byte[32 * 1024];
            int read;
            while ((read = await body.ReadAsync(chunk, ct)) > 0)
            {
                await output.Body.WriteAsync(chunk.AsMemory(0, read), ct);
                await output.Body.FlushAsync(ct);
            }

            return true;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            return output.HasStarted;
        }
    }
}

/// <summary>The launcher's own addresses for camera pictures (loopback only; the TV browser is the only client).</summary>
public sealed class HomeEndpoints(CameraProxy cameras) : Couchbox.Launcher.Apps.IAppEndpoints
{
    public static string CameraUrl(string entity) => "/home-data/camera/" + entity;

    public static string StreamUrl(string entity) => "/home-data/stream/" + entity;

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/home-data/camera/{entity}", async (HttpContext ctx, string entity) =>
        {
            var still = await cameras.StillAsync(entity, ctx.RequestAborted);
            if (still is null)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            ctx.Response.ContentType = still.Value.Type;
            ctx.Response.Headers.CacheControl = "no-store";
            await ctx.Response.Body.WriteAsync(still.Value.Bytes, ctx.RequestAborted);
        });

        app.MapGet("/home-data/stream/{entity}", async (HttpContext ctx, string entity) =>
        {
            if (!await cameras.StreamAsync(entity, ctx.Response, ctx.RequestAborted) && !ctx.Response.HasStarted)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            }
        });
    }
}
