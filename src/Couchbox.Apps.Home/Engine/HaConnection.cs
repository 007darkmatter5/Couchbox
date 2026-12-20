using System.Text.Json;
using System.Text.Json.Nodes;

namespace Couchbox.Apps.Home;

/// <summary>The Home Assistant address and the long-lived access token. ToString never shows the token, so a log line can never carry it by accident.</summary>
public sealed record HaConnection(string Url, string Token)
{
    public override string ToString() => $"HaConnection(Url={Url}, Token=<hidden>)";

    /// <summary>The WebSocket address of the same server ("http://x:8123" gives "ws://x:8123/api/websocket").</summary>
    public Uri WebSocketUri => new((Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? "wss://" : "ws://") + Url[(Url.IndexOf("://", StringComparison.Ordinal) + 3)..] + "/api/websocket");

    public Uri Api(string path) => new(Url + path);
}

/// <summary>Checks what was typed on the web page. Plain words for the person; nothing is stored until it passes.</summary>
public static class HaInput
{
    public const int MaxTokenLength = 4096;
    public const int MaxUrlLength = 200;

    public const string UrlMessage = "Type the address of Home Assistant starting with http:// or https://, like http://192.168.1.50:8123.";
    public const string TokenMessage = "Paste the long-lived access token from Home Assistant.";
    public const string TokenBadMessage = "That token doesn't look right. It is one long line of letters and numbers with no spaces. Paste it again.";

    /// <summary>Normalises the address ("http://host:8123/" becomes "http://host:8123"). False with the sentence to show when it is not usable.</summary>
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

        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.Host.Length == 0 || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            return false;
        }

        if (uri.AbsolutePath.Trim('/').Length > 0)
        {
            message = "Type only the address and port, like http://192.168.1.50:8123, with nothing after it.";
            return false;
        }

        url = uri.GetLeftPart(UriPartial.Authority).TrimEnd('/').ToLowerInvariant();
        return true;
    }

    /// <summary>A token is one line without spaces. False with the sentence to show.</summary>
    public static bool TryToken(string? text, out string token, out string message)
    {
        token = "";
        message = TokenMessage;
        var raw = (text ?? "").Trim();
        if (raw.Length == 0)
        {
            return false;
        }

        if (raw.Length > MaxTokenLength || raw.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            message = TokenBadMessage;
            return false;
        }

        token = raw;
        return true;
    }
}

/// <summary>What Home keeps about the doorbell pop-up.</summary>
public sealed record DoorbellSettings(bool Enabled, string? Camera, IReadOnlyList<string> Triggers)
{
    public static DoorbellSettings None { get; } = new(true, null, []);

    public bool Ready => Enabled && Camera is { Length: > 0 } && Triggers.Count > 0;
}

/// <summary>What the person chose in Home's own settings: rooms and devices to hide, and the doorbell.</summary>
public sealed record HomeSettings(IReadOnlySet<string> HiddenAreas, IReadOnlySet<string> HiddenEntities, DoorbellSettings Doorbell)
{
    public const string OtherArea = "_other";

    public static HomeSettings Empty { get; } = new(new HashSet<string>(), new HashSet<string>(), DoorbellSettings.None);
}

/// <summary>
/// Home's saved files, in APPS/home/keep: <c>connection.json</c> (the address and the token) and <c>settings.json</c> (hidden rooms and devices, the doorbell).
/// The folder belongs to the launcher user alone (mode 700, files 600). Store Remove leaves "keep" alone and asks whether to forget it.
/// The token is read here and handed to the connection; it is never shown, logged or copied anywhere else.
/// </summary>
public sealed class HomeFiles
{
    public const string ConnectionFile = "connection.json";
    public const string SettingsFile = "settings.json";

    private readonly object _gate = new();

    public HomeFiles(string appDir) => Dir = Path.Combine(appDir, "keep");

    public string Dir { get; }

    public event Action? ConnectionChanged;

    public event Action? SettingsChanged;

    public HaConnection? LoadConnection()
    {
        lock (_gate)
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, ConnectionFile))) is JsonObject o
                    && HaInput.TryUrl(o["url"]?.GetValue<string>(), out var url, out _)
                    && HaInput.TryToken(o["token"]?.GetValue<string>(), out var token, out _))
                {
                    return new HaConnection(url, token);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
            {
            }

            return null;
        }
    }

    public bool HasConnection => LoadConnection() is not null;

    public bool SaveConnection(HaConnection connection)
    {
        var ok = WriteSecret(ConnectionFile, new JsonObject { ["url"] = connection.Url, ["token"] = connection.Token }.ToJsonString());
        if (ok)
        {
            ConnectionChanged?.Invoke();
        }

        return ok;
    }

    /// <summary>Forgets the address and the token (the saved choices of rooms and doorbell stay).</summary>
    public bool ForgetConnection()
    {
        lock (_gate)
        {
            try
            {
                var file = Path.Combine(Dir, ConnectionFile);
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        ConnectionChanged?.Invoke();
        return true;
    }

    /// <summary>Forgets everything Home keeps (the Store's "Remove and forget connection"). Never throws.</summary>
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

        ConnectionChanged?.Invoke();
        SettingsChanged?.Invoke();
    }

    public HomeSettings LoadSettings()
    {
        lock (_gate)
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, SettingsFile))) is not JsonObject o)
                {
                    return HomeSettings.Empty;
                }

                static HashSet<string> Set(JsonNode? n) => n is JsonArray a ? a.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length is > 0 and <= 200).Take(2000).ToHashSet() : [];
                var d = o["doorbell"] as JsonObject;
                var doorbell = d is null
                    ? DoorbellSettings.None
                    : new DoorbellSettings(d["enabled"]?.GetValue<bool>() ?? true, d["camera"]?.GetValue<string>() is { Length: > 0 } c ? c : null, Set(d["triggers"]).Take(8).ToList());
                return new HomeSettings(Set(o["hiddenAreas"]), Set(o["hiddenEntities"]), doorbell);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
            {
                return HomeSettings.Empty;
            }
        }
    }

    public bool SaveSettings(HomeSettings settings)
    {
        var o = new JsonObject
        {
            ["hiddenAreas"] = new JsonArray(settings.HiddenAreas.Order().Select(x => (JsonNode)x).ToArray()),
            ["hiddenEntities"] = new JsonArray(settings.HiddenEntities.Order().Select(x => (JsonNode)x).ToArray()),
            ["doorbell"] = new JsonObject
            {
                ["enabled"] = settings.Doorbell.Enabled,
                ["camera"] = settings.Doorbell.Camera,
                ["triggers"] = new JsonArray(settings.Doorbell.Triggers.Select(x => (JsonNode)x).ToArray()),
            },
        };
        var ok = WriteSecret(SettingsFile, o.ToJsonString());
        if (ok)
        {
            SettingsChanged?.Invoke();
        }

        return ok;
    }

    // Through a temp file and a rename (a power cut never leaves half a file); the folder is 700 and the file 600, owner only.
    private bool WriteSecret(string name, string text)
    {
        lock (_gate)
        {
            var file = Path.Combine(Dir, name);
            var temp = file + ".tmp";
            try
            {
                Directory.CreateDirectory(Dir);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(Dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    using var stream = new FileStream(temp, new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
                    using var writer = new StreamWriter(stream);
                    writer.Write(text);
                }
                else
                {
                    File.WriteAllText(temp, text);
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
}
