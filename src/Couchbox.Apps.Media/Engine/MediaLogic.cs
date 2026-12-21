using System.Globalization;

namespace Couchbox.Apps.Media;

public enum MediaTab
{
    Discover,
    ComingSoon,
    Downloading,
    Recent,
    Missing,
}

public enum MissingFilter
{
    All,
    Movies,
    Tv,
    Music,
}

/// <summary>The words, the order and the rules of the tabs. Pure functions: easy to test, nothing here touches the network.</summary>
public static class MediaLogic
{
    public static readonly MediaTab[] AllTabs = [MediaTab.Discover, MediaTab.ComingSoon, MediaTab.Downloading, MediaTab.Recent, MediaTab.Missing];

    public static string TabName(MediaTab tab) => tab switch
    {
        MediaTab.Discover => "Discover",
        MediaTab.ComingSoon => "Coming soon",
        MediaTab.Downloading => "Downloading",
        MediaTab.Recent => "Recently added",
        _ => "Missing",
    };

    /// <summary>Only the tabs that have at least one service to show them: Discover needs Seerr; Coming soon, Recently added and Missing need an arr; Downloading needs a download client or an arr.</summary>
    public static IReadOnlyList<MediaTab> VisibleTabs(IReadOnlyCollection<MediaService> configured)
    {
        var arr = configured.Any(MediaServices.IsArr);
        var tabs = new List<MediaTab>();
        if (configured.Contains(MediaService.Seerr))
        {
            tabs.Add(MediaTab.Discover);
        }

        if (arr)
        {
            tabs.Add(MediaTab.ComingSoon);
        }

        if (arr || configured.Contains(MediaService.Sabnzbd) || configured.Contains(MediaService.Qbittorrent))
        {
            tabs.Add(MediaTab.Downloading);
        }

        if (arr)
        {
            tabs.Add(MediaTab.Recent);
            tabs.Add(MediaTab.Missing);
        }

        return tabs;
    }

    /// <summary>Discover when Seerr is set up, otherwise Coming soon (or the first tab there is). Null when nothing is set up.</summary>
    public static MediaTab? OpeningTab(IReadOnlyCollection<MediaService> configured)
    {
        var tabs = VisibleTabs(configured);
        if (tabs.Count == 0)
        {
            return null;
        }

        return tabs.Contains(MediaTab.Discover) ? MediaTab.Discover : tabs.Contains(MediaTab.ComingSoon) ? MediaTab.ComingSoon : tabs[0];
    }

    // ---- Coming soon ------------------------------------------------------------------------------------------------------

    public const int CalendarDays = 30;

    public static readonly string[] CalendarHeadings = ["Today", "This week", "Next week", "Later"];

    /// <summary>The calendar day of an item. A date with no time of day (a movie's release date) is that very day; a time is turned into the box's own time.</summary>
    public static DateOnly DayOf(DateTimeOffset date, TimeZoneInfo zone)
    {
        if (date.Offset == TimeSpan.Zero && date.TimeOfDay == TimeSpan.Zero)
        {
            return DateOnly.FromDateTime(date.UtcDateTime);
        }

        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(date, zone).DateTime);
    }

    private static DateOnly WeekStart(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    public static string CalendarGroup(DateOnly day, DateOnly today)
    {
        if (day <= today)
        {
            return CalendarHeadings[0];
        }

        var thisWeek = WeekStart(today);
        if (day < thisWeek.AddDays(7))
        {
            return CalendarHeadings[1];
        }

        return day < thisWeek.AddDays(14) ? CalendarHeadings[2] : CalendarHeadings[3];
    }

    /// <summary>The next 30 days, merged and sorted by date, under Today / This week / Next week / Later. Empty groups are left out.</summary>
    public static IReadOnlyList<(string Heading, IReadOnlyList<MediaItem> Items)> GroupCalendar(IEnumerable<MediaItem> items, DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var last = today.AddDays(CalendarDays);
        var dated = items.Where(i => i.Date is not null)
            .Select(i => (Item: i, Day: DayOf(i.Date!.Value, zone)))
            .Where(x => x.Day >= today && x.Day <= last)
            .OrderBy(x => x.Day).ThenBy(x => x.Item.Date).ThenBy(x => x.Item.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var groups = new List<(string, IReadOnlyList<MediaItem>)>();
        foreach (var heading in CalendarHeadings)
        {
            var inGroup = dated.Where(x => CalendarGroup(x.Day, today) == heading).Select(x => x.Item).ToList();
            if (inGroup.Count > 0)
            {
                groups.Add((heading, inGroup));
            }
        }

        return groups;
    }

    public static string DateText(MediaItem item, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (item.Date is not { } date)
        {
            return "";
        }

        var day = DayOf(date, zone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var text = day == today ? "Today" : day == today.AddDays(1) ? "Tomorrow" : day.ToString("ddd MMM d", CultureInfo.InvariantCulture);
        if (item.Kind == MediaKind.Show && !(date.Offset == TimeSpan.Zero && date.TimeOfDay == TimeSpan.Zero))
        {
            text += " · " + TimeZoneInfo.ConvertTime(date, zone).ToString("h:mm tt", CultureInfo.InvariantCulture);
        }

        return text;
    }

    // ---- Recently added ---------------------------------------------------------------------------------------------------

    public static string Ago(DateTimeOffset when, DateTimeOffset now, TimeZoneInfo zone)
    {
        var span = now - when;
        if (span < TimeSpan.FromMinutes(1))
        {
            return "Just now";
        }

        if (span < TimeSpan.FromHours(1))
        {
            var m = (int)span.TotalMinutes;
            return m == 1 ? "1 minute ago" : m + " minutes ago";
        }

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(when, zone).DateTime);
        if (day == today)
        {
            var h = (int)span.TotalHours;
            return h == 1 ? "1 hour ago" : h + " hours ago";
        }

        if (day == today.AddDays(-1))
        {
            return "Yesterday";
        }

        var days = today.DayNumber - day.DayNumber;
        return days < 7 ? days + " days ago" : days < 14 ? "Last week" : day.ToString("MMM d", CultureInfo.InvariantCulture);
    }

    // ---- Missing ----------------------------------------------------------------------------------------------------------

    public static string FilterName(MissingFilter f) => f switch { MissingFilter.All => "All", MissingFilter.Movies => "Movies", MissingFilter.Tv => "TV", _ => "Music" };

    /// <summary>The chips to show: All, then only the kinds whose service is set up. With one kind there is no point in chips.</summary>
    public static IReadOnlyList<MissingFilter> FilterChips(IReadOnlyCollection<MediaService> configured)
    {
        var chips = new List<MissingFilter> { MissingFilter.All };
        if (configured.Contains(MediaService.Radarr))
        {
            chips.Add(MissingFilter.Movies);
        }

        if (configured.Contains(MediaService.Sonarr))
        {
            chips.Add(MissingFilter.Tv);
        }

        if (configured.Contains(MediaService.Lidarr))
        {
            chips.Add(MissingFilter.Music);
        }

        return chips.Count <= 2 ? [MissingFilter.All] : chips;
    }

    public static IReadOnlyList<MediaItem> ApplyFilter(IEnumerable<MediaItem> items, MissingFilter filter) => filter switch
    {
        MissingFilter.Movies => items.Where(i => i.Kind == MediaKind.Movie).ToList(),
        MissingFilter.Tv => items.Where(i => i.Kind == MediaKind.Show).ToList(),
        MissingFilter.Music => items.Where(i => i.Kind == MediaKind.Music).ToList(),
        _ => items.ToList(),
    };

    // ---- Downloading ------------------------------------------------------------------------------------------------------

    private static int StatusOrder(string status) => status switch { "Downloading" => 0, "Importing" => 1, "Queued" => 2, "Stuck" => 3, _ => 4 };

    /// <summary>
    /// One list of downloads. The download clients (SABnzbd, qBittorrent) are the source; an arr's queue adds its poster and nice name when it names the same download id,
    /// and stands in for a client that is not set up or not answering. A download seen twice is shown once.
    /// </summary>
    public static QueueView MergeQueues(QueueView? sab, QueueView? qbit, IReadOnlyList<DownloadItem> arr)
    {
        var byId = new Dictionary<string, DownloadItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in arr)
        {
            if (a.DownloadId is { Length: > 0 } id)
            {
                byId.TryAdd(id, a);
            }
        }

        var merged = new List<DownloadItem>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in (sab?.Items ?? []).Concat(qbit?.Items ?? []))
        {
            if (item.DownloadId is { Length: > 0 } id)
            {
                if (!used.Add(id))
                {
                    continue;
                }

                if (byId.TryGetValue(id, out var match))
                {
                    merged.Add(item with { Name = match.Name, Subtitle = match.Subtitle, Poster = match.Poster, Kind = match.Kind, Eta = item.Eta ?? match.Eta });
                    continue;
                }
            }

            merged.Add(item);
        }

        foreach (var a in arr)
        {
            if (a.DownloadId is { Length: > 0 } id && used.Contains(id))
            {
                continue;
            }

            var clientAnswers = a.Protocol switch
            {
                "usenet" => sab is not null,
                "torrent" => qbit is not null,
                _ => sab is not null || qbit is not null,
            };
            if (!clientAnswers || a.Status == "Importing")
            {
                if (a.DownloadId is { Length: > 0 } did)
                {
                    used.Add(did);
                }

                merged.Add(a);
            }
        }

        var ordered = merged.OrderBy(i => StatusOrder(i.Status)).ThenByDescending(i => i.Percent).ToList();
        var anyClient = sab is not null || qbit is not null;
        var total = anyClient ? (sab?.TotalBytesPerSecond ?? 0) + (qbit?.TotalBytesPerSecond ?? 0) : ordered.Sum(i => i.BytesPerSecond ?? 0);
        return new QueueView(ordered, total, anyClient || ordered.Any(i => i.BytesPerSecond is not null));
    }

    public static string Speed(long bytesPerSecond)
    {
        double mb = bytesPerSecond / 1048576.0;
        return mb >= 1 ? mb.ToString(mb >= 10 ? "0" : "0.0", CultureInfo.InvariantCulture) + " MB/s" : Math.Max(0, bytesPerSecond / 1024).ToString(CultureInfo.InvariantCulture) + " KB/s";
    }

    public static string Eta(TimeSpan? eta)
    {
        if (eta is not { } t || t <= TimeSpan.Zero)
        {
            return "";
        }

        if (t.TotalHours >= 24)
        {
            return (int)t.TotalDays + " d " + t.Hours + " h left";
        }

        if (t.TotalHours >= 1)
        {
            return (int)t.TotalHours + " h " + t.Minutes + " min left";
        }

        return t.TotalMinutes >= 1 ? (int)t.TotalMinutes + " min left" : "Less than a minute left";
    }

    public static string BadgeText(DiscoverBadge badge) => badge switch
    {
        DiscoverBadge.Available => "Available",
        DiscoverBadge.PartlyAvailable => "Partly available",
        DiscoverBadge.Requested => "Requested",
        DiscoverBadge.Pending => "Pending",
        _ => "",
    };

    public static string OfflineText(MediaService s) => MediaServices.Name(s) + " offline";

    public static string RejectedText(MediaService s) => s == MediaService.Qbittorrent
        ? "qBittorrent didn't accept the saved login. Update it in web Settings."
        : MediaServices.Name(s) + " didn't accept the saved key. Update it in web Settings.";

    public static string BadgeFor(MediaService s, ServiceHealth h) => h == ServiceHealth.KeyRejected ? RejectedText(s) : OfflineText(s);
}
