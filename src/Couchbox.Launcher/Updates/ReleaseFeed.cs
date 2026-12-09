using System.Text.Json;

namespace Couchbox.Launcher.Updates;

public sealed record ReleaseAsset(string Name, string Url, string? Sha256 = null, long Size = 0);

public sealed record Release(
    string Tag,
    SemVer Version,
    bool Prerelease,
    IReadOnlyList<ReleaseAsset> Assets,
    IReadOnlyList<string>? Notes = null);

/// <summary>The "What's new" bullets of one version.</summary>
public sealed record VersionNotes(string Version, IReadOnlyList<string> Items);

/// <summary>
/// A release to install. The pins (set when the offer came from the update list, null from the GitHub API) are
/// what the list promised: the sha256 of the payload and of SHA256SUMS.txt, and the payload's download size.
/// </summary>
public sealed record UpdateOffer(
    SemVer Version,
    string PayloadName,
    string PayloadUrl,
    string SumsUrl,
    string? PayloadSha256 = null,
    long PayloadSize = 0,
    string? SumsSha256 = null,
    IReadOnlyList<VersionNotes>? Notes = null)
{
    public bool Pinned => PayloadSha256 is not null && SumsSha256 is not null;
}

/// <summary>
/// Reads the GitHub releases API shape (tag_name, draft, prerelease,
/// assets[].name / browser_download_url) and picks the newest usable release.
/// </summary>
public static class ReleaseFeed
{
    public const string SumsName = "SHA256SUMS.txt";

    public static string PayloadName(SemVer version, string target) =>
        $"couchbox-{version}-{target}-update.ext4.xz";

    /// <summary>Drafts and tags that are not plain vX.Y.Z are dropped. Pre-releases are kept.</summary>
    public static IReadOnlyList<Release> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new FormatException("release feed is not a list");
        }

        var releases = new List<Release>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Flag(item, "draft"))
            {
                continue;
            }

            if (!item.TryGetProperty("tag_name", out var tagElement) || tagElement.ValueKind != JsonValueKind.String
                || !SemVer.TryParseTag(tagElement.GetString(), out var version))
            {
                continue;
            }

            var assets = new List<ReleaseAsset>();
            if (item.TryGetProperty("assets", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in list.EnumerateArray())
                {
                    var name = Text(asset, "name");
                    var url = Text(asset, "browser_download_url");
                    if (name is not null && url is not null)
                    {
                        assets.Add(new ReleaseAsset(name, url));
                    }
                }
            }

            releases.Add(new Release(tagElement.GetString()!, version, Flag(item, "prerelease"), assets));
        }

        return releases;
    }

    /// <summary>
    /// The newest release strictly newer than <paramref name="current"/> that
    /// has this target's payload and the checksum list.
    /// </summary>
    public static UpdateOffer? Select(
        IEnumerable<Release> releases,
        SemVer current,
        string target,
        IReadOnlySet<SemVer>? skip = null,
        bool allowHttp = false)
    {
        var ordered = releases.OrderByDescending(r => r.Version).ToList();
        foreach (var release in ordered)
        {
            if (release.Version <= current || (skip?.Contains(release.Version) ?? false))
            {
                continue;
            }

            var payloadName = PayloadName(release.Version, target);
            var payload = release.Assets.FirstOrDefault(a => a.Name == payloadName);
            var sums = release.Assets.FirstOrDefault(a => a.Name == SumsName);
            if (payload is null || sums is null
                || !UrlAllowed(payload.Url, allowHttp) || !UrlAllowed(sums.Url, allowHttp))
            {
                continue;
            }

            return new UpdateOffer(
                release.Version, payloadName, payload.Url, sums.Url, payload.Sha256, payload.Size, sums.Sha256,
                NotesUpTo(ordered, release.Version, current, target, allowHttp));
        }

        return null;
    }

    public const int MaxNoteVersions = 5;

    /// <summary>
    /// The notes of every usable release newer than <paramref name="current"/> up to the offered version, newest
    /// first. Only versions with at least one bullet, at most <see cref="MaxNoteVersions"/>.
    /// </summary>
    private static IReadOnlyList<VersionNotes> NotesUpTo(
        IReadOnlyList<Release> ordered, SemVer offered, SemVer current, string target, bool allowHttp)
    {
        var notes = new List<VersionNotes>();
        foreach (var release in ordered)
        {
            if (release.Version > offered || release.Version <= current || release.Notes is not { Count: > 0 } items)
            {
                continue;
            }

            var payloadName = PayloadName(release.Version, target);
            var payload = release.Assets.FirstOrDefault(a => a.Name == payloadName);
            var sums = release.Assets.FirstOrDefault(a => a.Name == SumsName);
            if (payload is null || sums is null || !UrlAllowed(payload.Url, allowHttp) || !UrlAllowed(sums.Url, allowHttp))
            {
                continue;
            }

            notes.Add(new VersionNotes(release.Version.ToString(), items));
            if (notes.Count >= MaxNoteVersions)
            {
                break;
            }
        }

        return notes;
    }

    public static UpdateOffer? Select(
        string json,
        SemVer current,
        string target,
        IReadOnlySet<SemVer>? skip = null,
        bool allowHttp = false) => Select(Parse(json), current, target, skip, allowHttp);

    /// <summary>Downloads must be HTTPS. Plain HTTP is only for the root-owned test override.</summary>
    public static bool UrlAllowed(string url, bool allowHttp)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.Scheme == Uri.UriSchemeHttps || (allowHttp && uri.Scheme == Uri.UriSchemeHttp);
    }

    private static bool Flag(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
