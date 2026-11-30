namespace Couchbox.Games;

/// <summary>
/// Fills box art from libretro-thumbnails, two downloads at a time.
/// A miss is a marker file, not an error, and the grid keeps the title card.
/// </summary>
public sealed class ArtFetcher
{
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _slots = new(2, 2);
    private readonly HashSet<string> _queued = new(StringComparer.Ordinal);

    public ArtFetcher(HttpClient http)
    {
        _http = http;
        _http.Timeout = TimeSpan.FromSeconds(20);
    }

    public static string BoxUrl(string repository, string canonicalName) =>
        Url(repository, "Named_Boxarts", canonicalName);

    public static string SnapUrl(string repository, string canonicalName) =>
        Url(repository, "Named_Snaps", canonicalName);

    public static string Url(string repository, string folder, string canonicalName)
    {
        var name = canonicalName.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            ? canonicalName
            : canonicalName + ".png";
        return "https://thumbnails.libretro.com/"
            + Uri.EscapeDataString(repository) + "/"
            + folder + "/"
            + Uri.EscapeDataString(name);
    }

    public static string ArtPath(string artDirectory, string gameId) =>
        Path.Combine(artDirectory, SafeId(gameId) + ".png");

    public void Enqueue(string gameId, string repository, string canonicalName, string artDirectory, ScrapeRequest? scrape = null)
    {
        var dest = ArtPath(artDirectory, gameId);
        var miss = dest + ".miss";
        var tried = scrape is null ? null : dest + "." + TriedMark(scrape.DevId);
        var haveArt = File.Exists(dest);
        var settled = haveArt || File.Exists(miss);
        if (settled && (tried is null || File.Exists(tried)))
        {
            return;
        }

        if (repository.Length == 0 && canonicalName.Length == 0 && scrape is null)
        {
            return;
        }

        lock (_queued)
        {
            if (!_queued.Add(gameId))
            {
                return;
            }
        }

        _ = FetchAsync(gameId, repository, canonicalName, dest, miss, scrape, tried);
    }

    private static string TriedMark(string devId)
    {
        var hash = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(devId));
        return Convert.ToHexString(hash)[..8].ToLowerInvariant() + ".ss";
    }

    private async Task FetchAsync(string gameId, string repository, string canonicalName, string dest, string miss, ScrapeRequest? scrape, string? tried)
    {
        await _slots.WaitAsync();
        try
        {
            var haveArt = File.Exists(dest);
            byte[]? bytes = null;
            if (!haveArt && repository.Length > 0 && canonicalName.Length > 0)
            {
                bytes = await TryDownload(BoxUrl(repository, canonicalName))
                    ?? await TryDownload(SnapUrl(repository, canonicalName));
            }

            if (scrape is not null)
            {
                var url = ScreenScraper.InfoUrl(scrape);
                if (url is not null)
                {
                    var body = await TryText(url);
                    var parsed = body is null ? null : ScreenScraper.Parse(body);
                    if (parsed is not null)
                    {
                        scrape.OnText?.Invoke(parsed);
                        if (!haveArt && bytes is null)
                        {
                            if (parsed.BoxUrl is not null)
                            {
                                bytes = await TryDownload(parsed.BoxUrl);
                            }

                            bytes ??= parsed.SnapUrl is null ? null : await TryDownload(parsed.SnapUrl);
                        }
                    }
                }

                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.WriteAllText(tried!, "");
                }
                catch (IOException)
                {
                }
            }

            if (haveArt)
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            if (bytes is null)
            {
                File.WriteAllText(miss, "");
                return;
            }

            var partial = dest + ".partial";
            await File.WriteAllBytesAsync(partial, bytes);
            File.Move(partial, dest, overwrite: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(miss)!);
                File.WriteAllText(miss, "");
            }
            catch (IOException)
            {
            }
        }
        finally
        {
            _slots.Release();
            lock (_queued)
            {
                _queued.Remove(gameId);
            }
        }
    }

    private async Task<string?> TryText(string url)
    {
        using var response = await _http.GetAsync(url);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        return await response.Content.ReadAsStringAsync();
    }

    private async Task<byte[]?> TryDownload(string url)
    {
        using var response = await _http.GetAsync(url);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var bytes = await response.Content.ReadAsByteArrayAsync();
        return LooksLikeImage(bytes) ? bytes : null;
    }

    internal static bool LooksLikeImage(byte[] bytes) =>
        bytes.Length > 8
        && ((bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            || (bytes[0] == 0xFF && bytes[1] == 0xD8));

    private static string SafeId(string gameId)
    {
        var chars = gameId.Where(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_').ToArray();
        return chars.Length == 0 ? "game" : new string(chars);
    }
}
