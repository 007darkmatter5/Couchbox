using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Couchbox.Apps.Media;

/// <summary>Raised when code tries to send something a read-only service must never receive. It is a bug if it ever happens; tests prove it can't pass.</summary>
public sealed class ReadOnlyViolationException(string message) : InvalidOperationException(message);

/// <summary>
/// The one gate every call to a service goes through. Radarr, Sonarr, Lidarr, SABnzbd and qBittorrent only ever get GET (qBittorrent's sign-in POST is the single
/// exception); Seerr gets GET and the one POST that creates a request. Anything else throws before it leaves the box.
/// </summary>
public sealed class ReadOnlyHandler(HttpMessageHandler inner, Func<HttpRequestMessage, bool> allowWrite) : DelegatingHandler(inner)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get && !allowWrite(request))
        {
            throw new ReadOnlyViolationException("Media only reads from this service: " + request.Method.Method + " is not allowed.");
        }

        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>An answer from a service: how it went and the body (limited in size). Never has the address or a key in it.</summary>
public sealed record Reply(bool Reached, HttpStatusCode Status, string Body, string? SetCookie = null)
{
    public bool Success => Reached && (int)Status is >= 200 and < 300;

    public bool Redirect => Reached && (int)Status is 301 or 302 or 307 or 308;

    public bool Rejected => Reached && Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;

    public JsonNode? Json
    {
        get
        {
            try
            {
                return Body.Length == 0 ? null : JsonNode.Parse(Body);
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }
    }
}

/// <summary>What each service client has in common: the connection it reads from, a short timeout, and answers that carry no secrets.</summary>
public abstract class ServiceClient
{
    public const int MaxBody = 8 * 1024 * 1024;

    public const string UserAgent = "Couchbox-Media/1.2";

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    private readonly Func<MediaConnection?> _connection;
    private readonly HttpClient _http;

    protected ServiceClient(MediaService service, Func<MediaConnection?> connection, HttpMessageHandler? handler, TimeSpan? timeout = null)
    {
        Service = service;
        _connection = connection;
        Timeout = timeout ?? DefaultTimeout;
        var inner = handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(3), UseCookies = false };
        _http = new HttpClient(new ReadOnlyHandler(inner, AllowWrite), disposeHandler: handler is null) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        // An empty .NET User-Agent can get a 403 from Cloudflare and other reverse proxies.
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
    }

    public MediaService Service { get; }

    public TimeSpan Timeout { get; }

    public MediaConnection? Connection => _connection();

    public bool Configured => _connection() is not null;

    /// <summary>The only write each service may receive (null: none).</summary>
    protected virtual bool AllowWrite(HttpRequestMessage request) => false;

    protected string BasePath => _connection()?.BasePath ?? "";

    protected async Task<Reply> SendAsync(HttpRequestMessage request, CancellationToken ct, MediaConnection? connection = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            using var buffer = new MemoryStream();
            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await body.ReadAsync(chunk, timeout.Token)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > MaxBody)
                {
                    return new Reply(false, response.StatusCode, "");
                }
            }

            var cookie = response.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies.FirstOrDefault() : null;
            return new Reply(true, response.StatusCode, Encoding.UTF8.GetString(buffer.ToArray()), cookie);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException && e is not ReadOnlyViolationException)
        {
            if (e is OperationCanceledException && ct.IsCancellationRequested)
            {
                throw;
            }

            return new Reply(false, 0, "");
        }
    }

    protected static ServiceHealth HealthOf(Reply reply) => !reply.Reached ? ServiceHealth.CantReach : reply.Rejected ? ServiceHealth.KeyRejected : ServiceHealth.CantReach;

    /// <summary>For Test connection: like HealthOf, but a redirect is told apart so the page can say what to do about it.</summary>
    protected static ServiceHealth StatusHealthOf(Reply reply) => reply.Redirect ? ServiceHealth.Redirected : HealthOf(reply);

    // ---- small readers for the services' JSON -----------------------------------------------------------------------------

    protected static string? Str(JsonNode? n, string name) => n?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    protected static double? Num(JsonNode? n, string name)
    {
        if (n?[name] is not JsonValue v)
        {
            return null;
        }

        if (v.TryGetValue<double>(out var d))
        {
            return d;
        }

        return v.TryGetValue<string>(out var s) && double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    protected static long? Long(JsonNode? n, string name) => Num(n, name) is { } d ? (long)d : null;

    protected static bool Bool(JsonNode? n, string name) => n?[name] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    protected static DateTimeOffset? Date(JsonNode? n, string name) =>
        Str(n, name) is { } s && DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    protected static JsonArray? Items(JsonNode? root) => root switch
    {
        JsonArray a => a,
        JsonObject o when o["records"] is JsonArray r => r,
        _ => null,
    };

    /// <summary>"01:02:03" or "1.02:03:04" or "0:08:12" to a span; null when empty or unreadable.</summary>
    public static TimeSpan? ParseSpan(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var t = text.Trim();
        if (TimeSpan.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out var span))
        {
            return span;
        }

        var parts = t.Split(':');
        if (parts.Length == 3 && int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var m) && int.TryParse(parts[2], out var s))
        {
            return new TimeSpan(h, m, s);
        }

        return null;
    }

    protected static string Escape(string text) => Uri.EscapeDataString(text);
}
