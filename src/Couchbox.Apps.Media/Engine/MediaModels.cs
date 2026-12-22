namespace Couchbox.Apps.Media;

/// <summary>The six services Media can read from. One connection each.</summary>
public enum MediaService
{
    Radarr,
    Sonarr,
    Lidarr,
    Sabnzbd,
    Qbittorrent,
    Seerr,
}

public static class MediaServices
{
    public static readonly MediaService[] All = Enum.GetValues<MediaService>();

    public static readonly MediaService[] Arrs = [MediaService.Radarr, MediaService.Sonarr, MediaService.Lidarr];

    public static string Id(MediaService s) => s.ToString().ToLowerInvariant();

    public static string Name(MediaService s) => s switch
    {
        MediaService.Sabnzbd => "SABnzbd",
        MediaService.Qbittorrent => "qBittorrent",
        _ => s.ToString(),
    };

    public static bool TryParse(string? id, out MediaService service)
    {
        foreach (var s in All)
        {
            if (string.Equals(Id(s), id, StringComparison.Ordinal))
            {
                service = s;
                return true;
            }
        }

        service = default;
        return false;
    }

    public static bool IsArr(MediaService s) => s is MediaService.Radarr or MediaService.Sonarr or MediaService.Lidarr;

    public static MediaKind KindOf(MediaService s) => s switch
    {
        MediaService.Radarr => MediaKind.Movie,
        MediaService.Sonarr => MediaKind.Show,
        _ => MediaKind.Music,
    };
}

public enum MediaKind
{
    Movie,
    Show,
    Music,
}

/// <summary>How a service answered. Never carries a key, a password or an address.</summary>
public enum ServiceHealth
{
    NotSetUp,
    Ok,
    CantReach,
    KeyRejected,
    /// <summary>Only ever the answer to a Test: the address answered with a redirect (it probably needs https://).</summary>
    Redirected,
}

/// <summary>The result of one call to one service.</summary>
public sealed record ServiceResult<T>(ServiceHealth Health, T? Value, string? Version = null)
{
    public bool Ok => Health == ServiceHealth.Ok;

    public static ServiceResult<T> Fail(ServiceHealth health) => new(health, default);
}

/// <summary>A poster the TV may ask for. The proxy only serves what Media listed.</summary>
public sealed record PosterRef(MediaService Service, string Path, bool Absolute = false);

/// <summary>One movie, episode or album from an arr (calendar, history or wanted).</summary>
public sealed record MediaItem(
    MediaService Source,
    MediaKind Kind,
    string Key,
    string Title,
    string? Subtitle,
    int? Year,
    string? Overview,
    double? Rating,
    int? RuntimeMinutes,
    DateTimeOffset? Date,
    bool HasFile,
    PosterRef? Poster)
{
    /// <summary>Set when the item came from the last good load while its service is offline.</summary>
    public bool Stale { get; init; }

    public string KindLabel => Kind switch { MediaKind.Movie => "Movies", MediaKind.Show => "TV", _ => "Music" };
}

/// <summary>One running download, from a download client or an arr queue.</summary>
public sealed record DownloadItem(
    string Key,
    string? DownloadId,
    string Name,
    string? Subtitle,
    double Percent,
    long? BytesPerSecond,
    TimeSpan? Eta,
    string Status,
    MediaService Source,
    PosterRef? Poster,
    MediaKind? Kind)
{
    public bool Stale { get; init; }

    /// <summary>"usenet" or "torrent" when an arr says so; decides which download client should have reported it.</summary>
    public string? Protocol { get; init; }
}

public sealed record QueueView(IReadOnlyList<DownloadItem> Items, long TotalBytesPerSecond, bool SpeedKnown);

public enum DiscoverBadge
{
    None,
    Available,
    PartlyAvailable,
    Requested,
    Pending,
}

/// <summary>One movie or show from Seerr.</summary>
public sealed record DiscoverItem(
    int TmdbId,
    bool IsTv,
    string Title,
    int? Year,
    string? Overview,
    double? Rating,
    string? PosterPath,
    DiscoverBadge Badge,
    bool Adult)
{
    public string Key => (IsTv ? "tv" : "movie") + TmdbId;

    public string KindLabel => IsTv ? "TV" : "Movies";
}

public sealed record SeasonInfo(int Number, int EpisodeCount, DiscoverBadge Badge);

public sealed record DiscoverDetail(DiscoverItem Item, int? RuntimeMinutes, IReadOnlyList<SeasonInfo> Seasons);

public enum RequestOutcome
{
    Sent,
    Refused,
    CantReach,
    KeyRejected,
    Off,
}

public sealed record RequestResult(RequestOutcome Outcome, string Message);

/// <summary>What Media keeps for Seerr besides the address and key.</summary>
public sealed record SeerrOptions(bool AskWhichSeasons, bool AllowRequests, string? ImageBase)
{
    public static SeerrOptions Default { get; } = new(false, true, null);
}
