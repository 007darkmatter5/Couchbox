using System.Text.Json;

namespace Couchbox.Launcher.Updates;

public sealed record ReleaseAsset(string Name, string Url);

public sealed record Release(string Tag, SemVer Version, bool Prerelease, IReadOnlyList<ReleaseAsset> Assets);

public sealed record UpdateOffer(SemVer Version, string PayloadName, string PayloadUrl, string SumsUrl);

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
        foreach (var release in releases.OrderByDescending(r => r.Version))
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

            return new UpdateOffer(release.Version, payloadName, payload.Url, sums.Url);
        }

        return null;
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
