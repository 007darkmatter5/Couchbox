using System.Net;

namespace Couchbox.Launcher.Look;

/// <summary>Every limit of rotating backgrounds in one place, so they are easy to find and to test.</summary>
public static class RotationLimits
{
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);
    public const int MaxJsonBytes = 2 * 1024 * 1024;
    public const int MaxPictureBytes = BackgroundImage.MaxFileBytes;
    public const int MaxRedirects = 3;

    // Cache bounds.
    public const int MaxCachedPictures = 50;
    public const long MaxCacheBytes = 300L * 1024 * 1024;
    public const int PrefetchAhead = 5;
    public const int RememberShown = 30;

    // Never fill the disk: nothing is downloaded or copied below the larger of these two.
    public const long MinFreeBytes = 1024L * 1024 * 1024;
    public const double MinFreeFraction = 0.10;

    // Back-off after a refusal or a network error: 30 minutes, doubling up to 6 hours.
    public static readonly TimeSpan FirstBackoff = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(6);

    // Per source: the least gap between calls and the most calls in an hour.
    public static readonly TimeSpan NasaGap = TimeSpan.FromSeconds(3);
    public const int NasaPerHour = 120;
    public static readonly TimeSpan WikimediaGap = TimeSpan.FromSeconds(3);
    public const int WikimediaPerHour = 60;
    public static readonly TimeSpan UnsplashGap = TimeSpan.FromSeconds(10);
    public const int UnsplashSearchesPerHour = 10;
    public const int UnsplashCallsPerHour = 30; // searches and "picture shown" pings together; the free key allows 50
    public static readonly TimeSpan PexelsGap = TimeSpan.FromSeconds(5);
    public const int PexelsPerHour = 20;

    // The loop looks about once a minute; a short wait while the stash is still filling up.
    public static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan FillingTick = TimeSpan.FromSeconds(3);

    /// <summary>The only places a source may talk to, per source. Redirects must stay inside the same list.</summary>
    public static IReadOnlyList<string> Hosts(RotationSourceKind kind) => kind switch
    {
        RotationSourceKind.Nasa => ["images-api.nasa.gov", "images-assets.nasa.gov"],
        RotationSourceKind.Wikimedia => ["commons.wikimedia.org", "upload.wikimedia.org", "thumb.wikimedia.org"],
        RotationSourceKind.Unsplash => ["api.unsplash.com", "images.unsplash.com"],
        RotationSourceKind.Pexels => ["api.pexels.com", "images.pexels.com"],
        _ => [],
    };
}

/// <summary>What one request gave back. Status 0 means the network failed; -1 means we refused it ourselves (a host, a redirect or a size that is not allowed).</summary>
public sealed record RotationReply(int Status, byte[]? Body)
{
    public bool Ok => Status is >= 200 and < 300 && Body is not null;

    /// <summary>The kinds of answer that mean "slow down": too many requests, refused, a server problem or no network.</summary>
    public bool ShouldBackOff => Status is 0 or 403 or 429 or >= 500;
}

/// <summary>
/// The one way rotating backgrounds talk to the internet: https only, only to the hosts of the source, redirects only to
/// those hosts, a time limit on every request, and a size limit on every answer. Sends the same descriptive User-Agent
/// everywhere. Never logs a URL, a header or an answer.
/// </summary>
public sealed class RotationHttp(HttpClient http, string version)
{
    public const int Refused = -1;

    public string UserAgent { get; } = "Couchbox/" + version + " (https://github.com/007darkmatter5/Couchbox)";

    public static bool IsAllowed(Uri uri, IReadOnlyList<string> hosts) =>
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo)
        && hosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);

    /// <summary>Turns "http" asset links the NASA API returns into "https".</summary>
    public static string? Secure(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        return url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "https://" + url[7..] : url;
    }

    public async Task<RotationReply> GetAsync(string url, IReadOnlyList<string> hosts, int maxBytes, IReadOnlyDictionary<string, string>? headers = null, CancellationToken ct = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(RotationLimits.RequestTimeout);
            var current = url;
            for (var hop = 0; hop <= RotationLimits.MaxRedirects; hop++)
            {
                if (!Uri.TryCreate(current, UriKind.Absolute, out var uri) || !IsAllowed(uri, hosts))
                {
                    return new RotationReply(Refused, null);
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                foreach (var (name, value) in headers ?? new Dictionary<string, string>())
                {
                    request.Headers.TryAddWithoutValidation(name, value);
                }

                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                var status = (int)response.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308)
                {
                    var next = response.Headers.Location;
                    if (next is null)
                    {
                        return new RotationReply(Refused, null);
                    }

                    // The same headers (a key) are only ever sent on to an allowed host: the check is at the top of the loop.
                    current = (next.IsAbsoluteUri ? next : new Uri(uri, next)).ToString();
                    continue;
                }

                if (status is < 200 or >= 300)
                {
                    return new RotationReply(status, null);
                }

                if (response.Content.Headers.ContentLength is { } length && length > maxBytes)
                {
                    return new RotationReply(Refused, null);
                }

                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var buffer = new MemoryStream();
                var chunk = new byte[16 * 1024];
                int n;
                while ((n = await stream.ReadAsync(chunk, timeout.Token)) > 0)
                {
                    buffer.Write(chunk, 0, n);
                    if (buffer.Length > maxBytes)
                    {
                        return new RotationReply(Refused, null);
                    }
                }

                return new RotationReply(status, buffer.ToArray());
            }

            return new RotationReply(0, null);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException or InvalidOperationException or UriFormatException)
        {
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            return new RotationReply(0, null);
        }
    }
}

/// <summary>
/// Keeps one source polite: a least gap between calls, a most per hour, and a rest after a refusal or a network error
/// (30 minutes, doubling up to 6 hours, forgotten after a good answer).
/// </summary>
public sealed class SourceGate(TimeProvider time, TimeSpan gap, int perHour)
{
    private readonly object _lock = new();
    private readonly Queue<DateTimeOffset> _calls = new();
    private DateTimeOffset _restUntil = DateTimeOffset.MinValue;
    private TimeSpan _rest = TimeSpan.Zero;
    private DateTimeOffset _last = DateTimeOffset.MinValue;

    /// <summary>True while the source is resting after trouble.</summary>
    public bool IsResting
    {
        get
        {
            lock (_lock)
            {
                return time.GetUtcNow() < _restUntil;
            }
        }
    }

    /// <summary>Like <see cref="TryAcquire"/>, but waits out the least gap first (calls of one search follow each other politely).</summary>
    public async Task<bool> AcquireAsync(CancellationToken ct)
    {
        TimeSpan wait;
        lock (_lock)
        {
            wait = _last + gap - time.GetUtcNow();
        }

        if (wait > TimeSpan.Zero && wait <= TimeSpan.FromSeconds(30))
        {
            await Task.Delay(wait, time, ct);
        }

        return TryAcquire();
    }

    /// <summary>True when a call may be made now. Takes the slot, so call it only when about to call.</summary>
    public bool TryAcquire()
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            while (_calls.Count > 0 && now - _calls.Peek() >= TimeSpan.FromHours(1))
            {
                _calls.Dequeue();
            }

            if (now < _restUntil || now - _last < gap || _calls.Count >= perHour)
            {
                return false;
            }

            _calls.Enqueue(now);
            _last = now;
            return true;
        }
    }

    public void Good()
    {
        lock (_lock)
        {
            _rest = TimeSpan.Zero;
        }
    }

    public void Trouble()
    {
        lock (_lock)
        {
            _rest = _rest == TimeSpan.Zero ? RotationLimits.FirstBackoff : TimeSpan.FromTicks(Math.Min(_rest.Ticks * 2, RotationLimits.MaxBackoff.Ticks));
            _restUntil = time.GetUtcNow() + _rest;
        }
    }

    /// <summary>Applies a reply to the gate: trouble for a "slow down" answer, good for a normal one.</summary>
    public void Learn(RotationReply reply)
    {
        if (reply.ShouldBackOff)
        {
            Trouble();
        }
        else if (reply.Status > 0)
        {
            Good();
        }
    }
}
