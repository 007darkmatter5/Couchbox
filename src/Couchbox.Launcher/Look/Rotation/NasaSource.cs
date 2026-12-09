using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Look;

/// <summary>
/// NASA Image and Video Library (images-api.nasa.gov, no key). Space pictures only (and the custom word, if any): with
/// only other themes ticked there is nothing to search for. A picture is used only when its original is a JPEG, at least
/// 1920 wide and landscape. The ~large.jpg rendition (1920 wide, a few hundred KB) is taken when listed; ~orig.jpg only
/// when there is no ~large and the original's size is known and at most 12 MB. Other items are skipped.
/// The APOD service is not used: it needs a key and its demo key is not meant for a product.
/// </summary>
public sealed class NasaSource(RotationHttp http, SourceGate gate, TimeProvider time) : WebRotationSource(http, gate)
{
    public const string SearchBase = "https://images-api.nasa.gov/search";
    public const string AssetBase = "https://images-assets.nasa.gov/image/";

    /// <summary>What "Space" searches for; one is picked at random each time.</summary>
    public static readonly IReadOnlyList<string> SpaceQueries = ["galaxy", "nebula", "earth from space", "aurora", "planet", "star cluster"];

    private const int ResolvePerFind = 3;
    private static readonly Regex SafeId = new("^[A-Za-z0-9_.-]{1,100}$", RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

    private readonly CandidatePool _pool = new(time);

    public override RotationSourceKind Kind => RotationSourceKind.Nasa;

    public override IReadOnlyList<string> ThemesFor(RotationSettings s) =>
        [.. s.Themes.Where(t => t == "Space"), .. (string.IsNullOrEmpty(s.CustomWord) ? [] : new[] { s.CustomWord })];

    public override bool CanGive(RotationSettings s) => s.Nasa && ThemesFor(s).Count > 0 && !Gate.IsResting;

    public override async Task<IReadOnlyList<RotationCandidate>> FindAsync(RotationRequest request, CancellationToken ct)
    {
        var query = request.Theme == "Space" ? SpaceQueries[request.Rng.Next(SpaceQueries.Count)] : request.Theme;
        var items = _pool.Get(query, request.Avoid);
        if (items.Count == 0)
        {
            var url = SearchBase + "?q=" + Encode(query) + "&media_type=image&page=" + (1 + request.Rng.Next(5));
            using var doc = await GetJsonAsync(url, null, ct);
            if (doc is null)
            {
                return [];
            }

            var found = new List<RotationCandidate>();
            var list = Get(Get(doc.RootElement, "collection"), "items");
            if (list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    var data = Get(item, "data");
                    var first = data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0 ? data[0] : default;
                    var id = Str(first, "nasa_id");
                    if (id is null || !SafeId.IsMatch(id) || Str(first, "media_type") is not (null or "image"))
                    {
                        continue;
                    }

                    found.Add(new RotationCandidate(id, Kind, request.Theme, null, 0, 0, Credit(Str(first, "photographer"), Str(first, "center"))));
                }
            }

            _pool.Put(query, found);
            items = [.. found.Where(c => !request.Avoid.Contains(c.Id))];
        }

        var good = new List<RotationCandidate>();
        foreach (var item in items.OrderBy(_ => request.Rng.Next()).Take(ResolvePerFind))
        {
            if (await ResolveAsync(item, ct) is { } resolved)
            {
                good.Add(resolved);
            }
        }

        return good;
    }

    private async Task<RotationCandidate?> ResolveAsync(RotationCandidate item, CancellationToken ct)
    {
        using var meta = await GetJsonAsync(AssetBase + Encode(item.Id) + "/metadata.json", null, ct);
        if (meta is null || !PassesMetadata(meta.RootElement, out var width, out var height, out var size))
        {
            return null;
        }

        using var files = await GetJsonAsync(AssetBase + Encode(item.Id) + "/collection.json", null, ct);
        if (files is null || files.RootElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var urls = files.RootElement.EnumerateArray()
            .Select(e => e.ValueKind == JsonValueKind.String ? RotationHttp.Secure(e.GetString()) : null)
            .Where(u => u is not null && Uri.TryCreate(u, UriKind.Absolute, out var uri) && RotationHttp.IsAllowed(uri, Hosts))
            .ToList();
        var large = urls.FirstOrDefault(u => u!.EndsWith("~large.jpg", StringComparison.OrdinalIgnoreCase));
        if (large is not null)
        {
            // The large rendition is 1920 wide with the original's proportions.
            return item with { Url = large, Width = 1920, Height = Math.Max(1, (int)Math.Round(height * 1920.0 / width)) };
        }

        var original = size is > 0 && size <= RotationLimits.MaxPictureBytes
            ? urls.FirstOrDefault(u => u!.EndsWith("~orig.jpg", StringComparison.OrdinalIgnoreCase))
            : null;
        return original is null ? null : item with { Url = original, Width = width, Height = height };
    }

    /// <summary>JPEG (when the file type is given), at least 1920 wide, landscape. The original's file size (-1 when unknown) is returned, not checked.</summary>
    public static bool PassesMetadata(JsonElement meta, out int width, out int height, out long size)
    {
        width = height = 0;
        size = -1;
        if (meta.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        string? type = null;
        foreach (var p in meta.EnumerateObject())
        {
            if (p.Name.EndsWith("ImageWidth", StringComparison.OrdinalIgnoreCase) && Number(p.Value) is { } w)
            {
                width = (int)Math.Min(w, int.MaxValue);
            }
            else if (p.Name.EndsWith("ImageHeight", StringComparison.OrdinalIgnoreCase) && Number(p.Value) is { } h)
            {
                height = (int)Math.Min(h, int.MaxValue);
            }
            else if (p.Name.EndsWith("FileSize", StringComparison.OrdinalIgnoreCase))
            {
                size = Size(p.Value);
            }
            else if (p.Name.EndsWith("FileType", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
            {
                type = p.Value.GetString();
            }
        }

        return (type is null || type.Equals("JPEG", StringComparison.OrdinalIgnoreCase))
               && BigLandscape(width, height, 1.0) && width > height;
    }

    private static double? Number(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Number => e.GetDouble(),
        JsonValueKind.String when double.TryParse(e.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        _ => null,
    };

    // "11 MB", "512 kB", "2.9 MiB" or a plain number of bytes.
    private static long Size(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Number)
        {
            return e.TryGetInt64(out var n) ? n : -1;
        }

        var text = e.ValueKind == JsonValueKind.String ? e.GetString()?.Trim() ?? "" : "";
        var m = Regex.Match(text, @"^([0-9]+(?:\.[0-9]+)?)\s*([A-Za-z]*)$", RegexOptions.None, TimeSpan.FromMilliseconds(100));
        if (!m.Success || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return -1;
        }

        var unit = m.Groups[2].Value.ToLowerInvariant() switch
        {
            "" or "b" or "bytes" => 1d,
            "kb" or "kib" => 1024d,
            "mb" or "mib" => 1024d * 1024,
            "gb" or "gib" => 1024d * 1024 * 1024,
            _ => -1d,
        };
        return unit < 0 ? -1 : (long)(value * unit);
    }

    private static string Credit(string? photographer, string? center)
    {
        var who = RotationText.Plain(photographer, 40);
        var place = RotationText.Plain(center, 20);
        var nasa = place.Length > 0 ? "NASA/" + place : "NASA";
        return "Photo: " + (who.Length > 0 ? who + ", " + nasa : nasa);
    }
}
