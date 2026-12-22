using System.Globalization;
using System.Text.Json.Nodes;

namespace Couchbox.Apps.Media;

/// <summary>
/// Radarr (v3), Sonarr (v3) or Lidarr (v1): read-only. There is no method here that changes anything, and the HTTP gate refuses anything but GET anyway.
/// Every item comes back in the same simple shape so the tabs can merge them.
/// </summary>
public sealed class ArrClient : ServiceClient
{
    public ArrClient(MediaService service, Func<MediaConnection?> connection, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
        : base(service, connection, handler, timeout)
    {
        if (!MediaServices.IsArr(service))
        {
            throw new ArgumentException("Not an arr", nameof(service));
        }
    }

    private string Api => Service == MediaService.Lidarr ? "/api/v1" : "/api/v3";

    private async Task<Reply> GetAsync(string path, CancellationToken ct, MediaConnection? with = null)
    {
        var c = with ?? Connection;
        if (c is null)
        {
            return new Reply(false, 0, "");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, c.Api(Api + path));
        request.Headers.TryAddWithoutValidation("X-Api-Key", c.Key);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        return await SendAsync(request, ct);
    }

    /// <summary>Asks the service who it is. Used by Test connection (with what was typed) and to learn the version.</summary>
    public async Task<ServiceResult<string>> StatusAsync(CancellationToken ct, MediaConnection? with = null)
    {
        var reply = await GetAsync("/system/status", ct, with);
        if (!reply.Success)
        {
            return ServiceResult<string>.Fail(StatusHealthOf(reply));
        }

        return reply.Json is JsonObject o && (Str(o, "version") is { Length: > 0 } version) ? new ServiceResult<string>(ServiceHealth.Ok, version, version) : ServiceResult<string>.Fail(ServiceHealth.CantReach);
    }

    private static int? Pos(long? v) => v is > 0 ? (int)v : null;

    public static string DayText(DateTimeOffset d) => d.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>What is coming out between two days.</summary>
    public async Task<ServiceResult<IReadOnlyList<MediaItem>>> CalendarAsync(DateTimeOffset start, DateTimeOffset end, CancellationToken ct)
    {
        var extra = Service switch { MediaService.Sonarr => "&includeSeries=true", MediaService.Lidarr => "&includeArtist=true", _ => "" };
        return await ListAsync($"/calendar?start={DayText(start)}&end={DayText(end)}&unmonitored=false{extra}", n => Parse(n, start, end, "calendar"), ct);
    }

    /// <summary>What was imported lately, newest first.</summary>
    public async Task<ServiceResult<IReadOnlyList<MediaItem>>> RecentAsync(CancellationToken ct)
    {
        var extra = Service switch
        {
            MediaService.Radarr => "&includeMovie=true",
            MediaService.Sonarr => "&includeSeries=true&includeEpisode=true",
            _ => "&includeArtist=true&includeAlbum=true",
        };
        var result = await ListAsync($"/history?page=1&pageSize=100&sortKey=date&sortDirection=descending{extra}", n => ParseHistory(n), ct);
        if (!result.Ok || result.Value is null)
        {
            return result;
        }

        var seen = new HashSet<string>();
        var list = result.Value.Where(i => seen.Add(i.Key)).OrderByDescending(i => i.Date).Take(60).ToList();
        return new ServiceResult<IReadOnlyList<MediaItem>>(ServiceHealth.Ok, list, result.Version);
    }

    /// <summary>What is wanted but not there (monitored items only).</summary>
    public async Task<ServiceResult<IReadOnlyList<MediaItem>>> MissingAsync(CancellationToken ct)
    {
        var extra = Service switch { MediaService.Sonarr => "&includeSeries=true", MediaService.Lidarr => "&includeArtist=true", _ => "" };
        return await ListAsync($"/wanted/missing?page=1&pageSize=100&monitored=true&sortKey=date&sortDirection=descending{extra}", n => Parse(n, null, null, "missing"), ct);
    }

    /// <summary>The service's own download queue (used for posters, and when no download client is set up).</summary>
    public async Task<ServiceResult<IReadOnlyList<DownloadItem>>> QueueAsync(CancellationToken ct)
    {
        var extra = Service switch
        {
            MediaService.Radarr => "&includeMovie=true",
            MediaService.Sonarr => "&includeSeries=true&includeEpisode=true",
            _ => "&includeArtist=true&includeAlbum=true",
        };
        var reply = await GetAsync($"/queue?page=1&pageSize=100{extra}", ct);
        if (!reply.Success)
        {
            return ServiceResult<IReadOnlyList<DownloadItem>>.Fail(HealthOf(reply));
        }

        if (Items(reply.Json) is not { } records)
        {
            return ServiceResult<IReadOnlyList<DownloadItem>>.Fail(ServiceHealth.CantReach);
        }

        var list = new List<DownloadItem>();
        foreach (var r in records)
        {
            if (ParseQueue(r) is { } item)
            {
                list.Add(item);
            }
        }

        return new ServiceResult<IReadOnlyList<DownloadItem>>(ServiceHealth.Ok, list);
    }

    private async Task<ServiceResult<IReadOnlyList<MediaItem>>> ListAsync(string path, Func<JsonNode, MediaItem?> parse, CancellationToken ct)
    {
        var reply = await GetAsync(path, ct);
        if (!reply.Success)
        {
            return ServiceResult<IReadOnlyList<MediaItem>>.Fail(HealthOf(reply));
        }

        if (Items(reply.Json) is not { } records)
        {
            return ServiceResult<IReadOnlyList<MediaItem>>.Fail(ServiceHealth.CantReach);
        }

        var list = new List<MediaItem>();
        foreach (var r in records)
        {
            if (r is not null && parse(r) is { } item)
            {
                list.Add(item);
            }
        }

        return new ServiceResult<IReadOnlyList<MediaItem>>(ServiceHealth.Ok, list);
    }

    // ---- parsing ------------------------------------------------------------------------------------------------------

    private MediaItem? ParseHistory(JsonNode record)
    {
        var type = Str(record, "eventType") ?? "";
        if (!type.Contains("Imported", StringComparison.OrdinalIgnoreCase) || type.Equals("trackFileImported", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var holder = Service switch
        {
            MediaService.Radarr => record["movie"],
            MediaService.Sonarr => record,
            _ => record,
        };
        var item = Service == MediaService.Radarr ? (holder is null ? null : Movie(holder, null, null, "history")) : Service == MediaService.Sonarr ? Episode(record["episode"] ?? record, record["series"], "history", record) : Album(record["album"], record["artist"], "history");
        return item is null ? null : item with { Date = Date(record, "date") ?? item.Date, HasFile = true };
    }

    private MediaItem? Parse(JsonNode n, DateTimeOffset? start, DateTimeOffset? end, string list) => Service switch
    {
        MediaService.Radarr => Movie(n, start, end, list),
        MediaService.Sonarr => Episode(n, n["series"], list, null),
        _ => Album(n, n["artist"], list),
    };

    private MediaItem? Movie(JsonNode m, DateTimeOffset? start, DateTimeOffset? end, string list)
    {
        var id = Long(m, "id");
        var title = Str(m, "title");
        if (id is null || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var dates = new[] { Date(m, "digitalRelease"), Date(m, "physicalRelease"), Date(m, "inCinemas") }.Where(d => d.HasValue).Select(d => d!.Value).ToList();
        DateTimeOffset? date = null;
        if (start is { } from && end is { } to)
        {
            date = dates.Where(d => d >= from && d <= to).OrderBy(d => d).Select(d => (DateTimeOffset?)d).FirstOrDefault();
        }

        date ??= dates.OrderBy(d => d).Select(d => (DateTimeOffset?)d).FirstOrDefault();
        var rating = Num(m["ratings"]?["tmdb"], "value") ?? Num(m["ratings"]?["imdb"], "value");
        return new MediaItem(MediaService.Radarr, MediaKind.Movie, "radarr:movie:" + id, title!, null, Pos(Long(m, "year")), Str(m, "overview"), rating, Pos(Long(m, "runtime")),
            date, Bool(m, "hasFile"), new PosterRef(MediaService.Radarr, $"/api/v3/mediacover/{id}/poster-250.jpg"));
    }

    private MediaItem? Episode(JsonNode e, JsonNode? series, string list, JsonNode? record)
    {
        var seriesId = Long(series, "id") ?? Long(e, "seriesId") ?? Long(record, "seriesId");
        var id = Long(e, "id") ?? Long(record, "episodeId");
        var name = Str(series, "title");
        if (seriesId is null || id is null || string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var season = Long(e, "seasonNumber");
        var number = Long(e, "episodeNumber");
        var code = season is not null && number is not null ? $"S{season:00}E{number:00}" : null;
        var title = Str(e, "title");
        var sub = code is null ? title : string.IsNullOrWhiteSpace(title) ? code : code + " · " + title;
        var date = Date(e, "airDateUtc") ?? Date(e, "airDate");
        return new MediaItem(MediaService.Sonarr, MediaKind.Show, "sonarr:ep:" + id, name!, sub, Pos(Long(series, "year")), Str(e, "overview") ?? Str(series, "overview"),
            Num(series?["ratings"], "value"), Pos(Long(series, "runtime")), date, Bool(e, "hasFile"), new PosterRef(MediaService.Sonarr, $"/api/v3/mediacover/{seriesId}/poster-250.jpg"));
    }

    private MediaItem? Album(JsonNode? a, JsonNode? artist, string list)
    {
        var id = Long(a, "id");
        var title = Str(a, "title");
        if (id is null || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var files = Long(a?["statistics"], "trackFileCount") ?? 0;
        var tracks = Long(a?["statistics"], "trackCount") ?? 0;
        return new MediaItem(MediaService.Lidarr, MediaKind.Music, "lidarr:album:" + id, title!, Str(artist, "artistName"), null, Str(a, "overview"), null, null, Date(a, "releaseDate"),
            files > 0 && files >= tracks, new PosterRef(MediaService.Lidarr, $"/api/v1/mediacover/album/{id}/cover-250.jpg"));
    }

    private DownloadItem? ParseQueue(JsonNode? r)
    {
        if (r is null)
        {
            return null;
        }

        var id = Long(r, "id");
        var downloadId = Str(r, "downloadId");
        var kind = MediaServices.KindOf(Service);
        string name;
        string? sub = null;
        PosterRef? poster = null;
        switch (Service)
        {
            case MediaService.Radarr:
                name = Str(r["movie"], "title") ?? Str(r, "title") ?? "Download";
                poster = (Long(r, "movieId") ?? Long(r["movie"], "id")) is { } mid ? new PosterRef(Service, $"/api/v3/mediacover/{mid}/poster-250.jpg") : null;
                break;
            case MediaService.Sonarr:
                name = Str(r["series"], "title") ?? Str(r, "title") ?? "Download";
                if (r["episode"] is { } ep && Long(ep, "seasonNumber") is { } sn && Long(ep, "episodeNumber") is { } en)
                {
                    sub = $"S{sn:00}E{en:00}" + (Str(ep, "title") is { Length: > 0 } t ? " · " + t : "");
                }

                poster = (Long(r, "seriesId") ?? Long(r["series"], "id")) is { } sid ? new PosterRef(Service, $"/api/v3/mediacover/{sid}/poster-250.jpg") : null;
                break;
            default:
                name = Str(r["album"], "title") ?? Str(r, "title") ?? "Download";
                sub = Str(r["artist"], "artistName");
                poster = (Long(r, "albumId") ?? Long(r["album"], "id")) is { } aid ? new PosterRef(Service, $"/api/v1/mediacover/album/{aid}/cover-250.jpg") : null;
                break;
        }

        var size = Num(r, "size") ?? 0;
        var left = Num(r, "sizeleft") ?? 0;
        var percent = size > 0 ? Math.Clamp((1 - left / size) * 100, 0, 100) : 0;
        var state = (Str(r, "trackedDownloadState") ?? "").ToLowerInvariant();
        var status = (Str(r, "status") ?? "").ToLowerInvariant();
        var warn = string.Equals(Str(r, "trackedDownloadStatus"), "warning", StringComparison.OrdinalIgnoreCase) || string.Equals(Str(r, "trackedDownloadStatus"), "error", StringComparison.OrdinalIgnoreCase) || status is "warning" or "failed";
        var label = warn ? "Stuck" : state.StartsWith("import", StringComparison.Ordinal) || state == "imported" || status == "completed" ? "Importing" : status switch
        {
            "paused" => "Paused",
            "queued" or "delay" => "Queued",
            _ => "Downloading",
        };
        return new DownloadItem("arr:" + MediaServices.Id(Service) + ":" + (id?.ToString(CultureInfo.InvariantCulture) ?? name), string.IsNullOrWhiteSpace(downloadId) ? null : downloadId, name, sub, percent, null, ParseSpan(Str(r, "timeleft")), label, Service, poster, kind) { Protocol = Str(r, "protocol")?.ToLowerInvariant() };
    }
}
