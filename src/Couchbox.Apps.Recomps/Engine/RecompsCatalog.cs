using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Couchbox.Launcher.Apps;

/// <summary>One recomp of RecompLauncher's public list: what a folder is matched by, and its cover picture.</summary>
public sealed record RecompCatalogEntry(string Id, string Name, string Repo, string? Game, string? Cover, string? Origin = null);

/// <summary>
/// Names the recomps found in the folder and finds their box art, from RecompLauncher's own public list (its project's website). The list is large, so it is
/// fetched once, cut down to the few fields used and kept on the box for two weeks; a failed try is not repeated for an hour. All of it runs apart from the
/// page: with no network the grid still shows every recomp, with the folder's name and a title card. Nothing about the box or its folders is sent.
/// </summary>
public sealed class RecompsCatalog
{
    public const string ListUrl = "https://recomplauncher.com/pc-catalog.json";
    public static readonly TimeSpan Fresh = TimeSpan.FromDays(14);
    public static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);
    public const int MaxListBytes = 40 * 1024 * 1024;
    public const int MaxArtBytes = 5 * 1024 * 1024;
    private static readonly string[] ArtHosts = ["recompstore.com", "recomplauncher.com"];

    private readonly AppsPaths _apps;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly Dictionary<string, string> _keys = new(StringComparer.Ordinal);
    private IReadOnlyList<RecompCatalogEntry> _entries = [];
    private bool _loaded;
    private DateTimeOffset _failedAt = DateTimeOffset.MinValue;
    private int _running;

    public RecompsCatalog(AppsPaths apps, HttpClient? http = null, TimeProvider? time = null)
    {
        _apps = apps;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Raised (from a pool thread) when a name or a picture became known for something the page may be showing.</summary>
    public event Action? Learned;

    private string IndexFile => Path.Combine(_apps.RecompsArtDir, "catalog-index.json");

    public string ArtFileFor(string id) => Path.Combine(_apps.RecompsArtDir, Path.GetFileName(id) + ".img");

    /// <summary>The same game with its catalog name and cover when the list knows it (matched by the folder's name), else unchanged.</summary>
    public RecompGame Identify(RecompGame game)
    {
        EnsureLoaded();
        IReadOnlyList<RecompCatalogEntry> entries;
        lock (_lock)
        {
            entries = _entries;
        }

        return Match(game, entries) is { } hit ? game with { Title = hit.Name, CatalogId = hit.Id, CoverUrl = hit.Cover, Origin = hit.Origin is { Length: > 0 } ? hit.Origin : game.Origin } : game;
    }

    /// <summary>
    /// Exact name first (the folder's name equals a recomp's id, name or repository name), then exact on the recomp's game name ("ActRaiser" for
    /// "ActRaiser Recompiled"), then a recomp whose name or game name the folder's name starts with (8 letters or more, longest first).
    /// </summary>
    public static RecompCatalogEntry? Match(RecompGame game, IReadOnlyList<RecompCatalogEntry> entries)
    {
        var key = RecompsScanner.Normalize(game.FolderName);
        if (key.Length < 3 || entries.Count == 0)
        {
            return null;
        }

        static string RepoName(string repo) => RecompsScanner.Normalize(repo.Contains('/') ? repo[(repo.LastIndexOf('/') + 1)..] : repo);
        var exact = entries.FirstOrDefault(e => RecompsScanner.Normalize(e.Id) == key || RecompsScanner.Normalize(e.Name) == key || RepoName(e.Repo) == key);
        if (exact is not null)
        {
            return exact;
        }

        var byGame = entries.FirstOrDefault(e => !string.IsNullOrWhiteSpace(e.Game) && RecompsScanner.Normalize(e.Game) == key);
        if (byGame is not null)
        {
            return byGame;
        }

        static int PrefixLength(RecompCatalogEntry e, string key)
        {
            var best = 0;
            foreach (var text in new[] { e.Name, e.Game })
            {
                if (!string.IsNullOrEmpty(text) && RecompsScanner.Normalize(text) is { Length: >= 8 } n && key.StartsWith(n, StringComparison.Ordinal))
                {
                    best = Math.Max(best, n.Length);
                }
            }

            return best;
        }

        return entries
            .Select(e => (Entry: e, Length: PrefixLength(e, key)))
            .Where(x => x.Length > 0)
            .OrderByDescending(x => x.Length)
            .Select(x => x.Entry)
            .FirstOrDefault();
    }

    /// <summary>The picture for this recomp, as a file on the box or in its folder, or null while none is known. Never fetches.</summary>
    public string? LocalArt(RecompGame game)
    {
        var cached = ArtFileFor(game.Id);
        if (File.Exists(cached))
        {
            return cached;
        }

        // A lone AppImage kept directly in the recomps folder has no folder of its own: the folder's pictures are not its.
        if (Path.GetFileName(game.Folder) != game.FolderName)
        {
            return null;
        }

        try
        {
            foreach (var name in new[] { "cover", "box", "boxart", "folder", "poster", "front" })
            {
                foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".webp" })
                {
                    var file = new FileInfo(Path.Combine(game.Folder, name + ext));
                    if (file.Exists && file.LinkTarget is null && file.Length is > 0 and <= MaxArtBytes)
                    {
                        return file.FullName;
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // No local picture.
        }

        return null;
    }

    /// <summary>The opaque key the page asks for a picture by (never a path).</summary>
    public string KeyFor(RecompGame game, string file)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(game.Id + "|" + file)))[..16].ToLowerInvariant();
        lock (_lock)
        {
            _keys[key] = file;
        }

        return key;
    }

    public bool TryGet(string key, out string file)
    {
        lock (_lock)
        {
            return _keys.TryGetValue(key, out file!);
        }
    }

    /// <summary>Learns names and pictures for what the page shows, apart from the page. One run at a time; never throws.</summary>
    public void LearnInBackground(IReadOnlyList<RecompGame> games)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var before = _loaded;
                if (!await EnsureListAsync())
                {
                    return;
                }

                var changed = !before;
                foreach (var game in games)
                {
                    var known = Identify(game);
                    if (known.CoverUrl is { } url && !File.Exists(ArtFileFor(known.Id)) && await FetchArtAsync(url, ArtFileFor(known.Id)))
                    {
                        changed = true;
                    }
                }

                if (changed)
                {
                    Learned?.Invoke();
                }
            }
            catch (Exception e) when (e is IOException or HttpRequestException or TaskCanceledException or JsonException or UnauthorizedAccessException)
            {
                _failedAt = _time.GetUtcNow();
            }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
            }
        });
    }

    private void EnsureLoaded()
    {
        lock (_lock)
        {
            if (_loaded)
            {
                return;
            }

            _loaded = true;
        }

        try
        {
            if (File.Exists(IndexFile) && JsonSerializer.Deserialize<List<RecompCatalogEntry>>(File.ReadAllText(IndexFile)) is { } list)
            {
                lock (_lock)
                {
                    _entries = list;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // Fetched again below.
        }
    }

    private async Task<bool> EnsureListAsync()
    {
        EnsureLoaded();
        if (_entries.Count > 0 && File.Exists(IndexFile) && _time.GetUtcNow() - File.GetLastWriteTimeUtc(IndexFile) < Fresh)
        {
            return true;
        }

        if (_time.GetUtcNow() - _failedAt < RetryAfter)
        {
            return _entries.Count > 0;
        }

        try
        {
            using var response = await _http.GetAsync(ListUrl, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxListBytes)
            {
                _failedAt = _time.GetUtcNow();
                return _entries.Count > 0;
            }

            await using var body = await response.Content.ReadAsStreamAsync();
            var entries = await ParseListAsync(body);
            if (entries.Count == 0)
            {
                _failedAt = _time.GetUtcNow();
                return _entries.Count > 0;
            }

            Directory.CreateDirectory(_apps.RecompsArtDir);
            var temp = IndexFile + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(entries));
            File.Move(temp, IndexFile, overwrite: true);
            lock (_lock)
            {
                _entries = entries;
            }

            return true;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or JsonException)
        {
            _failedAt = _time.GetUtcNow();
            return _entries.Count > 0;
        }
    }

    /// <summary>Reads the public list's "apps" and keeps id, name, repository, game and cover (Linux-capable recomps first matter little: all are kept).</summary>
    public static async Task<List<RecompCatalogEntry>> ParseListAsync(Stream json)
    {
        using var doc = await JsonDocument.ParseAsync(json);
        var list = new List<RecompCatalogEntry>();
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("apps", out var apps) || apps.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        foreach (var app in apps.EnumerateArray())
        {
            if (app.ValueKind == JsonValueKind.Object && Text(app, "id") is { Length: > 0 } id && Text(app, "name") is { Length: > 0 } name)
            {
                var cover = Text(app, "cover");
                list.Add(new RecompCatalogEntry(id, name, Text(app, "repo") ?? string.Empty, Text(app, "game"), IsArtUrl(cover) ? cover : null, Text(app, "origin")));
            }
        }

        return list;
    }

    /// <summary>An https picture on the project's own media hosts: nothing else is ever fetched.</summary>
    public static bool IsArtUrl(string? url) =>
        url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && ArtHosts.Any(h => uri.Host == h || uri.Host.EndsWith("." + h, StringComparison.Ordinal));

    private async Task<bool> FetchArtAsync(string url, string file)
    {
        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is null or > MaxArtBytes
                || response.Content.Headers.ContentType?.MediaType is not { } type || !type.StartsWith("image/", StringComparison.Ordinal))
            {
                return false;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync();
            if (bytes.Length is 0 or > MaxArtBytes || ContentTypeOf(bytes) is null)
            {
                return false;
            }

            Directory.CreateDirectory(_apps.RecompsArtDir);
            var temp = file + ".tmp";
            await File.WriteAllBytesAsync(temp, bytes);
            File.Move(temp, file, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The picture type by its first bytes (PNG, JPEG, WebP, GIF), or null when it is none of them.</summary>
    public static string? ContentTypeOf(ReadOnlySpan<byte> b) =>
        b.Length >= 12 && b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G' ? "image/png"
        : b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF ? "image/jpeg"
        : b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P' ? "image/webp"
        : b.Length >= 6 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F' ? "image/gif"
        : null;
}
