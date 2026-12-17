using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Couchbox.Launcher.Apps;

public sealed record GameArtOptions
{
    /// <summary>The longest any one look at, or write to, a share or folder may take.</summary>
    public TimeSpan FileTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Reading a game file to work out its CRC.</summary>
    public TimeSpan CrcTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan MissRetry { get; init; } = TimeSpan.FromDays(7);

    public int MaxCrcBytes { get; init; } = 16 * 1024 * 1024;

    public string LibretroBase { get; init; } = "https://raw.githubusercontent.com/libretro-thumbnails";

    public string ScreenScraperUrl { get; init; } = "https://api.screenscraper.fr/api2/jeuInfos.php";

    /// <summary>How many libretro downloads run at once (ScreenScraper is always one at a time).</summary>
    public int LibretroParallel { get; init; } = 2;
}

/// <summary>
/// Finds, downloads and saves box art for the Games page in the background, and remembers where each
/// picture is (in memory, under an opaque key) so the launcher can serve it. Order: the household's own
/// picture on the share, the box cache, libretro, ScreenScraper (only with a saved login), else nothing
/// (the page draws a title card). Offline is never an error: a network failure writes nothing and is tried
/// again the next time the page asks.
/// </summary>
public sealed class GameArtResolver : IDisposable, IGameLoadingArt
{
    private enum Fetch
    {
        Hit,
        Miss,
        Failed,
    }

    private sealed class Batch
    {
        public readonly ConcurrentDictionary<string, Lazy<Task<Dictionary<string, string>?>>> Dirs = new();
        public readonly ConcurrentDictionary<string, bool> BadFolders = new();
    }

    private sealed record Item(GameEntry Game, string Key, Batch Batch, CancellationToken Token);

    private static readonly string[] Regions = ["us", "wor", "eu", "jp", "ss"];

    private readonly GamesPaths _paths;
    private readonly ScreenScraperLoginStore _login;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly GameArtOptions _options;
    private readonly Channel<Item> _queue = Channel.CreateUnbounded<Item>();
    private readonly ConcurrentDictionary<string, GameArtFile> _found = new();
    private readonly ConcurrentDictionary<string, bool> _queued = new();
    private readonly SemaphoreSlim _libretroGate;
    private readonly SemaphoreSlim _screenScraperGate = new(1);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _startLock = new();
    private bool _started;
    private int _pending;

    /// <summary>Games queued or being looked up right now. 0 means the resolver is idle.</summary>
    public int Pending => Volatile.Read(ref _pending);

    public GameArtResolver(
        GamesPaths paths,
        ScreenScraperLoginStore login,
        HttpClient http,
        TimeProvider? time = null,
        Action<string>? log = null,
        GameArtOptions? options = null)
    {
        _paths = paths;
        _login = login;
        _http = http;
        _time = time ?? TimeProvider.System;
        _log = log ?? (line => Console.Error.WriteLine(line));
        _options = options ?? new GameArtOptions();
        _libretroGate = new SemaphoreSlim(_options.LibretroParallel);
    }

    /// <summary>Raised (from a background thread) with the game's key when its picture becomes known.</summary>
    public event Action<string>? ArtFound;

    /// <summary>The key the page and the /games-art endpoint use for this game.</summary>
    public static string KeyFor(GameEntry game) => GameArtFiles.KeyFor(game);

    /// <summary>"/games-art/KEY" if the picture is known, else null (draw a title card).</summary>
    public string? ArtUrl(GameEntry game)
    {
        var key = KeyFor(game);
        return _found.ContainsKey(key) ? "/games-art/" + key : null;
    }

    public bool TryGet(string key, out GameArtFile file) => _found.TryGetValue(key, out file!);

    /// <summary>The picture file the Games page shows for this game, if it is already known (a file on the box; nothing is fetched). The Loading card uses it.</summary>
    public string? LocalArtFile(GameEntry game) => LocalFile(game);

    public string? LocalFile(GameEntry game) => TryGet(KeyFor(game), out var file) ? file.Path : null;

    /// <summary>
    /// Queues the games that have no known picture yet. Returns at once. Games already known, already
    /// queued are skipped; games with no art are looked at again each time (cheap file checks, and the miss
    /// markers keep the network quiet), so a picture you add later shows up. When <paramref name="ct"/> is cancelled (the page went
    /// away) work that has not started is dropped; what is running may finish.
    /// </summary>
    public void Request(IEnumerable<GameEntry> games, CancellationToken ct = default)
    {
        EnsureStarted();
        var batch = new Batch();
        foreach (var game in games)
        {
            var key = KeyFor(game);
            if (_found.ContainsKey(key))
            {
                continue;
            }

            if (_queued.TryAdd(key, true))
            {
                Interlocked.Increment(ref _pending);
                _queue.Writer.TryWrite(new Item(game, key, batch, ct));
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _queue.Writer.TryComplete();
        _stop.Dispose();
    }

    private void EnsureStarted()
    {
        lock (_startLock)
        {
            if (_started)
            {
                return;
            }

            _started = true;
            for (var i = 0; i < 2; i++)
            {
                _ = Task.Run(WorkAsync);
            }
        }
    }

    private async Task WorkAsync()
    {
        try
        {
            await foreach (var item in _queue.Reader.ReadAllAsync(_stop.Token))
            {
                try
                {
                    if (!item.Token.IsCancellationRequested)
                    {
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(item.Token, _stop.Token);
                        await ProcessAsync(item, linked.Token);
                    }
                }
                catch (OperationCanceledException)
                {
                    // The page went away: nothing is remembered, so the next visit asks again.
                }
                catch (Exception e)
                {
                    _log($"couchbox-games: art lookup failed ({e.GetType().Name})");
                }
                finally
                {
                    _queued.TryRemove(item.Key, out _);
                    Interlocked.Decrement(ref _pending);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    // ---- one game -----------------------------------------------------------------------

    private async Task ProcessAsync(Item item, CancellationToken ct)
    {
        var game = item.Game;
        var found = await FindOwnAsync(game, item.Batch, ct) ?? await FindBoxAsync(game, ct);
        if (found is not null)
        {
            Known(item.Key, found);
            return;
        }

        var system = ArtSystems.Find(game.SystemId);
        if (system is null)
        {
            return;
        }

        var now = _time.GetUtcNow();
        var login = _login.Load();
        var loginStamp = _login.SavedAt;
        var misses = await ReadMissesAsync(game, ct);
        var keep = new Dictionary<string, DateTimeOffset>();
        var tryLibretro = true;
        if (misses.TryGetValue("libretro", out var libretroAt) && now - libretroAt < _options.MissRetry)
        {
            tryLibretro = false;
            keep["libretro"] = libretroAt;
        }

        var tryScreenScraper = login is not null;
        if (login is not null && misses.TryGetValue("screenscraper", out var ssAt) && now - ssAt < _options.MissRetry
            && !(loginStamp is { } loginAt && loginAt > ssAt))
        {
            tryScreenScraper = false;
            keep["screenscraper"] = ssAt;
        }

        byte[]? image = null;
        if (tryLibretro)
        {
            var list = ArtNameLists.For(system.Id);
            // An arcade game is listed by its full MAME description first; the zip's own name is the fallback.
            var name = ArtLookupNames(game).Select(b => list?.Match(b)).FirstOrDefault(n => n is not null);
            if (name is null)
            {
                keep["libretro"] = now;
            }
            else
            {
                var (outcome, bytes) = await FromLibretroAsync(system, name, ct);
                if (outcome == Fetch.Hit)
                {
                    image = bytes;
                }
                else if (outcome == Fetch.Miss)
                {
                    keep["libretro"] = now;
                }
            }
        }

        if (image is null && tryScreenScraper)
        {
            var (outcome, bytes) = await FromScreenScraperAsync(login!, system, game, ct);
            if (outcome == Fetch.Hit)
            {
                image = bytes;
            }
            else if (outcome == Fetch.Miss)
            {
                keep["screenscraper"] = now;
            }
        }

        if (image is not null)
        {
            var savedPath = await SaveAsync(game, system, image, item.Batch, ct);
            if (savedPath is not null)
            {
                Known(item.Key, savedPath);
                return;
            }
        }

        // Only real misses are written. Offline or busy is not a miss: it adds nothing, and the next visit tries again.
        if (keep.Count > 0)
        {
            await WriteMissesAsync(game, keep, ct);
        }
    }

    private static IEnumerable<string> ArtLookupNames(GameEntry game) =>
        game.ArtName is { Length: > 0 } described ? game.ArtBases.Prepend(described) : game.ArtBases;

    private void Known(string key, string path)
    {
        _found[key] = new GameArtFile(path, GameArtFiles.ContentTypeFor(path));
        try
        {
            ArtFound?.Invoke(key);
        }
        catch (Exception)
        {
            // A broken subscriber must not stop the art.
        }
    }

    // ---- 1 and 2: pictures that are already there ---------------------------------------

    private async Task<string?> FindOwnAsync(GameEntry game, Batch batch, CancellationToken ct)
    {
        var folder = game.Folder;
        // An archived game: the archive's name first, then the name of the file inside it.
        foreach (var b in game.ArtBases)
        {
            (string Dir, string Name)[] places =
            [
                (folder, b),
                (Path.Combine(folder, "boxart"), b),
                (Path.Combine(folder, "images"), b + "-image"),
                (Path.Combine(folder, "images"), b),
                (Path.Combine(folder, "media", "box2dfront"), b),
                (Path.Combine(folder, "covers"), b),
            ];
            foreach (var (dir, name) in places)
            {
                var listing = await ListAsync(batch, dir, ct);
                if (listing is null)
                {
                    continue;
                }

                foreach (var ext in GameArtFiles.Extensions)
                {
                    if (listing.TryGetValue((name + ext).ToLowerInvariant(), out var actual))
                    {
                        return Path.Combine(dir, actual);
                    }
                }
            }
        }

        return null;
    }

    /// <summary>The file names in a folder (lower case to real name), looked at once per page visit. Null if it is missing or does not answer.</summary>
    private async Task<Dictionary<string, string>?> ListAsync(Batch batch, string dir, CancellationToken ct)
    {
        var lazy = batch.Dirs.GetOrAdd(dir, d => new Lazy<Task<Dictionary<string, string>?>>(async () =>
        {
            var (done, value) = await GameArtFiles.Offload(() =>
            {
                if (!Directory.Exists(d))
                {
                    return null;
                }

                var map = new Dictionary<string, string>();
                foreach (var file in Directory.EnumerateFiles(d))
                {
                    var name = Path.GetFileName(file);
                    map.TryAdd(name.ToLowerInvariant(), name);
                }

                return map;
            }, _options.FileTimeout);
            if (!done)
            {
                batch.BadFolders[d] = true;
            }

            return done ? value : null;
        }));
        return await lazy.Value.WaitAsync(ct);
    }

    private async Task<string?> FindBoxAsync(GameEntry game, CancellationToken ct)
    {
        var dir = GameArtFiles.BoxDir(_paths, game.SystemId);
        var names = game.ArtBases.Select(GameArtFiles.SafeBase).ToList();
        var (done, value) = await GameArtFiles.Offload(
            () => names.SelectMany(n => new[] { ".png", ".jpg" }.Select(e => Path.Combine(dir, n + e))).FirstOrDefault(File.Exists),
            _options.FileTimeout,
            ct);
        return done ? value : null;
    }

    // ---- misses -------------------------------------------------------------------------

    private string MissFile(GameEntry game) =>
        Path.Combine(GameArtFiles.BoxDir(_paths, game.SystemId), GameArtFiles.SafeBase(game.FileBase) + ".miss");

    /// <summary>Lines of "source unix-seconds". Missing or unreadable means no misses.</summary>
    private async Task<Dictionary<string, DateTimeOffset>> ReadMissesAsync(GameEntry game, CancellationToken ct)
    {
        var file = MissFile(game);
        var (done, text) = await GameArtFiles.Offload(() => File.Exists(file) ? File.ReadAllText(file) : null, _options.FileTimeout, ct);
        var result = new Dictionary<string, DateTimeOffset>();
        if (!done || text is null)
        {
            return result;
        }

        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', 2);
            if (parts.Length == 2 && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
                && seconds < 253402300799)
            {
                result[parts[0]] = DateTimeOffset.FromUnixTimeSeconds(seconds);
            }
        }

        return result;
    }

    /// <summary>Only ever on the box, never on the share. Our own marker, so replacing it is fine.</summary>
    private async Task WriteMissesAsync(GameEntry game, Dictionary<string, DateTimeOffset> misses, CancellationToken ct)
    {
        var file = MissFile(game);
        var text = string.Concat(misses.OrderBy(m => m.Key, StringComparer.Ordinal)
            .Select(m => $"{m.Key} {m.Value.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}\n"));
        await GameArtFiles.Offload(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp = file + ".tmp";
            File.WriteAllText(temp, text);
            File.Move(temp, file, overwrite: true);
            return true;
        }, _options.FileTimeout, ct);
    }

    // ---- 3: libretro --------------------------------------------------------------------

    private async Task<(Fetch, byte[]?)> FromLibretroAsync(ArtSystem system, string name, CancellationToken ct)
    {
        var root = $"{_options.LibretroBase}/{system.Repo}/HEAD/Named_Boxarts/";
        await _libretroGate.WaitAsync(ct);
        try
        {
            var (outcome, bytes, text) = await DownloadAsync(root + Uri.EscapeDataString(name) + ".png", ct);
            if (outcome != Fetch.Miss || text is null)
            {
                return (outcome, bytes);
            }

            // A git symlink: the file holds the name of the real picture. Followed once.
            var target = SymlinkTarget(text);
            if (target is null)
            {
                return (Fetch.Miss, null);
            }

            var (second, secondBytes, _) = await DownloadAsync(root + target, ct);
            return (second, secondBytes);
        }
        finally
        {
            _libretroGate.Release();
        }
    }

    /// <summary>
    /// The escaped relative path inside Named_Boxarts/ a symlink body points to, or null if it points anywhere
    /// else (an absolute path, "..", odd characters).
    /// </summary>
    public static string? SymlinkTarget(string body)
    {
        var text = body.Trim();
        if (text.Length == 0 || text.Length >= 300 || !text.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            || text.Any(char.IsControl) || text.StartsWith('/') || text.Contains('\\') || text.Contains(':'))
        {
            return null;
        }

        var parts = new List<string>();
        foreach (var part in text.Split('/'))
        {
            if (part == ".")
            {
                continue;
            }

            if (part.Length == 0 || part == "..")
            {
                return null;
            }

            parts.Add(Uri.EscapeDataString(part));
        }

        return parts.Count == 0 ? null : string.Join('/', parts);
    }

    /// <summary>
    /// One download. Miss with text means "not a picture but short text" (maybe a symlink). The URL is never
    /// logged, and neither is any exception message (it can carry the URL).
    /// </summary>
    private async Task<(Fetch, byte[]?, string?)> DownloadAsync(string url, CancellationToken ct, bool lenient = false)
    {
        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                var code = (int)response.StatusCode;
                return (code is >= 400 and < 500 && code != 429 || lenient ? Fetch.Miss : Fetch.Failed, null, null);
            }

            if (response.Content.Headers.ContentLength > GameArtFiles.MaxImageBytes)
            {
                return (Fetch.Miss, null, null);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[16384];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > GameArtFiles.MaxImageBytes)
                {
                    return (Fetch.Miss, null, null);
                }
            }

            var bytes = buffer.ToArray();
            if (GameArtFiles.ImageExtension(bytes) is not null)
            {
                return (Fetch.Hit, bytes, null);
            }

            return (Fetch.Miss, null, bytes.Length < 300 ? Encoding.UTF8.GetString(bytes) : null);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException or InvalidOperationException && !ct.IsCancellationRequested)
        {
            return (Fetch.Failed, null, null);
        }
    }

    // ---- 4: ScreenScraper ---------------------------------------------------------------

    /// <summary>The jeuInfos request. Holds the login in its query: build it, send it, and never log it.</summary>
    public static string ScreenScraperRequest(string baseUrl, ScreenScraperLogin login, ArtSystem system, string romFileName, long? size, string? crc)
    {
        var q = new List<(string, string)>
        {
            ("devid", login.DevId),
            ("devpassword", login.DevPassword),
            ("softname", "Couchbox"),
            ("output", "json"),
        };
        if (login.HasUser)
        {
            q.Add(("ssid", login.User!));
            q.Add(("sspassword", login.UserPassword!));
        }

        q.Add(("systemeid", system.ScreenScraperId.ToString(CultureInfo.InvariantCulture)));
        q.Add(("romtype", "rom"));
        q.Add(("romnom", romFileName));
        if (size is { } s)
        {
            q.Add(("romtaille", s.ToString(CultureInfo.InvariantCulture)));
        }

        if (crc is not null)
        {
            q.Add(("crc", crc));
        }

        return baseUrl + "?" + string.Join('&', q.Select(p => p.Item1 + "=" + Uri.EscapeDataString(p.Item2)));
    }

    /// <summary>The https box-2D picture address in a jeuInfos answer, best region first. Null if there is none.</summary>
    public static string? PickBox2D(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("response", out var response)
                || !response.TryGetProperty("jeu", out var jeu)
                || !jeu.TryGetProperty("medias", out var medias)
                || medias.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var boxes = new List<(string Region, string Url)>();
            foreach (var media in medias.EnumerateArray())
            {
                if (media.ValueKind == JsonValueKind.Object
                    && Text(media, "type") == "box-2D"
                    && Text(media, "url") is { } url
                    && Uri.TryCreate(url, UriKind.Absolute, out var uri)
                    && uri.Scheme == Uri.UriSchemeHttps)
                {
                    boxes.Add((Text(media, "region") ?? "", url));
                }
            }

            foreach (var region in Regions)
            {
                var hit = boxes.FirstOrDefault(b => b.Region == region);
                if (hit.Url is not null)
                {
                    return hit.Url;
                }
            }

            return boxes.Count > 0 ? boxes[0].Url : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private async Task<(Fetch, byte[]?)> FromScreenScraperAsync(ScreenScraperLogin login, ArtSystem system, GameEntry game, CancellationToken ct)
    {
        var (size, crc) = await SizeAndCrcAsync(game, ct);
        var url = ScreenScraperRequest(_options.ScreenScraperUrl, login, system, game.InnerFileName ?? game.FileName, size, crc);
        await _screenScraperGate.WaitAsync(ct);
        try
        {
            string json;
            try
            {
                using var response = await _http.GetAsync(url, ct);
                if (!response.IsSuccessStatusCode)
                {
                    // Busy or over quota (429/430/431) or a server error is not "no such game": try again later.
                    var code = (int)response.StatusCode;
                    return (code is 429 or 430 or 431 or >= 500 ? Fetch.Failed : Fetch.Miss, null);
                }

                json = await response.Content.ReadAsStringAsync(ct);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                return (Fetch.Failed, null);
            }

            var pictureUrl = PickBox2D(json);
            if (pictureUrl is null)
            {
                return (Fetch.Miss, null);
            }

            var (outcome, bytes, _) = await DownloadAsync(pictureUrl, ct, lenient: true);
            return (outcome, bytes);
        }
        finally
        {
            _screenScraperGate.Release();
        }
    }

    private async Task<(long? Size, string? Crc)> SizeAndCrcAsync(GameEntry game, CancellationToken ct)
    {
        if (game.SystemId == Catalog.ArcadeId)
        {
            // ScreenScraper knows an arcade game by its zip name (the set's name); the zip's own size and CRC say nothing about it.
            return (null, null);
        }

        if (game.IsArchived)
        {
            // The archive's header already says; the archive file itself is never read or hashed. No CRC there: none sent.
            return (game.InnerSize, game.InnerCrc);
        }

        var (done, value) = await GameArtFiles.Offload(() =>
        {
            var length = new FileInfo(game.Path).Length;
            if (length > _options.MaxCrcBytes)
            {
                return ((long?)length, (string?)null);
            }

            try
            {
                using var stream = new FileStream(game.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return ((long?)length, GameArtFiles.Crc32Hex(stream));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return ((long?)length, null);
            }
        }, _options.CrcTimeout, ct);
        return done ? value : (null, null);
    }

    // ---- saving -------------------------------------------------------------------------

    /// <summary>Beside the games first (boxart/), then the box cache. Never replaces a file that is already there.</summary>
    private async Task<string?> SaveAsync(GameEntry game, ArtSystem system, byte[] image, Batch batch, CancellationToken ct)
    {
        var ext = GameArtFiles.ImageExtension(image);
        if (ext is null)
        {
            return null;
        }

        var folder = game.Folder;
        if (!batch.BadFolders.ContainsKey(folder))
        {
            var boxart = Path.Combine(folder, "boxart");
            var (done, path) = await GameArtFiles.Offload(() => GameArtFiles.WriteNew(boxart, game.FileBase, ext, image), _options.FileTimeout, ct);
            if (done && path is not null)
            {
                batch.Dirs.TryRemove(boxart, out _);
                _log("couchbox-games: art saved beside the games");
                return path;
            }

            batch.BadFolders[folder] = true;
        }

        var (saved, boxPath) = await GameArtFiles.Offload(
            () => GameArtFiles.WriteNew(GameArtFiles.BoxDir(_paths, system.Id), GameArtFiles.SafeBase(game.FileBase), ext, image),
            _options.FileTimeout,
            ct);
        if (saved && boxPath is not null)
        {
            _log("couchbox-games: art saved on the box");
            return boxPath;
        }

        return null;
    }
}
