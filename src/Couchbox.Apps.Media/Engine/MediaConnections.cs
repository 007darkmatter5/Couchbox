using System.Text.Json.Nodes;

namespace Couchbox.Apps.Media;

/// <summary>
/// One saved connection: the address (with an optional sub-path like /radarr) and either an API key or, for qBittorrent, a user name and password.
/// ToString never shows a secret, so a log line can never carry one by accident.
/// </summary>
public sealed record MediaConnection(MediaService Service, string Url, string? Key, string? User = null, string? Password = null)
{
    public override string ToString() => $"MediaConnection({Service}, Url={Url}, secret=<hidden>)";

    public Uri Api(string pathAndQuery) => new(Url + pathAndQuery);

    /// <summary>The path part of the address ("" or "/radarr"), used to allow exactly one write path for Seerr.</summary>
    public string BasePath => new Uri(Url).AbsolutePath.TrimEnd('/');
}

/// <summary>Checks what was typed on the web page. Plain words for the person; nothing is stored until it passes.</summary>
public static class MediaInput
{
    public const int MaxUrlLength = 200;
    public const int MaxSecretLength = 256;

    public const string UrlMessage = "Type the address starting with http:// or https://, like http://192.168.1.50:7878.";
    public const string UrlQueryMessage = "Type only the address (and a folder like /radarr if you use one), with nothing after it.";
    public const string KeyMessage = "Paste the API key. It is one line of letters and numbers with no spaces.";
    public const string UserMessage = "Type the user name.";
    public const string PasswordMessage = "Type the password.";
    public const string ImageBaseMessage = "The poster address must start with http:// or https://, or be left empty.";

    /// <summary>Normalises the address ("http://host:7878/" gives "http://host:7878"; host is lower-cased, a sub-path is kept).</summary>
    public static bool TryUrl(string? text, out string url, out string message)
    {
        url = "";
        message = UrlMessage;
        var raw = (text ?? "").Trim();
        if (raw.Length is 0 or > MaxUrlLength || raw.Any(char.IsControl) || raw.Contains(' '))
        {
            return false;
        }

        if (!raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.Host.Length == 0)
        {
            return false;
        }

        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            message = UrlQueryMessage;
            return false;
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        url = uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant() + path;
        return true;
    }

    /// <summary>A key or password is one line. Keys have no spaces at all; passwords may.</summary>
    public static bool TrySecret(string? text, bool allowSpaces, out string secret, out string message, string empty = KeyMessage)
    {
        secret = "";
        message = empty;
        var raw = text ?? "";
        if (!allowSpaces)
        {
            raw = raw.Trim();
        }

        if (raw.Length == 0)
        {
            return false;
        }

        if (raw.Length > MaxSecretLength || raw.Any(char.IsControl) || (!allowSpaces && raw.Any(char.IsWhiteSpace)))
        {
            message = allowSpaces ? "That is too long or has characters that can't be used." : "That key doesn't look right. It is one long line of letters and numbers with no spaces. Paste it again.";
            return false;
        }

        secret = raw;
        return true;
    }

    /// <summary>The qBittorrent user name. Empty is fine (qBittorrent can let the local network in without a login).</summary>
    public static bool TryUser(string? text, out string user, out string message)
    {
        user = (text ?? "").Trim();
        message = UserMessage;
        return user.Length <= 128 && !user.Any(char.IsControl);
    }

    /// <summary>The qBittorrent password. Empty is fine; anything typed must be one line of a sane length.</summary>
    public static bool TryOptionalPassword(string? text, out string password, out string message)
    {
        password = text ?? "";
        message = "That is too long or has characters that can't be used.";
        return password.Length == 0 || TrySecret(password, true, out password, out message, PasswordMessage);
    }

    /// <summary>An optional poster address for Seerr (empty is fine). Uses the same checks as an address.</summary>
    public static bool TryImageBase(string? text, out string? value, out string message)
    {
        message = ImageBaseMessage;
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (!TryUrl(text, out var url, out _))
        {
            return false;
        }

        value = url;
        return true;
    }
}

/// <summary>
/// Media's saved files, in APPS/media/keep: <c>connections.json</c> (addresses, keys, logins, Seerr options). The folder belongs to the launcher user alone
/// (mode 700, files 600). Store Remove leaves "keep" alone and asks whether to forget it. A key or password is read here and handed to a client;
/// it is never shown, logged or copied anywhere else.
/// </summary>
public sealed class MediaFiles
{
    public const string ConnectionsFile = "connections.json";

    private readonly object _gate = new();

    public MediaFiles(string appDir) => Dir = Path.Combine(appDir, "keep");

    public string Dir { get; }

    /// <summary>Raised after a connection or the Seerr options were saved or forgotten.</summary>
    public event Action? Changed;

    public MediaConnection? Load(MediaService service)
    {
        lock (_gate)
        {
            return Read() is { } root && root[MediaServices.Id(service)] is JsonObject o ? Parse(service, o) : null;
        }
    }

    public bool Has(MediaService service) => Load(service) is not null;

    public IReadOnlyList<MediaService> Configured() => MediaServices.All.Where(Has).ToList();

    public SeerrOptions LoadSeerrOptions()
    {
        lock (_gate)
        {
            if (Read()?[MediaServices.Id(MediaService.Seerr)] is not JsonObject o)
            {
                return SeerrOptions.Default;
            }

            var image = o["imageBase"]?.GetValue<string>();
            MediaInput.TryImageBase(image, out var imageBase, out _);
            return new SeerrOptions(string.Equals(o["tvSeasons"]?.GetValue<string>(), "ask", StringComparison.Ordinal), o["allowRequests"] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : true, imageBase);
        }
    }

    public bool Save(MediaConnection connection, SeerrOptions? seerr = null)
    {
        lock (_gate)
        {
            var root = Read() ?? [];
            var o = new JsonObject { ["url"] = connection.Url };
            if (connection.Service == MediaService.Qbittorrent)
            {
                o["username"] = connection.User ?? "";
                o["password"] = connection.Password ?? "";
                if (!string.IsNullOrEmpty(connection.Key))
                {
                    // qBittorrent 5.2+ API key; a user name and password are never saved beside it.
                    o["key"] = connection.Key;
                }
            }
            else
            {
                o["key"] = connection.Key;
            }

            if (connection.Service == MediaService.Seerr)
            {
                var options = seerr ?? LoadSeerrOptions();
                o["tvSeasons"] = options.AskWhichSeasons ? "ask" : "all";
                o["allowRequests"] = options.AllowRequests;
                if (options.ImageBase is { Length: > 0 })
                {
                    o["imageBase"] = options.ImageBase;
                }
            }

            root[MediaServices.Id(connection.Service)] = o;
            if (!Write(root))
            {
                return false;
            }
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>Changes only the Seerr options (the card's choices) when Seerr is saved.</summary>
    public bool SaveSeerrOptions(SeerrOptions options)
    {
        var current = Load(MediaService.Seerr);
        return current is not null && Save(current, options);
    }

    public bool Forget(MediaService service)
    {
        lock (_gate)
        {
            var root = Read();
            if (root is null || !root.ContainsKey(MediaServices.Id(service)))
            {
                return true;
            }

            root.Remove(MediaServices.Id(service));
            if (!Write(root))
            {
                return false;
            }
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>Forgets everything Media keeps (the Store's "Remove and forget connections"). Never throws.</summary>
    public void ForgetAll()
    {
        lock (_gate)
        {
            try
            {
                if (Directory.Exists(Dir))
                {
                    Directory.Delete(Dir, recursive: true);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        Changed?.Invoke();
    }

    private JsonObject? Read()
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, ConnectionsFile))) as JsonObject;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static MediaConnection? Parse(MediaService service, JsonObject o)
    {
        try
        {
            if (!MediaInput.TryUrl(o["url"]?.GetValue<string>(), out var url, out _))
            {
                return null;
            }

            if (service == MediaService.Qbittorrent)
            {
                // An API key (qBittorrent 5.2+) stands alone. A Media 1.1 file has no "key" and loads as before.
                if (o["key"] is not null)
                {
                    return MediaInput.TrySecret(o["key"]?.GetValue<string>(), false, out var apiKey, out _) ? new MediaConnection(service, url, apiKey, "", "") : null;
                }

                // Both entries must be there (empty is fine: qBittorrent without a login); a file with neither is damaged.
                return o["username"] is not null && o["password"] is not null
                    && MediaInput.TryUser(o["username"]?.GetValue<string>(), out var user, out _)
                    && MediaInput.TryOptionalPassword(o["password"]?.GetValue<string>(), out var pass, out _)
                    ? new MediaConnection(service, url, null, user, pass)
                    : null;
            }

            return MediaInput.TrySecret(o["key"]?.GetValue<string>(), false, out var key, out _) ? new MediaConnection(service, url, key) : null;
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    // Through a temp file and a rename (a power cut never leaves half a file); the folder is 700 and the file 600, owner only.
    private bool Write(JsonObject root)
    {
        var file = Path.Combine(Dir, ConnectionsFile);
        var temp = file + ".tmp";
        try
        {
            Directory.CreateDirectory(Dir);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(Dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                using var stream = new FileStream(temp, new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
                using var writer = new StreamWriter(stream);
                writer.Write(root.ToJsonString());
            }
            else
            {
                File.WriteAllText(temp, root.ToJsonString());
            }

            File.Move(temp, file, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            return false;
        }
    }
}
