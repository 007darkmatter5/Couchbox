using System.Text.Json;

namespace Couchbox.Launcher.Look;

/// <summary>
/// Unsplash (needs the household's own Access Key). Pictures are hotlinked from images.unsplash.com and only downloaded
/// to the local cache, never rehosted. Unsplash asks apps to "trigger a download" when a picture is really used, so the
/// ping is sent from <see cref="NotifyShownAsync"/> only when the picture is shown on Home, never when it is prefetched.
/// A free key allows 50 calls an hour, so searches are kept to 10 an hour and pings count too.
/// </summary>
public sealed class UnsplashSource(RotationHttp http, SourceGate searchGate, SourceGate allCalls, SourceGate imageGate, RotationKeyStore keys, TimeProvider time)
    : WebRotationSource(http, searchGate)
{
    public const string SearchBase = "https://api.unsplash.com/search/photos";

    private readonly CandidatePool _pool = new(time);

    public override RotationSourceKind Kind => RotationSourceKind.Unsplash;

    protected override SourceGate FetchGate => imageGate;

    public override IReadOnlyList<string> ThemesFor(RotationSettings s) => s.SearchThemes;

    public override bool CanGive(RotationSettings s) => s.Unsplash && keys.Has(RotationKeyKind.Unsplash) && ThemesFor(s).Count > 0 && !Gate.IsResting;

    /// <summary>The headers every Unsplash API call carries. The key is only ever in this one place.</summary>
    public static Dictionary<string, string> Headers(string key) => new() { ["Authorization"] = "Client-ID " + key, ["Accept-Version"] = "v1" };

    public override async Task<IReadOnlyList<RotationCandidate>> FindAsync(RotationRequest request, CancellationToken ct)
    {
        var pooled = _pool.Get(request.Theme, request.Avoid);
        if (pooled.Count > 0)
        {
            return pooled;
        }

        if (keys.Get(RotationKeyKind.Unsplash) is not { } key)
        {
            return [];
        }

        var url = SearchBase + "?query=" + Encode(request.Theme.ToLowerInvariant()) + "&orientation=landscape&per_page=30&page=" + (1 + request.Rng.Next(3)) + "&content_filter=high";
        using var doc = await GetJsonAsync(url, Headers(key), ct, allCalls);
        if (doc is null)
        {
            return [];
        }

        var found = Parse(doc.RootElement, request.Theme, Hosts);
        _pool.Put(request.Theme, found);
        return [.. found.Where(c => !request.Avoid.Contains(c.Id))];
    }

    public override async Task NotifyShownAsync(string pingUrl, CancellationToken ct)
    {
        if (keys.Get(RotationKeyKind.Unsplash) is not { } key || !Uri.TryCreate(pingUrl, UriKind.Absolute, out var uri) || !RotationHttp.IsAllowed(uri, Hosts) || !allCalls.TryAcquire())
        {
            return;
        }

        // Fire and forget: whatever the answer, nothing is said about it.
        var reply = await Http.GetAsync(pingUrl, Hosts, RotationLimits.MaxJsonBytes, Headers(key), ct);
        Gate.Learn(reply);
    }

    public static List<RotationCandidate> Parse(JsonElement root, string theme, IReadOnlyList<string> hosts)
    {
        var found = new List<RotationCandidate>();
        var results = Get(root, "results");
        if (results.ValueKind != JsonValueKind.Array)
        {
            return found;
        }

        foreach (var photo in results.EnumerateArray())
        {
            var id = Str(photo, "id");
            var raw = Str(Get(photo, "urls"), "raw");
            if (id is null || raw is null || !BigLandscape(Int(photo, "width"), Int(photo, "height"), 1.0) || Int(photo, "width") <= Int(photo, "height")
                || !Uri.TryCreate(raw, UriKind.Absolute, out var uri) || !RotationHttp.IsAllowed(uri, hosts))
            {
                continue;
            }

            var ping = Str(Get(photo, "links"), "download_location");
            if (ping is not null && !(Uri.TryCreate(ping, UriKind.Absolute, out var pingUri) && RotationHttp.IsAllowed(pingUri, hosts)))
            {
                ping = null;
            }

            var name = RotationText.Plain(Str(Get(photo, "user"), "name"), 50);
            found.Add(new RotationCandidate(
                "us" + id, RotationSourceKind.Unsplash, theme,
                raw + (raw.Contains('?') ? "&" : "?") + "w=2560&fm=jpg&q=80&fit=max",
                Int(photo, "width"), Int(photo, "height"),
                name.Length > 0 ? "Photo by " + name + " on Unsplash" : "Photo on Unsplash",
                ping));
        }

        return found;
    }
}

/// <summary>Pexels (needs the household's own API key). About 20 calls an hour; the picture comes from images.pexels.com.</summary>
public sealed class PexelsSource(RotationHttp http, SourceGate apiGate, SourceGate imageGate, RotationKeyStore keys, TimeProvider time)
    : WebRotationSource(http, apiGate)
{
    public const string SearchBase = "https://api.pexels.com/v1/search";

    private readonly CandidatePool _pool = new(time);

    public override RotationSourceKind Kind => RotationSourceKind.Pexels;

    protected override SourceGate FetchGate => imageGate;

    public override IReadOnlyList<string> ThemesFor(RotationSettings s) => s.SearchThemes;

    public override bool CanGive(RotationSettings s) => s.Pexels && keys.Has(RotationKeyKind.Pexels) && ThemesFor(s).Count > 0 && !Gate.IsResting;

    public static Dictionary<string, string> Headers(string key) => new() { ["Authorization"] = key };

    public override async Task<IReadOnlyList<RotationCandidate>> FindAsync(RotationRequest request, CancellationToken ct)
    {
        var pooled = _pool.Get(request.Theme, request.Avoid);
        if (pooled.Count > 0)
        {
            return pooled;
        }

        if (keys.Get(RotationKeyKind.Pexels) is not { } key)
        {
            return [];
        }

        var url = SearchBase + "?query=" + Encode(request.Theme.ToLowerInvariant()) + "&orientation=landscape&size=large&per_page=40&page=" + (1 + request.Rng.Next(3));
        using var doc = await GetJsonAsync(url, Headers(key), ct);
        if (doc is null)
        {
            return [];
        }

        var found = Parse(doc.RootElement, request.Theme, Hosts);
        _pool.Put(request.Theme, found);
        return [.. found.Where(c => !request.Avoid.Contains(c.Id))];
    }

    public static List<RotationCandidate> Parse(JsonElement root, string theme, IReadOnlyList<string> hosts)
    {
        var found = new List<RotationCandidate>();
        var photos = Get(root, "photos");
        if (photos.ValueKind != JsonValueKind.Array)
        {
            return found;
        }

        foreach (var photo in photos.EnumerateArray())
        {
            var id = Get(photo, "id");
            var original = Str(Get(photo, "src"), "original");
            var width = Int(photo, "width");
            var height = Int(photo, "height");
            if (id.ValueKind != JsonValueKind.Number || original is null || !BigLandscape(width, height, 1.0) || width <= height
                || !Uri.TryCreate(original, UriKind.Absolute, out var uri) || !RotationHttp.IsAllowed(uri, hosts))
            {
                continue;
            }

            var who = RotationText.Plain(Str(photo, "photographer"), 50);
            found.Add(new RotationCandidate(
                "px" + id.GetRawText(), RotationSourceKind.Pexels, theme,
                original + (original.Contains('?') ? "&" : "?") + "auto=compress&cs=tinysrgb&w=2560",
                width, height,
                who.Length > 0 ? "Photo by " + who + " on Pexels" : "Photo on Pexels"));
        }

        return found;
    }
}
