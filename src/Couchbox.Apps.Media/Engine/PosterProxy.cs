using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Couchbox.Apps.Media;

/// <summary>
/// Posters for the TV page. The TV's browser may only talk to the launcher, so it asks /media-data/poster/ID; the launcher fetches the picture from the service
/// (adding the key itself) or from Seerr's picture address, and keeps it: in memory first, then on disk (about 200 MB, oldest removed first).
/// It only serves posters of items Media itself listed (each gets an id when listed) and is never an open "fetch any address" proxy.
/// </summary>
public sealed class PosterProxy
{
    public const long MaxDiskBytes = 200L * 1024 * 1024;
    public const long MaxMemoryBytes = 48L * 1024 * 1024;
    public const int MaxPosterBytes = 6 * 1024 * 1024;
    public const int MaxKnown = 20000;
    public const string DefaultImageBase = "https://image.tmdb.org/t/p/w342";

    private readonly Func<MediaService, MediaConnection?> _connection;
    private readonly Func<SeerrOptions> _options;
    private readonly string _dir;
    private readonly Func<MediaService, HttpMessageHandler?>? _handlers;
    private readonly ConcurrentDictionary<MediaService, HttpClient> _clients = new();
    private readonly ConcurrentDictionary<string, PosterRef> _known = new();
    private readonly ConcurrentDictionary<string, byte[]> _memory = new();
    private readonly ConcurrentQueue<string> _order = new();
    private readonly SemaphoreSlim _outgoing = new(6, 6);
    private readonly object _diskGate = new();
    private long _memoryBytes;
    private int _writes;

    public PosterProxy(string cacheDir, Func<MediaService, MediaConnection?> connection, Func<SeerrOptions> options, Func<MediaService, HttpMessageHandler?>? handlers = null)
    {
        _dir = cacheDir;
        _connection = connection;
        _options = options;
        _handlers = handlers;
    }

    // One client per service (a test gives each its own pretend server); every one of them is behind the read-only gate.
    private HttpClient ClientFor(MediaService service) => _clients.GetOrAdd(service, s =>
    {
        var handler = _handlers?.Invoke(s);
        var inner = handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(4), UseCookies = false };
        return new HttpClient(new ReadOnlyHandler(inner, _ => false), disposeHandler: handler is null) { Timeout = TimeSpan.FromSeconds(8) };
    });

    public static string UrlFor(string id) => "/media-data/poster/" + id;

    public static bool ValidId(string? id) => id is { Length: 16 } && id.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    public int KnownCount => _known.Count;

    /// <summary>Tells the proxy this poster is part of a list on screen, and gives back the TV page's address for it.</summary>
    public string? Register(PosterRef? poster)
    {
        if (poster is null || poster.Path.Length == 0 || !poster.Path.StartsWith('/') || poster.Path.Contains("..") || poster.Path.Any(char.IsControl))
        {
            return null;
        }

        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(poster.Service + "|" + poster.Absolute + "|" + poster.Path)))[..16].ToLowerInvariant();
        if (_known.Count > MaxKnown)
        {
            _known.Clear();
        }

        _known[id] = poster;
        return UrlFor(id);
    }

    public async Task<(byte[] Bytes, string Type)?> GetAsync(string id, CancellationToken ct)
    {
        if (!ValidId(id) || !_known.TryGetValue(id, out var poster))
        {
            return null;
        }

        if (_memory.TryGetValue(id, out var cached) && TypeOf(cached) is { } cachedType)
        {
            return (cached, cachedType);
        }

        var file = Path.Combine(_dir, id);
        try
        {
            if (File.Exists(file))
            {
                var bytes = await File.ReadAllBytesAsync(file, ct);
                if (TypeOf(bytes) is { } type)
                {
                    Remember(id, bytes);
                    return (bytes, type);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        var fetched = await FetchAsync(poster, ct);
        if (fetched is null || TypeOf(fetched) is not { } fetchedType)
        {
            return null;
        }

        Remember(id, fetched);
        Save(id, fetched);
        return (fetched, fetchedType);
    }

    /// <summary>Picture types only (what posters are), by their first bytes, so a web page or text can never be served as a poster.</summary>
    public static string? TypeOf(byte[] b)
    {
        if (b.Length < 12)
        {
            return null;
        }

        if (b[0] == 0xFF && b[1] == 0xD8)
        {
            return "image/jpeg";
        }

        if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47)
        {
            return "image/png";
        }

        if (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P')
        {
            return "image/webp";
        }

        return b[0] == 'G' && b[1] == 'I' && b[2] == 'F' ? "image/gif" : null;
    }

    private async Task<byte[]?> FetchAsync(PosterRef poster, CancellationToken ct)
    {
        Uri uri;
        string? key = null;
        if (poster.Absolute)
        {
            // Seerr's pictures come from its picture server (TMDB), never from the Seerr address, and never with the key.
            var imageBase = _options().ImageBase ?? DefaultImageBase;
            uri = new Uri(imageBase.TrimEnd('/') + poster.Path);
        }
        else
        {
            if (_connection(poster.Service) is not { } c)
            {
                return null;
            }

            uri = c.Api(poster.Path);
            key = c.Key;
        }

        await _outgoing.WaitAsync(ct);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (key is not null)
            {
                request.Headers.TryAddWithoutValidation("X-Api-Key", key);
            }

            using var response = await ClientFor(poster.Service).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxPosterBytes)
            {
                return null;
            }

            using var buffer = new MemoryStream();
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await body.ReadAsync(chunk, ct)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > MaxPosterBytes)
                {
                    return null;
                }
            }

            return buffer.ToArray();
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            _outgoing.Release();
        }
    }

    private void Remember(string id, byte[] bytes)
    {
        if (!_memory.TryAdd(id, bytes))
        {
            return;
        }

        _order.Enqueue(id);
        if (Interlocked.Add(ref _memoryBytes, bytes.Length) > MaxMemoryBytes)
        {
            while (Interlocked.Read(ref _memoryBytes) > MaxMemoryBytes * 3 / 4 && _order.TryDequeue(out var oldest))
            {
                if (_memory.TryRemove(oldest, out var gone))
                {
                    Interlocked.Add(ref _memoryBytes, -gone.Length);
                }
            }
        }
    }

    private void Save(string id, byte[] bytes)
    {
        lock (_diskGate)
        {
            try
            {
                Directory.CreateDirectory(_dir);
                var file = Path.Combine(_dir, id);
                var temp = file + ".tmp";
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, file, overwrite: true);
                if (++_writes % 25 == 1)
                {
                    Prune();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Keeps the folder under the limit: the oldest pictures go first.</summary>
    public void Prune(long limit = MaxDiskBytes)
    {
        try
        {
            var files = new DirectoryInfo(_dir).GetFiles().Where(f => f.Name.Length == 16).OrderBy(f => f.LastWriteTimeUtc).ToList();
            var total = files.Sum(f => f.Length);
            foreach (var f in files)
            {
                if (total <= limit)
                {
                    break;
                }

                total -= f.Length;
                f.Delete();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
        }
    }

    public long DiskBytes()
    {
        try
        {
            return new DirectoryInfo(_dir).GetFiles().Sum(f => f.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
