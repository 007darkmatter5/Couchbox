using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// The public keys a Store feed may be signed with: /usr/lib/couchbox/store/keys/ID.pub.pem, ECDSA P-256, one per file.
/// A file only counts if its name is the key id (first 16 hex of the sha256 of the DER SubjectPublicKeyInfo).
/// </summary>
public sealed class TrustedKeys
{
    private static readonly Regex IdPattern = new("^[0-9a-f]{16}$", RegexOptions.CultureInvariant);
    private const string P256 = "1.2.840.10045.3.1.7";

    private readonly Dictionary<string, byte[]> _keys;

    private TrustedKeys(Dictionary<string, byte[]> keys) => _keys = keys;

    public static TrustedKeys None { get; } = new([]);

    public int Count => _keys.Count;

    public static string KeyId(byte[] spki) => Convert.ToHexString(SHA256.HashData(spki)).ToLowerInvariant()[..16];

    /// <summary>These keys plus the ones in <paramref name="more"/> (the shipped ones win on a clash).</summary>
    public TrustedKeys With(TrustedKeys more)
    {
        if (more.Count == 0)
        {
            return this;
        }

        var all = new Dictionary<string, byte[]>(more._keys);
        foreach (var (id, spki) in _keys)
        {
            all[id] = spki;
        }

        return new TrustedKeys(all);
    }

    public IReadOnlyCollection<string> Ids => _keys.Keys;

    public bool TryGet(string id, out byte[] spki) => _keys.TryGetValue(id, out spki!);

    public static TrustedKeys Load(string dir, Func<string, bool>? fileOk = null)
    {
        var keys = new Dictionary<string, byte[]>();
        try
        {
            if (!Directory.Exists(dir))
            {
                return None;
            }

            foreach (var file in Directory.EnumerateFiles(dir, "*.pub.pem"))
            {
                var name = Path.GetFileName(file);
                var id = name[..^".pub.pem".Length];
                if (!IdPattern.IsMatch(id) || (fileOk is not null && !fileOk(file)))
                {
                    continue;
                }

                try
                {
                    using var ecdsa = ECDsa.Create();
                    ecdsa.ImportFromPem(File.ReadAllText(file));
                    if (ecdsa.ExportParameters(false).Curve.Oid.Value != P256)
                    {
                        continue;
                    }

                    var spki = ecdsa.ExportSubjectPublicKeyInfo();
                    if (KeyId(spki) == id)
                    {
                        keys[id] = spki;
                    }
                }
                catch (Exception e) when (e is CryptographicException or ArgumentException or IOException or UnauthorizedAccessException)
                {
                    // Not a usable key: ignored.
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return None;
        }

        return new TrustedKeys(keys);
    }
}

/// <summary>What looking at a feed envelope found. <see cref="Reason"/> is a short word for the log, never a path or contents.</summary>
public sealed record FeedCheck(bool Ok, string Reason, int Serial = 0, Catalog? Catalog = null)
{
    public static FeedCheck Bad(string reason) => new(false, reason);
}

/// <summary>
/// The signed envelope couchbox-store-feed.json: {"format","keyId","catalog" (base64 of the exact catalog bytes),
/// "signature" (base64 DER ECDSA P-256 / SHA-256)}. The signed message is "couchbox-store-feed/1\n" and then the
/// decoded catalog bytes.
/// </summary>
public static class FeedEnvelope
{
    public const string Format = "couchbox-store-feed/1";
    public const int MaxBytes = 1024 * 1024;

    private sealed record Parts(string KeyId, byte[] CatalogBytes, byte[] Signature);

    public static byte[] SignedMessage(byte[] catalogBytes) =>
        [.. Encoding.ASCII.GetBytes(Format + "\n"), .. catalogBytes];

    /// <summary>Accepts the envelope only if a trusted key made a valid signature over the catalog, and the catalog is usable.</summary>
    public static FeedCheck Verify(byte[] envelope, TrustedKeys keys, bool allowHttp = false)
    {
        var parts = Open(envelope, out var why);
        if (parts is null)
        {
            return FeedCheck.Bad(why);
        }

        if (!keys.TryGet(parts.KeyId, out var spki))
        {
            return FeedCheck.Bad("unknown key");
        }

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spki, out _);
            if (!ecdsa.VerifyData(SignedMessage(parts.CatalogBytes), parts.Signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            {
                return FeedCheck.Bad("bad signature");
            }
        }
        catch (CryptographicException)
        {
            return FeedCheck.Bad("bad signature");
        }

        return ReadCatalog(parts.CatalogBytes, allowHttp);
    }

    /// <summary>Reads a catalog's bytes (no signature involved): for the list that ships in the read-only image.</summary>
    public static FeedCheck ReadPlainCatalog(byte[] bytes, bool allowHttp = false) =>
        bytes.Length == 0 || bytes.Length > MaxBytes ? FeedCheck.Bad("wrong size") : ReadCatalog(bytes, allowHttp);

    private static Parts? Open(byte[] envelope, out string why)
    {
        why = "bad file";
        if (envelope.Length == 0 || envelope.Length > MaxBytes)
        {
            why = "wrong size";
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(envelope, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (Text(root, "format") != Format)
            {
                why = "wrong format";
                return null;
            }

            var keyId = Text(root, "keyId");
            var catalog = Text(root, "catalog");
            var signature = Text(root, "signature");
            if (keyId is null || catalog is null || signature is null)
            {
                return null;
            }

            try
            {
                return new Parts(keyId, Convert.FromBase64String(catalog), Convert.FromBase64String(signature));
            }
            catch (FormatException)
            {
                why = "bad base64";
                return null;
            }
        }
        catch (JsonException)
        {
            why = "bad json";
            return null;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static FeedCheck ReadCatalog(byte[] bytes, bool allowHttp)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(bytes);
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var v) || v != Catalog.KnownVersion)
            {
                return FeedCheck.Bad("bad catalog");
            }

            if (!root.TryGetProperty("serial", out var serial) || serial.ValueKind != JsonValueKind.Number
                || !serial.TryGetInt32(out var n) || n < 1)
            {
                return FeedCheck.Bad("bad serial");
            }

            return Catalog.TryParse(text, allowHttp, out var catalog) && catalog.Serial == n
                ? new FeedCheck(true, "ok", n, catalog)
                : FeedCheck.Bad("bad catalog");
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            return FeedCheck.Bad("bad catalog");
        }
    }
}

/// <summary>
/// The optional root-owned /var/lib/couchbox/store/store.conf (KEY=VALUE like update.conf): FeedBase=http(s)://...
/// and, TEST-ONLY, TestKeysDir=/absolute/dir (extra public keys; honoured only together with FeedBase).
/// </summary>
public sealed record StoreConf(string? FeedBase, string? TestKeysDir = null)
{
    public const string DefaultBase = "https://github.com/007darkmatter5/Couchbox/releases/download";

    public static StoreConf Empty { get; } = new((string?)null);

    /// <summary>Plain http is for the test harness only: it also lets that catalog's payloads use http.</summary>
    public bool AllowHttp => FeedBase?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true;

    public string UrlFor(int serial) =>
        $"{(FeedBase ?? DefaultBase).TrimEnd('/')}/store-feed-{serial}/couchbox-store-feed.json";

    public static StoreConf Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return Empty;
            }

            string? feed = null;
            string? testKeys = null;
            foreach (var raw in File.ReadAllText(path).Split('\n'))
            {
                var line = raw.Trim();
                var eq = line.IndexOf('=');
                if (line.Length == 0 || line[0] == '#' || eq <= 0)
                {
                    continue;
                }

                var name = line[..eq].Trim();
                if (name is not ("FeedBase" or "TestKeysDir"))
                {
                    continue;
                }

                var value = line[(eq + 1)..].Trim();
                if (value.Length >= 2 && value[0] == value[^1] && value[0] is '"' or '\'')
                {
                    value = value[1..^1];
                }

                if (name == "TestKeysDir")
                {
                    if (value.Length > 1 && value[0] == '/' && !value.Contains('\0'))
                    {
                        testKeys = value;
                    }

                    continue;
                }

                if (Uri.TryCreate(value, UriKind.Absolute, out var uri)
                    && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && uri.Query.Length == 0)
                {
                    feed = value;
                }
            }

            return new StoreConf(feed, testKeys);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Empty;
        }
    }
}

/// <summary>The list in use: where it came from ("builtin" or "feed") and its serial.</summary>
public sealed record EffectiveCatalog(Catalog Catalog, int Serial, string Source)
{
    public const string FromImage = "builtin";
    public const string FromFeed = "feed";
}

/// <summary>The "Include beta apps" switch of Settings, Updates (0.6.66). Off unless the file is there.</summary>
public static class BetaSwitch
{
    public static bool IsOn(AppsPaths paths)
    {
        try
        {
            return File.Exists(paths.BetaFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Turns it on or off for good (until it is changed again). Root only in the real box: the helper calls this.</summary>
    public static void Set(AppsPaths paths, bool on)
    {
        if (on)
        {
            Directory.CreateDirectory(paths.StoreDir);
            File.WriteAllText(paths.BetaFile, "on\n");
        }
        else if (File.Exists(paths.BetaFile))
        {
            File.Delete(paths.BetaFile);
        }
    }
}

public static class StoreFeed
{
    private static int s_warned;

    public static byte[]? ReadCapped(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length is > 0 and <= FeedEnvelope.MaxBytes ? File.ReadAllBytes(path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The higher serial of the list in the image and the last accepted feed (a tie goes to the image).
    /// The last-good file is verified every time it is loaded, by every reader; if it does not verify it is ignored.
    /// </summary>
    public static EffectiveCatalog Load(AppsPaths paths, Action<string>? log = null)
    {
        var effective = LoadList(paths, log);
        return effective with { Catalog = effective.Catalog.WithBeta(BetaSwitch.IsOn(paths)) };
    }

    private static EffectiveCatalog LoadList(AppsPaths paths, Action<string>? log)
    {
        var conf = StoreConf.Load(paths.StoreConfFile);
        var allowHttp = conf.AllowHttp;
        var keys = KeysFor(paths, conf, log);

        // The list in the image is a plain catalog: it is part of the read-only image, so it is trusted without a
        // signature (only what arrives from the network has to be signed).
        var builtin = new EffectiveCatalog(Catalog.Empty, 0, EffectiveCatalog.FromImage);
        if (ReadCapped(paths.BuiltinCatalogFile) is { } image)
        {
            var check = FeedEnvelope.ReadPlainCatalog(image, allowHttp);
            if (check.Ok)
            {
                builtin = new EffectiveCatalog(check.Catalog!, check.Serial, EffectiveCatalog.FromImage);
            }
            else if (Interlocked.Exchange(ref s_warned, 1) == 0)
            {
                (log ?? Console.Error.WriteLine)($"couchbox-store: the list in the image is unusable ({check.Reason})");
            }
        }

        if (ReadCapped(paths.LastGoodFile) is { } saved)
        {
            var check = FeedEnvelope.Verify(saved, keys, allowHttp);
            if (check.Ok && check.Serial > builtin.Serial)
            {
                return new EffectiveCatalog(check.Catalog!, check.Serial, EffectiveCatalog.FromFeed);
            }
        }

        return builtin;
    }

    /// <summary>
    /// The shipped keys, plus (TEST-ONLY) the keys in store.conf's TestKeysDir. The extra dir counts only when
    /// FeedBase is overridden in the same file and the dir and each key file are root-owned and not group/other-writable;
    /// otherwise it is skipped silently (one log line says so).
    /// </summary>
    private static int _testKeysNoticed;

    /// <summary>TESTS ONLY (public so the test assembly can call it; do not use in product code): let the once-per-process "TEST-ONLY extra keys" line be logged again.</summary>
    public static void ResetTestKeysNoticeForTests() => Volatile.Write(ref _testKeysNoticed, 0);

    public static TrustedKeys KeysFor(AppsPaths paths, StoreConf conf, Action<string>? log = null)
    {
        var keys = TrustedKeys.Load(paths.KeysDir);
        if (conf.TestKeysDir is not { } dir || conf.FeedBase is null)
        {
            return keys;
        }

        var say = log ?? Console.Error.WriteLine;
        try
        {
            if (!paths.IsRootOwnedAndTight(dir))
            {
                say("couchbox-store: test keys dir ignored (not root-owned or writable by others)");
                return keys;
            }

            var extra = TrustedKeys.Load(dir, file => paths.IsRootOwnedAndTight(file));
            if (extra.Count > 0 && Interlocked.Exchange(ref _testKeysNoticed, 1) == 0)
            {
                say($"couchbox-store: TEST-ONLY extra keys in use ({extra.Count})");
            }

            return keys.With(extra);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return keys;
        }
    }

    /// <summary>Temp file, flushed, renamed: a power cut leaves the old file or the new one. The bytes are written as they are.</summary>
    public static void WriteBytes(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        }

        using (var stream = new FileStream(temp, options))
        {
            stream.Write(bytes);
            stream.Flush(true);
        }

        File.Move(temp, path, overwrite: true);
    }
}

public static class FeedResults
{
    public const string Ok = "ok";
    public const string UpToDate = "uptodate";
    public const string Offline = "offline";
    public const string Invalid = "invalid";
    public const string Older = "older";
    public const string Busy = "busy";

    /// <summary>The results that make the Store page say it could not refresh.</summary>
    public static bool IsProblem(string? result) => result is Offline or Invalid or Older;
}

/// <summary>feed/state.json: the last refresh attempt. Informational only; nothing trusts it.</summary>
public sealed record FeedState(DateTimeOffset LastAttemptAt, string LastResult, int ServedSerial)
{
    public static FeedState? Read(AppsPaths paths)
    {
        try
        {
            if (!File.Exists(paths.FeedStateFile))
            {
                return null;
            }

            var state = JsonSerializer.Deserialize<FeedState>(File.ReadAllText(paths.FeedStateFile), AppsJson.Options);
            return state is { LastResult: FeedResults.Ok or FeedResults.UpToDate or FeedResults.Offline or FeedResults.Invalid or FeedResults.Older }
                ? state
                : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Write(AppsPaths paths) =>
        Network.AtomicFile.Write(paths.FeedStateFile, JsonSerializer.Serialize(this, AppsJson.Options));
}

public sealed record FeedHttpResult(int Status, byte[] Body, bool TooLarge = false);

/// <summary>Fetches one feed file. Tests replace it, so they never touch the network.</summary>
public interface IStoreFeedHttp
{
    /// <summary>Throws on a network error or timeout. A 404 or other status is a normal result.</summary>
    Task<FeedHttpResult> GetAsync(Uri url, bool allowHttp, CancellationToken ct);
}

public sealed class RealStoreFeedHttp : IStoreFeedHttp
{
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private const int MaxRedirects = 5;

    private readonly HttpClient _http;

    public RealStoreFeedHttp(HttpMessageHandler? handler = null)
    {
        _http = handler is null
            ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = Timeout.InfiniteTimeSpan;
        _http.DefaultRequestHeaders.UserAgent.Add(new System.Net.Http.Headers.ProductInfoHeaderValue("Couchbox-Store", "1"));
    }

    /// <summary>GitHub sends the file on to objects.githubusercontent.com. Only https is followed (http only from an http test base).</summary>
    public static bool RedirectAllowed(Uri from, Uri to, bool allowHttp) =>
        to.Scheme == Uri.UriSchemeHttps || (allowHttp && from.Scheme == Uri.UriSchemeHttp && to.Scheme == Uri.UriSchemeHttp);

    public async Task<FeedHttpResult> GetAsync(Uri url, bool allowHttp, CancellationToken ct)
    {
        if (!RedirectAllowed(url, url, allowHttp))
        {
            throw new HttpRequestException("plain http is not allowed");
        }

        var current = url;
        for (var hops = 0; hops <= MaxRedirects; hops++)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(RequestTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            var status = (int)response.StatusCode;
            if (status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
            {
                var next = location.IsAbsoluteUri ? location : new Uri(current, location);
                if (!RedirectAllowed(current, next, allowHttp))
                {
                    throw new HttpRequestException("redirect not allowed");
                }

                current = next;
                continue;
            }

            if (status != 200)
            {
                return new FeedHttpResult(status, []);
            }

            if (response.Content.Headers.ContentLength > FeedEnvelope.MaxBytes)
            {
                return new FeedHttpResult(status, [], TooLarge: true);
            }

            await using var input = await response.Content.ReadAsStreamAsync(limit.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            while (true)
            {
                var read = await input.ReadAsync(chunk, limit.Token);
                if (read == 0)
                {
                    break;
                }

                buffer.Write(chunk, 0, read);
                if (buffer.Length > FeedEnvelope.MaxBytes)
                {
                    return new FeedHttpResult(status, [], TooLarge: true);
                }
            }

            return new FeedHttpResult(status, buffer.ToArray());
        }

        throw new HttpRequestException("too many redirects");
    }
}

/// <summary>
/// One refresh: from the serial in use + 1 upwards, ask for store-feed-N and take it only if it is signed by a
/// trusted key and says it is serial N. Stops at the first 404 (up to date), and after 10 steps. Any problem
/// keeps what the box has and is recorded in feed/state.json. Only ever run as root. A lock file keeps two
/// refreshes (the helper's and the updater's) from running at once.
/// </summary>
public sealed class StoreFeedRefresher(AppsPaths paths, IStoreFeedHttp http, TimeProvider? time = null, Action<string>? log = null)
{
    public const int MaxSteps = 10;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Action<string> _log = log ?? Console.Error.WriteLine;

    /// <summary>One of the <see cref="FeedResults"/>. "busy" means another refresh holds the lock, and nothing was recorded.</summary>
    public async Task<string> RefreshAsync(CancellationToken ct = default)
    {
        FileStream gate;
        try
        {
            Directory.CreateDirectory(paths.RunDir);
            gate = new FileStream(paths.FeedLockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return FeedResults.Busy;
        }

        using (gate)
        {
            var served = 0;
            string result;
            try
            {
                (result, served) = await RunAsync(ct);
            }
            catch (Exception e)
            {
                _log($"couchbox-store: refresh stopped: {e.GetType().Name}");
                result = FeedResults.Offline;
                served = StoreFeed.Load(paths, _log).Serial;
            }

            _log($"couchbox-store: refresh result={result} serial={served}");
            try
            {
                new FeedState(_time.GetUtcNow(), result, served).Write(paths);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log($"couchbox-store: could not record the result: {e.GetType().Name}");
            }

            return result;
        }
    }

    private async Task<(string Result, int Serial)> RunAsync(CancellationToken ct)
    {
        var conf = StoreConf.Load(paths.StoreConfFile);
        var keys = StoreFeed.KeysFor(paths, conf, _log);
        var serial = StoreFeed.Load(paths, _log).Serial;
        var accepted = false;
        string? result = null;
        for (var step = 0; step < MaxSteps && result is null; step++)
        {
            var wanted = serial + 1;
            FeedHttpResult reply;
            try
            {
                reply = await http.GetAsync(new Uri(conf.UrlFor(wanted)), conf.AllowHttp, ct);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or UriFormatException)
            {
                _log($"couchbox-store: step {wanted}: no answer ({e.GetType().Name})");
                result = FeedResults.Offline;
                break;
            }

            if (reply.Status == 404)
            {
                break;
            }

            if (reply.Status != 200)
            {
                _log($"couchbox-store: step {wanted}: status {reply.Status}");
                result = FeedResults.Offline;
                break;
            }

            var check = reply.TooLarge ? FeedCheck.Bad("too large") : FeedEnvelope.Verify(reply.Body, keys, conf.AllowHttp);
            if (!check.Ok)
            {
                _log($"couchbox-store: step {wanted}: refused ({check.Reason})");
                result = FeedResults.Invalid;
                break;
            }

            if (check.Serial != wanted)
            {
                _log($"couchbox-store: step {wanted}: it says serial {check.Serial}");
                result = check.Serial < wanted ? FeedResults.Older : FeedResults.Invalid;
                break;
            }

            try
            {
                StoreFeed.WriteBytes(paths.LastGoodFile, reply.Body);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log($"couchbox-store: step {wanted}: could not save ({e.GetType().Name})");
                result = FeedResults.Invalid;
                break;
            }

            _log($"couchbox-store: step {wanted}: accepted");
            serial = wanted;
            accepted = true;
        }

        return (result ?? (accepted ? FeedResults.Ok : FeedResults.UpToDate), serial);
    }
}

/// <summary>
/// Inside the root helper: starts a refresh in the background when asked, but not more than once a minute and
/// never two at once, and says which list is in use.
/// </summary>
public sealed class StoreFeedService(AppsPaths paths, IStoreFeedHttp http, TimeProvider? time = null, Action<string>? log = null)
{
    public static readonly TimeSpan Throttle = TimeSpan.FromSeconds(60);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _gate = new();
    private DateTimeOffset? _lastStart;
    private bool _running;

    /// <summary>The last background refresh. Tests await it.</summary>
    public Task Work { get; private set; } = Task.CompletedTask;

    public AppsFeedInfo Info()
    {
        var effective = StoreFeed.Load(paths, log);
        return new AppsFeedInfo(effective.Serial, effective.Source, FeedState.Read(paths)?.LastResult);
    }

    /// <summary>Starts a refresh unless one ran in the last minute or one is running. Returns at once.</summary>
    public AppsFeedInfo Request()
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (!_running && (_lastStart is null || now - _lastStart >= Throttle))
            {
                _running = true;
                _lastStart = now;
                Work = Task.Run(async () =>
                {
                    try
                    {
                        await new StoreFeedRefresher(paths, http, _time, log).RefreshAsync();
                    }
                    catch (Exception e)
                    {
                        (log ?? Console.Error.WriteLine)($"couchbox-store: refresh failed: {e.GetType().Name}");
                    }
                    finally
                    {
                        lock (_gate)
                        {
                            _running = false;
                        }
                    }
                });
            }
        }

        return Info();
    }
}

/// <summary>What the Store pages read the list from. The real one is <see cref="CatalogProvider"/>.</summary>
public interface ICatalogSource
{
    Catalog Catalog { get; }

    /// <summary>How the last refresh went (one of <see cref="FeedResults"/>), or null if none was recorded.</summary>
    string? LastRefreshResult { get; }
}

/// <summary>A fixed list, for tests and for COUCHBOX_CATALOG.</summary>
public sealed class FixedCatalogSource(Catalog catalog, string? lastResult = null) : ICatalogSource
{
    public Catalog Catalog { get; set; } = catalog;

    public string? LastRefreshResult { get; set; } = lastResult;
}

/// <summary>
/// The launcher's view of the list: the image's list and the last accepted feed, read and verified here (the
/// launcher never takes the helper's word for it). The result is kept until one of the files changes.
/// </summary>
public sealed class CatalogProvider(AppsPaths paths, Action<string>? log = null) : ICatalogSource
{
    private readonly object _gate = new();
    private string _stamp = string.Empty;
    private EffectiveCatalog _effective = new(Catalog.Empty, 0, EffectiveCatalog.FromImage);
    private string _stateStamp = string.Empty;
    private string? _lastResult;

    public Catalog Catalog => Effective.Catalog;

    public EffectiveCatalog Effective
    {
        get
        {
            var stamp = Stamp(paths.BuiltinCatalogFile) + Stamp(paths.LastGoodFile) + Stamp(paths.StoreConfFile) + Stamp(paths.KeysDir) + Stamp(paths.BetaFile);
            if (StoreConf.Load(paths.StoreConfFile).TestKeysDir is { } testDir)
            {
                stamp += Stamp(testDir);
            }

            lock (_gate)
            {
                if (stamp != _stamp)
                {
                    _effective = StoreFeed.Load(paths, log);
                    _stamp = stamp;
                }

                return _effective;
            }
        }
    }

    public string? LastRefreshResult
    {
        get
        {
            var stamp = Stamp(paths.FeedStateFile);
            lock (_gate)
            {
                if (stamp != _stateStamp)
                {
                    _lastResult = FeedState.Read(paths)?.LastResult;
                    _stateStamp = stamp;
                }

                return _lastResult;
            }
        }
    }

    private static string Stamp(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                return $"{path}:{Directory.GetLastWriteTimeUtc(path).Ticks}:{Directory.EnumerateFileSystemEntries(path).Count()};";
            }

            var info = new FileInfo(path);
            return info.Exists ? $"{path}:{info.LastWriteTimeUtc.Ticks}:{info.Length};" : $"{path}:-;";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"{path}:?;";
        }
    }
}

/// <summary>TEST-ONLY helper for store.conf TestKeysDir: the real ownership/mode check (uid 0, no group/other write).</summary>
public static class TestKeys
{
    public static bool RootOwnedAndTight(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return false;
            }

            var mode = File.GetUnixFileMode(path);
            if ((mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
            {
                return false;
            }

            return Uid(path) == 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    // .NET has no owner API: ask stat(1), which is always there on the image.
    private static int Uid(string path)
    {
        var info = new System.Diagnostics.ProcessStartInfo("stat", ["-c", "%u", "--", path])
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        using var p = System.Diagnostics.Process.Start(info);
        if (p is null)
        {
            return -1;
        }

        var text = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit(5000);
        return int.TryParse(text, out var uid) ? uid : -1;
    }
}
