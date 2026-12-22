using System.Text;
using System.Text.Json.Nodes;

namespace Couchbox.Apps.Media;

/// <summary>
/// Seerr (Overseerr or Jellyseerr, API v1). Reads (GET) and, for one thing only, creates a request (POST /api/v1/request). Titles Seerr flags as adult never come back.
/// </summary>
public sealed class SeerrClient : ServiceClient
{
    public SeerrClient(Func<MediaConnection?> connection, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
        : base(MediaService.Seerr, connection, handler, timeout ?? TimeSpan.FromSeconds(10))
    {
    }

    /// <summary>
    /// Only POST {saved base path}/api/v1/request, and nothing else. The base path ("" or "/seerr") comes from the saved connection, which is the only one a request is ever sent for
    /// (Test connection only reads), so a Seerr behind a sub-path is allowed exactly its own request path and still nothing else.
    /// </summary>
    protected override bool AllowWrite(HttpRequestMessage request) =>
        request.Method == HttpMethod.Post && request.RequestUri is { } uri && uri.AbsolutePath == BasePath + "/api/v1/request";

    private async Task<Reply> GetAsync(string path, CancellationToken ct, MediaConnection? with = null)
    {
        var c = with ?? Connection;
        if (c is null)
        {
            return new Reply(false, 0, "");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, c.Api("/api/v1" + path));
        request.Headers.TryAddWithoutValidation("X-Api-Key", c.Key);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        return await SendAsync(request, ct);
    }

    public async Task<ServiceResult<string>> StatusAsync(CancellationToken ct, MediaConnection? with = null)
    {
        var status = await GetAsync("/status", ct, with);
        if (!status.Success)
        {
            return ServiceResult<string>.Fail(StatusHealthOf(status));
        }

        if (Str(status.Json, "version") is not { Length: > 0 } version)
        {
            return ServiceResult<string>.Fail(ServiceHealth.CantReach);
        }

        // The status answer needs no key. /auth/me wants a signed-in session (not just a key), so it is not used; the request list accepts the key and proves it.
        var check = await GetAsync("/request?take=1", ct, with);
        if (!check.Success)
        {
            return ServiceResult<string>.Fail(StatusHealthOf(check));
        }

        return new ServiceResult<string>(ServiceHealth.Ok, version, version);
    }

    public static DiscoverBadge BadgeOf(JsonNode? mediaInfo) => (mediaInfo?["status"] is JsonValue v && v.TryGetValue<int>(out var s) ? s : 0) switch
    {
        5 => DiscoverBadge.Available,
        4 => DiscoverBadge.PartlyAvailable,
        3 => DiscoverBadge.Requested,
        2 => DiscoverBadge.Pending,
        _ => DiscoverBadge.None,
    };

    public Task<ServiceResult<IReadOnlyList<DiscoverItem>>> TrendingAsync(CancellationToken ct) => ListAsync("/discover/trending?page=1", null, ct);

    public Task<ServiceResult<IReadOnlyList<DiscoverItem>>> PopularMoviesAsync(CancellationToken ct) => ListAsync("/discover/movies?page=1", false, ct);

    public Task<ServiceResult<IReadOnlyList<DiscoverItem>>> PopularTvAsync(CancellationToken ct) => ListAsync("/discover/tv?page=1", true, ct);

    public Task<ServiceResult<IReadOnlyList<DiscoverItem>>> SearchAsync(string query, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(query) ? Task.FromResult(new ServiceResult<IReadOnlyList<DiscoverItem>>(ServiceHealth.Ok, [])) : ListAsync("/search?query=" + Escape(query.Trim()) + "&page=1", null, ct);

    private async Task<ServiceResult<IReadOnlyList<DiscoverItem>>> ListAsync(string path, bool? tv, CancellationToken ct)
    {
        var reply = await GetAsync(path, ct);
        if (!reply.Success)
        {
            return ServiceResult<IReadOnlyList<DiscoverItem>>.Fail(HealthOf(reply));
        }

        if (reply.Json?["results"] is not JsonArray results)
        {
            return ServiceResult<IReadOnlyList<DiscoverItem>>.Fail(ServiceHealth.CantReach);
        }

        var list = new List<DiscoverItem>();
        foreach (var r in results)
        {
            if (ParseItem(r, tv) is { } item && !item.Adult)
            {
                list.Add(item);
            }
        }

        return new ServiceResult<IReadOnlyList<DiscoverItem>>(ServiceHealth.Ok, list);
    }

    /// <summary>One result. People and unreadable entries give null. The adult flag is kept so the caller can hide it.</summary>
    public static DiscoverItem? ParseItem(JsonNode? r, bool? tvHint)
    {
        var type = Str(r, "mediaType") ?? (tvHint is true ? "tv" : tvHint is false ? "movie" : null);
        if (r is null || type is not ("movie" or "tv") || Long(r, "id") is not { } id)
        {
            return null;
        }

        var tv = type == "tv";
        var title = Str(r, tv ? "name" : "title") ?? Str(r, tv ? "title" : "name") ?? Str(r, "originalTitle") ?? Str(r, "originalName");
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var date = Str(r, tv ? "firstAirDate" : "releaseDate");
        int? year = date is { Length: >= 4 } && int.TryParse(date.AsSpan(0, 4), out var y) && y > 1800 ? y : null;
        var poster = Str(r, "posterPath");
        return new DiscoverItem((int)id, tv, title!, year, Str(r, "overview"), Num(r, "voteAverage") is > 0 and var v ? Math.Round(v, 1) : null,
            poster is { Length: > 1 } && poster[0] == '/' && !poster.Contains("..") && !poster.Contains('?') ? poster : null, BadgeOf(r["mediaInfo"]), Bool(r, "adult"));
    }

    public async Task<ServiceResult<DiscoverDetail>> DetailAsync(int tmdbId, bool tv, CancellationToken ct)
    {
        var reply = await GetAsync((tv ? "/tv/" : "/movie/") + tmdbId, ct);
        if (!reply.Success)
        {
            return ServiceResult<DiscoverDetail>.Fail(HealthOf(reply));
        }

        var node = reply.Json as JsonObject;
        if (node is not null)
        {
            node["mediaType"] = tv ? "tv" : "movie";
        }

        var item = ParseItem(node, tv);
        if (item is null || item.Adult)
        {
            return ServiceResult<DiscoverDetail>.Fail(ServiceHealth.CantReach);
        }

        var seasons = new List<SeasonInfo>();
        if (tv && node!["seasons"] is JsonArray array)
        {
            var known = new Dictionary<int, DiscoverBadge>();
            foreach (var s in node["mediaInfo"]?["seasons"] as JsonArray ?? [])
            {
                if (Long(s, "seasonNumber") is { } n)
                {
                    known[(int)n] = BadgeOf(s);
                }
            }

            foreach (var s in array)
            {
                if (Long(s, "seasonNumber") is { } n and > 0)
                {
                    seasons.Add(new SeasonInfo((int)n, (int)(Long(s, "episodeCount") ?? 0), known.GetValueOrDefault((int)n)));
                }
            }
        }

        var runtime = Long(node, "runtime") ?? (node!["episodeRunTime"] is JsonArray { Count: > 0 } er && er[0] is JsonValue ev && ev.TryGetValue<double>(out var minutes) ? (long)minutes : null);
        return new ServiceResult<DiscoverDetail>(ServiceHealth.Ok, new DiscoverDetail(item, runtime is > 0 ? (int)runtime : null, seasons.OrderBy(s => s.Number).ToList()));
    }

    /// <summary>Asks Seerr for a movie, or for a show with every season (<paramref name="seasons"/> null) or the chosen ones.</summary>
    public async Task<RequestResult> RequestAsync(int tmdbId, bool tv, IReadOnlyList<int>? seasons, CancellationToken ct)
    {
        if (Connection is not { } c)
        {
            return new RequestResult(RequestOutcome.CantReach, "Seerr isn't set up.");
        }

        var body = new JsonObject { ["mediaType"] = tv ? "tv" : "movie", ["mediaId"] = tmdbId };
        if (tv)
        {
            body["seasons"] = seasons is null ? JsonValue.Create("all") : new JsonArray(seasons.Order().Select(s => (JsonNode)JsonValue.Create(s)!).ToArray());
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, c.Api("/api/v1/request")) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("X-Api-Key", c.Key);
        var reply = await SendAsync(request, ct);
        if (!reply.Reached)
        {
            return new RequestResult(RequestOutcome.CantReach, "That request didn't go through. Can't reach Seerr right now.");
        }

        if (reply.Success)
        {
            return new RequestResult(RequestOutcome.Sent, "Requested");
        }

        var reason = Str(reply.Json, "message");
        if (reply.Status == System.Net.HttpStatusCode.Unauthorized)
        {
            return new RequestResult(RequestOutcome.KeyRejected, "That request didn't go through. Seerr didn't accept the saved key. Update it in web Settings.");
        }

        return new RequestResult(RequestOutcome.Refused, "That request didn't go through. " + Plain(reason));
    }

    /// <summary>Seerr's reason in plain words.</summary>
    public static string Plain(string? reason)
    {
        var r = (reason ?? "").Trim();
        if (r.Length == 0)
        {
            return "Seerr said no.";
        }

        var lower = r.ToLowerInvariant();
        if (lower.Contains("already") && (lower.Contains("request") || lower.Contains("exist")))
        {
            return "It has already been requested.";
        }

        if (lower.Contains("limit") || lower.Contains("quota"))
        {
            return "You've reached the request limit for now.";
        }

        if (lower.Contains("permission") || lower.Contains("not allowed"))
        {
            return "This Seerr account isn't allowed to request that.";
        }

        var clean = new string(r.Where(ch => !char.IsControl(ch)).ToArray());
        return (clean.Length > 120 ? clean[..120] : clean).TrimEnd('.') + ".";
    }
}
