using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Couchbox.Launcher.Apps;

namespace Couchbox.Launcher.Updates;

public interface IUpdateChecker
{
    /// <summary>The newest usable newer release, or null when up to date. Throws when the feed cannot be read.</summary>
    Task<UpdateOffer?> CheckAsync(CancellationToken cancellation);
}

/// <summary>An answer plus where it came from: <see cref="SavedListAt"/> is set when every list URL failed and the saved list was used.</summary>
public sealed record UpdateCheckResult(UpdateOffer? Offer, DateTimeOffset? SavedListAt = null);

/// <summary>A checker that also says when its answer came from the saved update list.</summary>
public interface IDetailedUpdateChecker : IUpdateChecker
{
    Task<UpdateCheckResult> CheckDetailedAsync(CancellationToken cancellation);
}

/// <summary>GitHub's anonymous request limit was hit. <see cref="RetryMinutes"/> is 1 to 60.</summary>
public sealed class FeedRateLimitedException(int retryMinutes)
    : HttpRequestException($"rate limited, retry in {retryMinutes} min")
{
    public int RetryMinutes { get; } = retryMinutes;
}

/// <summary>
/// Finds the newest release. Used by the launcher (no root) and by the root updater.
/// Since 0.6.13 the first source is the update list (<see cref="UpdateList"/>), a small file on a release-download
/// URL that GitHub does not rate-limit. This process's own saved copy of the last good list comes next, and only
/// when there is neither does it ask GitHub's releases API, as before.
/// <paramref name="cachePath"/> keeps the last good API answer and its ETag, so later requests are
/// conditional and a 304 reuses the cached body (less to download). For unauthenticated callers GitHub still
/// counts every request, 304 included, against its 60 an hour, so the cache does not save budget; its value is
/// that the cached copy keeps Settings working when GitHub rate-limits us.
/// <paramref name="listCachePath"/> is this process's own saved update list (the last good one it fetched).
/// <paramref name="rootListPath"/> (the launcher only) is the root updater's saved list in the persistent state
/// directory. The launcher reads it, never writes it, and only when <paramref name="rootFileTrusted"/> says the file
/// is a regular file owned by root that no one else can write (<see cref="UpdateList.RootFileTrusted"/>).
/// The root updater must pass paths in its own root-owned directories, never ones the launcher can write, and no rootListPath.
/// </summary>
public sealed class FeedClient(
    UpdatePaths paths,
    HttpMessageHandler? handler = null,
    string? cachePath = null,
    TimeProvider? time = null,
    Action<string>? log = null,
    string? listCachePath = null,
    string? rootListPath = null,
    Func<string, bool>? rootFileTrusted = null) : IDetailedUpdateChecker
{
    public const string DefaultFeed = "https://api.github.com/repos/007darkmatter5/Couchbox/releases?per_page=100";

    /// <summary>The whole-request backstop for the feed. The installer's download client has none.</summary>
    public static readonly TimeSpan FeedTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The longest one list URL may take, and all of them together. Both inside <see cref="FeedTimeout"/>.</summary>
    public static readonly TimeSpan ListUrlTimeout = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan ListPhaseTimeout = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan ApiMinimum = TimeSpan.FromSeconds(10);

    private readonly HttpClient _http = CreateHttp(handler, FeedTimeout);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Action<string> _log = log ?? Console.Error.WriteLine;

    public string? CachePath => cachePath;

    public string? ListCachePath => listCachePath;

    public string? RootListPath => rootListPath;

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

    public Task<UpdateCheckResult> CheckDetailedAsync(CancellationToken cancellation) =>
        FindDetailedAsync(skip: null, cancellation);

    /// <summary>The newest offer, leaving out versions in <paramref name="skip"/> (the overnight job passes failed ones).</summary>
    public async Task<UpdateOffer?> FindAsync(IReadOnlySet<SemVer>? skip, CancellationToken cancellation) =>
        (await FindDetailedAsync(skip, cancellation)).Offer;

    /// <summary>
    /// <see cref="FindAsync"/> plus where the answer came from. Order: the update list (each URL in turn), then the
    /// list this process saved last time, then GitHub's API (as before 0.6.13). A FeedUrl in update.conf with no
    /// ListUrl skips the list and uses only that feed.
    /// </summary>
    public async Task<UpdateCheckResult> FindDetailedAsync(IReadOnlySet<SemVer>? skip, CancellationToken cancellation)
    {
        var target = paths.DetectTarget() ?? throw new InvalidOperationException("unknown machine");
        var conf = UpdateConf.Load(paths.ConfFile);
        var listOverride = conf.ListUrls is { Count: > 0 };
        IReadOnlyList<string> listUrls = listOverride ? conf.ListUrls! : conf.FeedUrl is null ? UpdateList.DefaultUrls : [];
        var started = _time.GetTimestamp();

        if (listUrls.Count > 0)
        {
            var current = VersionInfo.Read(paths);
            var picked = await PickListAsync(listUrls, listOverride, cancellation);
            if (picked is not null)
            {
                var offer = ReleaseFeed.Select(picked.List.ToReleases(), current, target, skip, allowHttp: listOverride);
                return new UpdateCheckResult(offer, picked.SavedAt);
            }

            _log("couchbox-update: falling back to GitHub API");
        }

        var left = FeedTimeout - _time.GetElapsedTime(started);
        return new UpdateCheckResult(await FindFromApiAsync(skip, target, conf, left < ApiMinimum ? ApiMinimum : left, cancellation));
    }

    /// <summary>The longest <see cref="RefreshSavedListAsync"/> may take.</summary>
    public static readonly TimeSpan RefreshCap = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Fetches the update list the way <see cref="FindDetailedAsync"/> does (same addresses, timeouts, checks and serial
    /// rule) and saves it to this client's own saved-list file, and nothing else: it never asks GitHub's API, never
    /// touches status.json or any other cache, and never throws (a failure is one log line). With a FeedUrl and no
    /// ListUrl in update.conf the list step is off and so is this. True when the list host answered with a usable list.
    /// </summary>
    public async Task<bool> RefreshSavedListAsync(CancellationToken cancellation = default) =>
        await RefreshSavedListDetailedAsync(cancellation) is ListRefresh.Saved or ListRefresh.Older;

    /// <summary>How one <see cref="RefreshSavedListDetailedAsync"/> try ended.</summary>
    public enum ListRefresh
    {
        /// <summary>A usable list was fetched and saved.</summary>
        Saved,

        /// <summary>A list was fetched but is older than the saved one; the saved one stays. Not worth retrying.</summary>
        Older,

        /// <summary>The list step is off in update.conf. Nothing to do.</summary>
        Off,

        /// <summary>Nothing came back because of the network (no route, DNS, timeout, HTTP error). Worth another try.</summary>
        Retry,

        /// <summary>The host answered but the list was unusable (rejected, too large). Retrying will not change that.</summary>
        Rejected,
    }

    /// <summary>Notes what went wrong while picking a list, so a caller can tell a network blip from a bad list.</summary>
    private sealed class FetchNotes
    {
        public bool Transient;
    }

    /// <summary>
    /// <see cref="RefreshSavedListAsync"/>, but says why it did not save (see <see cref="ListRefresh"/>). Same rules:
    /// the list only, never GitHub's API, never status.json, never throws.
    /// </summary>
    public async Task<ListRefresh> RefreshSavedListDetailedAsync(CancellationToken cancellation = default)
    {
        try
        {
            var conf = UpdateConf.Load(paths.ConfFile);
            var listOverride = conf.ListUrls is { Count: > 0 };
            IReadOnlyList<string> urls = listOverride ? conf.ListUrls! : conf.FeedUrl is null ? UpdateList.DefaultUrls : [];
            if (urls.Count == 0)
            {
                return ListRefresh.Off;
            }

            using var cap = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            cap.CancelAfter(RefreshCap);
            var notes = new FetchNotes();
            var picked = await PickListAsync(urls, listOverride, cap.Token, notes);
            if (picked is { SavedAt: null })
            {
                return picked.Fetched ? ListRefresh.Saved : ListRefresh.Older;
            }

            return notes.Transient ? ListRefresh.Retry : ListRefresh.Rejected;
        }
        catch (Exception e)
        {
            _log($"couchbox-update: saved list not refreshed: {e.GetType().Name}");
            return ListRefresh.Retry;
        }
    }

    private sealed record Picked(ParsedList List, DateTimeOffset? SavedAt, bool Fetched = false);

    /// <summary>A fetched list, or the saved one (flagged), or null when there is neither.</summary>
    private async Task<Picked?> PickListAsync(IReadOnlyList<string> urls, bool allowHttp, CancellationToken cancellation, FetchNotes? notes = null)
    {
        var keys = TrustedKeys.Load(paths.KeysDir);
        var saved = BestSaved(LoadSavedList(listCachePath, keys, allowHttp), LoadRootSavedList(keys, allowHttp));

        ParsedList? fetched = null;
        byte[]? fetchedBytes = null;
        string? fetchedUrl = null;
        using var phase = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        phase.CancelAfter(ListPhaseTimeout);
        foreach (var url in urls)
        {
            if (phase.IsCancellationRequested)
            {
                cancellation.ThrowIfCancellationRequested();
                _log($"couchbox-update: list failed from {url}: out of time");
                if (notes is not null)
                {
                    notes.Transient = true;
                }

                continue;
            }

            var got = await FetchListAsync(url, keys, allowHttp, phase.Token, cancellation, notes);
            if (got is not null)
            {
                (fetched, fetchedBytes) = (got.Value.List, got.Value.Bytes);
                fetchedUrl = url;
                break;
            }
        }

        if (fetched is not null && saved is not null && fetched.Serial < saved.List.Serial)
        {
            _log($"couchbox-update: list serial {fetched.Serial} is older than the saved {saved.List.Serial}; using the saved list");
            return new Picked(saved.List, null);
        }

        if (fetched is not null)
        {
            SaveList(fetchedUrl!, fetchedBytes!);
            return new Picked(fetched, null, Fetched: true);
        }

        if (saved is not null)
        {
            _log($"couchbox-update: using saved list (serial {saved.List.Serial}, saved {saved.At:yyyy-MM-dd'T'HH:mm:ss'Z'})");
            return new Picked(saved.List, saved.At);
        }

        return null;
    }

    private async Task<(ParsedList List, byte[] Bytes)?> FetchListAsync(
        string url, TrustedKeys keys, bool allowHttp, CancellationToken phase, CancellationToken caller, FetchNotes? notes = null)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(phase);
        limit.CancelAfter(ListUrlTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.Clear();
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream", 0.9));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.8));
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                _log($"couchbox-update: list failed from {url}: HTTP {(int)response.StatusCode}");
                if (notes is not null)
                {
                    notes.Transient = true;
                }

                return null;
            }

            var bytes = await ReadCappedAsync(response, limit.Token);
            if (bytes is null)
            {
                _log($"couchbox-update: list failed from {url}: too large");
                return null;
            }

            var check = UpdateList.Read(bytes, keys, allowHttp);
            if (!check.Ok)
            {
                _log($"couchbox-update: list rejected from {url}: {check.Reason}");
                return null;
            }

            _log($"couchbox-update: list 200 from {url} (serial {check.List!.Serial}, {check.List.Releases.Count} releases)");
            return (check.List, bytes);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            caller.ThrowIfCancellationRequested();
            if (notes is not null)
            {
                notes.Transient = true;
            }

            var why = e is OperationCanceledException ? "timed out" : e.GetType().Name;
            _log($"couchbox-update: list failed from {url}: {why}");
            return null;
        }
    }

    private static async Task<byte[]?> ReadCappedAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength is { } declared && declared > UpdateList.MaxBytes)
        {
            return null;
        }

        await using var body = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int n;
        while ((n = await body.ReadAsync(chunk, token)) > 0)
        {
            buffer.Write(chunk, 0, n);
            if (buffer.Length > UpdateList.MaxBytes)
            {
                return null;
            }
        }

        return buffer.ToArray();
    }

    private sealed record SavedList(ParsedList List, DateTimeOffset At);

    /// <summary>The saved copy with the higher serial (the later save wins a tie).</summary>
    private static SavedList? BestSaved(SavedList? a, SavedList? b) =>
        a is null ? b : b is null ? a
        : b.List.Serial > a.List.Serial || (b.List.Serial == a.List.Serial && b.At > a.At) ? b : a;

    /// <summary>The root updater's saved list, read-only, and only if it passes the owner and mode check.</summary>
    private SavedList? LoadRootSavedList(TrustedKeys keys, bool allowHttp)
    {
        if (rootListPath is null || rootListPath == listCachePath)
        {
            return null;
        }

        var trusted = rootFileTrusted ?? UpdateList.RootFileTrusted;
        if (!File.Exists(rootListPath) || !trusted(rootListPath))
        {
            return null;
        }

        return LoadSavedList(rootListPath, keys, allowHttp);
    }

    private static SavedList? LoadSavedList(string? listCachePath, TrustedKeys keys, bool allowHttp)
    {
        if (listCachePath is null)
        {
            return null;
        }

        try
        {
            if (!File.Exists(listCachePath))
            {
                return null;
            }

            var cache = JsonSerializer.Deserialize<ListCache>(File.ReadAllText(listCachePath));
            if (cache?.Body is null)
            {
                return null;
            }

            // Read again as if fresh: a signed list must still verify, and a damaged file is no list at all.
            var check = UpdateList.Read(Convert.FromBase64String(cache.Body), keys, allowHttp);
            return check.Ok ? new SavedList(check.List!, DateTimeOffset.FromUnixTimeSeconds(cache.SavedAt)) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void SaveList(string url, byte[] bytes)
    {
        if (listCachePath is null)
        {
            return;
        }

        try
        {
            AtomicFile.Write(
                listCachePath,
                JsonSerializer.Serialize(new ListCache
                {
                    Url = url,
                    SavedAt = _time.GetUtcNow().ToUnixTimeSeconds(),
                    Body = Convert.ToBase64String(bytes),
                }));
        }
        catch (Exception)
        {
            // unwritable: the next check simply has no saved list
        }
    }

    private sealed class ListCache
    {
        [JsonPropertyName("url")]
        public string? Url { get; set; }

        [JsonPropertyName("savedAt")]
        public long SavedAt { get; set; }

        [JsonPropertyName("body")]
        public string? Body { get; set; }
    }

    /// <summary>The 0.6.12 way: GitHub's releases API with its ETag cache and rate-limit handling.</summary>
    private async Task<UpdateOffer?> FindFromApiAsync(
        IReadOnlySet<SemVer>? skip, string target, UpdateConf conf, TimeSpan budget, CancellationToken cancellation)
    {
        var overridden = conf.FeedUrl is not null;
        var url = conf.FeedUrl ?? DefaultFeed;
        var cached = LoadCache(url);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(budget);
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

    /// <summary>Plain http only for the root-owned test override (a FeedUrl or a ListUrl).</summary>
    public bool AllowHttp
    {
        get
        {
            var conf = UpdateConf.Load(paths.ConfFile);
            return conf.FeedUrl is not null || conf.ListUrls is { Count: > 0 };
        }
    }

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
