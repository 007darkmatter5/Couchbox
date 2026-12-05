using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Couchbox.Launcher.Updates;

public interface IUpdateChecker
{
    /// <summary>The newest usable newer release, or null when up to date. Throws when the feed cannot be read.</summary>
    Task<UpdateOffer?> CheckAsync(CancellationToken cancellation);
}

/// <summary>GitHub's anonymous request limit was hit. <see cref="RetryMinutes"/> is 1 to 60.</summary>
public sealed class FeedRateLimitedException(int retryMinutes)
    : HttpRequestException($"rate limited, retry in {retryMinutes} min")
{
    public int RetryMinutes { get; } = retryMinutes;
}

/// <summary>
/// Reads the release feed. Used by the launcher (no root) and by the root updater.
/// <paramref name="cachePath"/> keeps the last good 200 answer and its ETag, so later requests are
/// conditional and a 304 reuses the cached body (less to download). For unauthenticated callers GitHub still
/// counts every request, 304 included, against its 60 an hour, so the cache does not save budget; its value is
/// that the cached copy keeps Settings working when GitHub rate-limits us.
/// The root updater must pass a path in its own root-owned directory, never one the launcher can write.
/// </summary>
public sealed class FeedClient(
    UpdatePaths paths,
    HttpMessageHandler? handler = null,
    string? cachePath = null,
    TimeProvider? time = null,
    Action<string>? log = null) : IUpdateChecker
{
    public const string DefaultFeed = "https://api.github.com/repos/007darkmatter5/Couchbox/releases?per_page=100";

    /// <summary>The whole-request backstop for the feed. The installer's download client has none.</summary>
    public static readonly TimeSpan FeedTimeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http = CreateHttp(handler, FeedTimeout);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Action<string> _log = log ?? Console.Error.WriteLine;

    public string? CachePath => cachePath;

    /// <summary>The feed client has a timeout (<paramref name="timeout"/>); the default, none, is for the big download.</summary>
    public static HttpClient CreateHttp(HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.Timeout = timeout ?? Timeout.InfiniteTimeSpan; // otherwise callers bound each call with a token
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Couchbox-Updater", "1"));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json", 0.9));
        return http;
    }

    public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => FindAsync(skip: null, cancellation);

    /// <summary>The newest offer, leaving out versions in <paramref name="skip"/> (the overnight job passes failed ones).</summary>
    public async Task<UpdateOffer?> FindAsync(IReadOnlySet<SemVer>? skip, CancellationToken cancellation)
    {
        var target = paths.DetectTarget() ?? throw new InvalidOperationException("unknown machine");
        var conf = UpdateConf.Load(paths.ConfFile);
        var overridden = conf.FeedUrl is not null;
        var url = conf.FeedUrl ?? DefaultFeed;
        var cached = LoadCache(url);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(FeedTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(cached?.Etag))
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", cached.Etag);
        }

        using var response = await _http.SendAsync(request, timeout.Token);
        string json;
        string? fresh = null;
        if (response.StatusCode == System.Net.HttpStatusCode.NotModified && cached is not null)
        {
            _log("couchbox-update: feed 304 (using cached feed)");
            json = cached.Body!;
        }
        else if (RateLimitMinutes(response) is { } minutes)
        {
            if (cached is null)
            {
                throw new FeedRateLimitedException(minutes);
            }

            _log($"couchbox-update: rate limited, retry in {minutes} min (using cached feed)");
            json = cached.Body!;
        }
        else
        {
            response.EnsureSuccessStatusCode();
            json = await response.Content.ReadAsStringAsync(timeout.Token);
            fresh = response.Headers.ETag?.ToString();
            _log($"couchbox-update: feed 200{(cached is null ? string.Empty : " (cached etag)")}");
        }

        var current = VersionInfo.Read(paths);
        var offer = ReleaseFeed.Select(json, current, target, skip, allowHttp: overridden);
        if (fresh is not null)
        {
            // Only a body that parsed is kept as the last good view.
            SaveCache(new FeedCache { Url = url, Etag = fresh, Body = json, FetchedAt = _time.GetUtcNow().ToUnixTimeSeconds() });
        }

        return offer;
    }

    public bool AllowHttp => UpdateConf.Load(paths.ConfFile).FeedUrl is not null;

    /// <summary>
    /// The wait in whole minutes (1 to 60) when this is GitHub's rate limit: a 403 or 429 that says the
    /// budget is spent (X-RateLimit-Remaining 0) or has a Retry-After. Otherwise null (a plain 403 stays an error).
    /// </summary>
    private int? RateLimitMinutes(HttpResponseMessage response)
    {
        if (response.StatusCode is not (System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests))
        {
            return null;
        }

        var retryAfter = response.Headers.RetryAfter;
        var spent = response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining)
            && remaining.FirstOrDefault()?.Trim() == "0";
        if (!spent && retryAfter is null)
        {
            return null;
        }

        var now = _time.GetUtcNow();
        double? seconds = null;
        if (retryAfter?.Delta is { } delta)
        {
            seconds = delta.TotalSeconds;
        }
        else if (retryAfter?.Date is { } date)
        {
            seconds = (date - now).TotalSeconds;
        }
        else if (response.Headers.TryGetValues("X-RateLimit-Reset", out var reset)
            && long.TryParse(reset.FirstOrDefault()?.Trim(), out var unix))
        {
            seconds = (DateTimeOffset.FromUnixTimeSeconds(unix) - now).TotalSeconds;
        }

        // No usable hint: GitHub's window is an hour, so wait the most we ever say.
        return seconds is { } s ? (int)Math.Clamp(Math.Ceiling(s / 60), 1, 60) : 60;
    }

    private FeedCache? LoadCache(string url)
    {
        if (cachePath is null)
        {
            return null;
        }

        try
        {
            if (!File.Exists(cachePath))
            {
                return null;
            }

            var cache = JsonSerializer.Deserialize<FeedCache>(File.ReadAllText(cachePath));
            return cache is { Url: not null, Body: not null } && cache.Url == url && cache.Body.Length > 0 ? cache : null;
        }
        catch (Exception)
        {
            return null; // missing, corrupt or unreadable: behave as no cache
        }
    }

    private void SaveCache(FeedCache cache)
    {
        if (cachePath is null)
        {
            return;
        }

        try
        {
            AtomicFile.Write(cachePath, JsonSerializer.Serialize(cache));
        }
        catch (Exception)
        {
            // unwritable: the next check simply goes without a cache
        }
    }

    private sealed class FeedCache
    {
        [JsonPropertyName("url")]
        public string? Url { get; set; }

        [JsonPropertyName("etag")]
        public string? Etag { get; set; }

        [JsonPropertyName("body")]
        public string? Body { get; set; }

        [JsonPropertyName("fetchedAt")]
        public long FetchedAt { get; set; }
    }
}
