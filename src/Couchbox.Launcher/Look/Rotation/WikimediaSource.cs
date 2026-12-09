using System.Text.Json;

namespace Couchbox.Launcher.Look;

/// <summary>
/// Wikimedia Commons featured pictures (no key), falling back to quality images when a theme has too few. It uses the
/// 2560 wide thumbnail Commons makes, which is far smaller than the original. Only wide landscape JPEGs are kept. The
/// credit is the artist (tags and entities removed), the licence and "Wikimedia Commons".
/// </summary>
public sealed class WikimediaSource(RotationHttp http, SourceGate gate, TimeProvider time) : WebRotationSource(http, gate)
{
    public const string ApiBase = "https://commons.wikimedia.org/w/api.php";
    public const string Featured = "Featured_pictures_on_Wikimedia_Commons";
    public const string Quality = "Quality_images";

    private const int FewIsUnder = 3;

    private readonly CandidatePool _pool = new(time);
    private readonly Dictionary<string, bool> _useQuality = [];

    public override RotationSourceKind Kind => RotationSourceKind.Wikimedia;

    public override IReadOnlyList<string> ThemesFor(RotationSettings s) => s.SearchThemes;

    public override bool CanGive(RotationSettings s) => s.Wikimedia && ThemesFor(s).Count > 0 && !Gate.IsResting;

    public override async Task<IReadOnlyList<RotationCandidate>> FindAsync(RotationRequest request, CancellationToken ct)
    {
        var pooled = _pool.Get(request.Theme, request.Avoid);
        if (pooled.Count > 0)
        {
            return pooled;
        }

        bool quality;
        lock (_useQuality)
        {
            quality = _useQuality.GetValueOrDefault(request.Theme);
        }

        var search = request.Theme + " incategory:" + (quality ? Quality : Featured) + " filemime:image/jpeg filew:>1919";
        var url = ApiBase + "?action=query&format=json&generator=search&gsrnamespace=6&gsrsearch=" + Encode(search)
                  + "&gsrlimit=30&gsroffset=" + request.Rng.Next(0, 91)
                  + "&prop=imageinfo&iiprop=" + Encode("url|size|mime|extmetadata") + "&iiextmetadatafilter=" + Encode("Artist|LicenseShortName|ObjectName")
                  + "&iiurlwidth=2560";
        using var doc = await GetJsonAsync(url, null, ct);
        if (doc is null)
        {
            return [];
        }

        var found = Parse(doc.RootElement, request.Theme, Hosts);
        lock (_useQuality)
        {
            // Too few featured pictures for this theme: try the quality ones next time (and back again if that is thin too).
            _useQuality[request.Theme] = found.Count < FewIsUnder ? !quality : quality;
        }

        _pool.Put(request.Theme, found);
        return [.. found.Where(c => !request.Avoid.Contains(c.Id))];
    }

    /// <summary>The usable pictures in a Commons answer: JPEG, landscape, at least 1920 wide, thumbnail on an allowed host.</summary>
    public static List<RotationCandidate> Parse(JsonElement root, string theme, IReadOnlyList<string> hosts)
    {
        var found = new List<RotationCandidate>();
        var pages = Get(Get(root, "query"), "pages");
        if (pages.ValueKind != JsonValueKind.Object)
        {
            return found;
        }

        foreach (var page in pages.EnumerateObject())
        {
            var infos = Get(page.Value, "imageinfo");
            var info = infos.ValueKind == JsonValueKind.Array && infos.GetArrayLength() > 0 ? infos[0] : default;
            var thumb = Str(info, "thumburl");
            var width = Int(info, "width");
            var height = Int(info, "height");
            if (thumb is null || Str(info, "mime") is not (null or "image/jpeg") || !BigLandscape(width, height)
                || !Uri.TryCreate(thumb, UriKind.Absolute, out var uri) || !RotationHttp.IsAllowed(uri, hosts))
            {
                continue;
            }

            var meta = Get(info, "extmetadata");
            var artist = RotationText.Plain(Str(Get(meta, "Artist"), "value"), 60);
            var license = RotationText.Plain(Str(Get(meta, "LicenseShortName"), "value"), 30);
            var parts = new[] { artist, license, "Wikimedia Commons" }.Where(p => p.Length > 0);
            found.Add(new RotationCandidate("wm" + page.Name, RotationSourceKind.Wikimedia, theme, thumb, width, height, "Photo: " + string.Join(", ", parts)));
        }

        return found;
    }
}
