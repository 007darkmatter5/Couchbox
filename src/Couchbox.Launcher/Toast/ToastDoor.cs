using System.Text;
using System.Text.Json;
using Couchbox.Launcher.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Hosting;

namespace Couchbox.Launcher.Toast;

/// <summary>
/// The home-network listener for notifications (port 8765): a small web host of its own, open only while Notifications are on.
/// Every request must come from a home-network address and carry the token. 64 KB body limit, 60 requests a minute per address,
/// and an address that keeps sending wrong tokens is turned away for a minute.
/// </summary>
public sealed class ToastDoor
{
    public const int BodyLimit = 64 * 1024;
    public const int RequestsPerMinute = 60;
    public const int WrongTokensPerMinute = 10;

    private readonly ToastService _service;
    private readonly ToastTokenStore _tokens;
    private readonly ToastRateLimiter _requests;
    private readonly ToastRateLimiter _failures;
    private WebApplication? _app;

    public ToastDoor(ToastService service, ToastTokenStore tokens, TimeProvider? time = null)
    {
        _service = service;
        _tokens = tokens;
        _requests = new ToastRateLimiter(RequestsPerMinute, null, time);
        _failures = new ToastRateLimiter(WrongTokensPerMinute, null, time);
    }

    public bool IsOpen => _app is not null;

    /// <summary>Opens the port. Null when it worked, else a plain sentence for the settings page.</summary>
    public async Task<string?> StartAsync(int port)
    {
        await StopAsync();
        WebApplication? app = null;
        try
        {
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
            builder.WebHost.UseSetting(WebHostDefaults.ServerUrlsKey, string.Empty);
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.AddServerHeader = false;
                options.Limits.MaxRequestBodySize = BodyLimit;
                options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(20);
                options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
                options.ListenAnyIP(port);
            });
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(2));
            app = builder.Build();
            Map(app);
            await app.StartAsync();
            _app = app;
            return null;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-launcher: notifications: could not listen on port {port}: {e.GetType().Name}");
            if (app is not null)
            {
                try
                {
                    await app.DisposeAsync();
                }
                catch (Exception)
                {
                    // Already failed.
                }
            }

            return $"Notifications could not start. Port {port} may be busy or not allowed.";
        }
    }

    public async Task StopAsync()
    {
        var app = Interlocked.Exchange(ref _app, null);
        if (app is null)
        {
            return;
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await app.StopAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    private void Map(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            var remote = context.Connection.RemoteIpAddress;
            if (!PrivateAddress.IsPrivate(remote))
            {
                await Reply(context, 403, new { ok = false, error = "Only the home network may use this." });
                return;
            }

            var who = remote!.IsIPv4MappedToIPv6 ? remote.MapToIPv4().ToString() : remote.ToString();
            if (_failures.IsOver(who))
            {
                context.Response.Headers.RetryAfter = _failures.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                await Reply(context, 429, new { ok = false, error = "Too many wrong tokens. Try again in a minute." });
                return;
            }

            if (!_requests.Allow(who))
            {
                context.Response.Headers.RetryAfter = _requests.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                await Reply(context, 429, new { ok = false, error = "Slow down: too many requests." });
                return;
            }

            if (!ToastAuth.IsAuthorized(_tokens, context.Request.Headers, context.Request.Query))
            {
                _failures.Note(who);
                await Task.Delay(150);
                context.Response.Headers.WWWAuthenticate = "Basic realm=\"Couchbox\"";
                await Reply(context, 401, new { ok = false, error = "Missing or wrong token." });
                return;
            }

            await next();
        });

        app.MapGet("/api/v1/health", () => Results.Json(new { ok = true, enabled = _service.Settings.Enabled }));
        app.MapPost("/api/v1/toast", async (HttpContext c) =>
        {
            var json = await ReadJsonAsync(c);
            if (json.Failure is { } failure)
            {
                return failure;
            }

            var request = GenericPayload.Parse(json.Root, out var why);
            return request is null
                ? Json(400, new { ok = false, error = why })
                : Answer(_service.Post(request));
        });
        foreach (var path in new[] { "/api/v1/webhook/arr", "/api/v1/webhook/radarr", "/api/v1/webhook/sonarr", "/api/v1/webhook/lidarr" })
        {
            var hint = path.EndsWith("radarr", StringComparison.Ordinal) ? ToastSource.Radarr
                : path.EndsWith("sonarr", StringComparison.Ordinal) ? ToastSource.Sonarr
                : path.EndsWith("lidarr", StringComparison.Ordinal) ? ToastSource.Lidarr
                : ToastSource.Other;
            app.MapPost(path, async (HttpContext c) =>
            {
                var json = await ReadJsonAsync(c);
                if (json.Failure is { } failure)
                {
                    return failure;
                }

                var parsed = ArrPayloads.Parse(json.Root, hint);
                if (parsed.Request is null)
                {
                    // Health, rename, deletes, grabs and anything unknown: acknowledged, nothing shown.
                    return Json(200, new { ok = true, shown = false, status = "suppressed", reason = parsed.Reason });
                }

                return Answer(_service.Post(parsed.Request));
            });
        }

        app.MapFallback(async (HttpContext c) =>
        {
            await Reply(c, c.Request.Path.StartsWithSegments("/api/v1") ? 405 : 404, new { ok = false, error = "Not found." });
        });
    }

    private static IResult Answer(ToastResult r) =>
        Json(200, new { ok = true, shown = r.Shown, status = r.Status.ToString().ToLowerInvariant(), reason = r.Reason, queued = r.Queued });

    private static IResult Json(int status, object body) => Results.Text(JsonSerializer.Serialize(body), "application/json", Encoding.UTF8, status);

    private static Task Reply(HttpContext c, int status, object body)
    {
        c.Response.StatusCode = status;
        c.Response.ContentType = "application/json";
        return c.Response.WriteAsync(JsonSerializer.Serialize(body));
    }

    private sealed record JsonBody(JsonElement Root, IResult? Failure);

    /// <summary>Reads at most 64 KB. 413 when bigger, 415 for a type that is not JSON or plain text, 400 for text that is not JSON.</summary>
    private static async Task<JsonBody> ReadJsonAsync(HttpContext c)
    {
        var type = c.Request.ContentType ?? "";
        if (type.Length > 0 && !type.Contains("json", StringComparison.OrdinalIgnoreCase) && !type.StartsWith("text/plain", StringComparison.OrdinalIgnoreCase))
        {
            return new JsonBody(default, Json(415, new { ok = false, error = "Send JSON (Content-Type: application/json)." }));
        }

        if (c.Request.ContentLength is { } length && length > BodyLimit)
        {
            return new JsonBody(default, Json(413, new { ok = false, error = "Too big." }));
        }

        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int n;
        while ((n = await c.Request.Body.ReadAsync(buffer)) > 0)
        {
            ms.Write(buffer, 0, n);
            if (ms.Length > BodyLimit)
            {
                return new JsonBody(default, Json(413, new { ok = false, error = "Too big." }));
            }
        }

        try
        {
            using var doc = JsonDocument.Parse(ms.ToArray(), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 32 });
            return new JsonBody(doc.RootElement.Clone(), null);
        }
        catch (JsonException)
        {
            return new JsonBody(default, Json(400, new { ok = false, error = "That is not JSON." }));
        }
    }
}
