using System.Text.Json;

namespace Couchbox.Launcher.Look;

/// <summary>
/// One picture a source can give. <see cref="Id"/> is stable per source, so it can be remembered. <see cref="Local"/> is a
/// full path for the user's own folders only: it is read when the picture is fetched and never saved or logged.
/// </summary>
public sealed record RotationCandidate(
    string Id,
    RotationSourceKind Source,
    string Theme,
    string? Url,
    int Width,
    int Height,
    string Credit,
    string? ShownPingUrl = null,
    string? Local = null);

/// <summary>What the engine asks of a source: the theme to look for, the ids to avoid and a random generator.</summary>
public sealed record RotationRequest(string Theme, IReadOnlySet<string> Avoid, Random Rng);

/// <summary>
/// A place pictures come from. It lists a few candidates for a theme (they have passed the source's own checks) and
/// fetches the one picked. Everything a source asks of the internet goes through <see cref="RotationHttp"/> and its own
/// <see cref="SourceGate"/>.
/// </summary>
public interface IRotationSource
{
    RotationSourceKind Kind { get; }

    /// <summary>True when the source is switched on, has what it needs (a key, a theme, a folder) and is not resting.</summary>
    bool CanGive(RotationSettings settings);

    /// <summary>The themes this source would look for with these settings.</summary>
    IReadOnlyList<string> ThemesFor(RotationSettings settings);

    Task<IReadOnlyList<RotationCandidate>> FindAsync(RotationRequest request, CancellationToken ct);

    /// <summary>The picture's bytes (still to be checked by <see cref="BackgroundImage.Process"/>), or null.</summary>
    Task<byte[]?> FetchAsync(RotationCandidate candidate, CancellationToken ct);

    /// <summary>Called only when a picture is really shown. Most sources do nothing.</summary>
    Task NotifyShownAsync(string pingUrl, CancellationToken ct);
}

/// <summary>What the four web sources share: the http helper, a gate, the picture download, and reading JSON safely.</summary>
public abstract class WebRotationSource(RotationHttp http, SourceGate gate) : IRotationSource
{
    protected RotationHttp Http { get; } = http;

    protected SourceGate Gate { get; } = gate;

    /// <summary>The gate for picture downloads. The keyed sources use a separate one: their picture hosts are not their API.</summary>
    protected virtual SourceGate FetchGate => Gate;

    public abstract RotationSourceKind Kind { get; }

    public abstract bool CanGive(RotationSettings settings);

    public abstract IReadOnlyList<string> ThemesFor(RotationSettings settings);

    public abstract Task<IReadOnlyList<RotationCandidate>> FindAsync(RotationRequest request, CancellationToken ct);

    public virtual Task NotifyShownAsync(string pingUrl, CancellationToken ct) => Task.CompletedTask;

    protected IReadOnlyList<string> Hosts => RotationLimits.Hosts(Kind);

    /// <summary>The picture itself, from an allowed host, at most 12 MB. A refusal or a network error rests the source.</summary>
    public virtual async Task<byte[]?> FetchAsync(RotationCandidate candidate, CancellationToken ct)
    {
        if (candidate.Url is null || !await FetchGate.AcquireAsync(ct))
        {
            return null;
        }

        var reply = await Http.GetAsync(candidate.Url, Hosts, RotationLimits.MaxPictureBytes, null, ct);
        FetchGate.Learn(reply);
        return reply.Ok ? reply.Body : null;
    }

    /// <summary>One JSON call (at most 2 MB), or null when it is not allowed now or failed.</summary>
    protected async Task<JsonDocument?> GetJsonAsync(string url, IReadOnlyDictionary<string, string>? headers, CancellationToken ct, SourceGate? extra = null)
    {
        if (!await Gate.AcquireAsync(ct) || (extra is not null && !extra.TryAcquire()))
        {
            return null;
        }

        var reply = await Http.GetAsync(url, Hosts, RotationLimits.MaxJsonBytes, headers, ct);
        Gate.Learn(reply);
        if (!reply.Ok)
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(reply.Body!);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    protected static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    protected static int Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;

    protected static JsonElement Get(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;

    /// <summary>A picture is wide enough for a TV: landscape (a bit wider than tall) and at least 1920 across.</summary>
    protected static bool BigLandscape(int width, int height, double ratio = 1.2) => width >= 1920 && height > 0 && width >= ratio * height;

    protected static string Encode(string text) => Uri.EscapeDataString(text);
}

/// <summary>A small remembered list of candidates for one theme, so one search call feeds several pictures.</summary>
public sealed class CandidatePool(TimeProvider time)
{
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(45);

    private readonly object _lock = new();
    private readonly Dictionary<string, (DateTimeOffset At, List<RotationCandidate> Items)> _by = [];

    public IReadOnlyList<RotationCandidate> Get(string theme, IReadOnlySet<string> avoid)
    {
        lock (_lock)
        {
            return _by.TryGetValue(theme, out var entry) && time.GetUtcNow() - entry.At < Fresh
                ? [.. entry.Items.Where(c => !avoid.Contains(c.Id))]
                : [];
        }
    }

    public void Put(string theme, IEnumerable<RotationCandidate> items)
    {
        lock (_lock)
        {
            _by[theme] = (time.GetUtcNow(), [.. items]);
        }
    }
}
