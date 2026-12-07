using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Apps;

/// <summary>The words of our own small Tailscale model. Strings, so they travel over the helper's socket as they are.</summary>
public static class TailscaleStates
{
    public const string NotInstalled = "not-installed";
    public const string Starting = "starting";
    public const string Off = "off";
    public const string NotSignedIn = "not-signed-in";
    public const string Waiting = "waiting";
    public const string SignedIn = "signed-in";
    public const string NeedsSignInAgain = "sign-in-again";
    public const string CantReach = "cant-reach";
    public const string Error = "error";
}

/// <summary>
/// What the TV shows about Tailscale. Built by the root helper from <c>tailscale status --json</c> and never passes on
/// anything else. AuthUrl and Qr are only ever set when they passed <see cref="TailscaleSignIn"/>.
/// </summary>
public sealed record TailscaleStatus(
    string State,
    string? Login = null,
    string? Device = null,
    string? DnsName = null,
    string? Ip4 = null,
    string? Ip6 = null,
    string? AuthUrl = null,
    string? Qr = null,
    bool WebDoor = false)
{
    public static TailscaleStatus NotInstalled { get; } = new(TailscaleStates.NotInstalled);

    public bool IsSignedInKind => State is TailscaleStates.SignedIn or TailscaleStates.Off or TailscaleStates.CantReach;
}

/// <summary>The exact command lines. Everything here is fixed text, except the box name (letters, digits and hyphens only).</summary>
public static class TailscaleFlags
{
    /// <summary>Same settings for every <c>tailscale up</c>: never an exit node, routes, Tailscale SSH, DNS changes or firewall rules of its own.</summary>
    private static string[] Settings(string hostname) =>
    [
        "--hostname=" + hostname,
        "--accept-dns=false",
        "--accept-routes=false",
        "--advertise-exit-node=false",
        "--advertise-routes=",
        "--exit-node=",
        "--ssh=false",
        "--netfilter-mode=off",
        "--shields-up=false",
    ];

    /// <summary>Starts a sign-in. Prints the login address and a QR code as JSON, then waits until it is done.</summary>
    public static string[] SignIn(string socket, string hostname) =>
        ["--socket=" + socket, "up", "--json", "--qr", "--reset", .. Settings(hostname)];

    /// <summary>Turns it on again when already signed in. Nothing to sign in to, so no prompt and no JSON.</summary>
    public static string[] On(string socket, string hostname) => ["--socket=" + socket, "up", .. Settings(hostname)];

    public static string[] OnWithReset(string socket, string hostname) => ["--socket=" + socket, "up", "--reset", .. Settings(hostname)];

    public static string[] Down(string socket) => ["--socket=" + socket, "down"];

    public static string[] Logout(string socket) => ["--socket=" + socket, "logout"];

    public static string[] Status(string socket) => ["--socket=" + socket, "status", "--json"];

    /// <summary>
    /// 1.106.4 has no --auto-update flag on "up" (it is on "set"), so it is switched off here, after each "up".
    /// "tailscale update" is never run by anything in Couchbox.
    /// </summary>
    public static string[] NoAutoUpdate(string socket) => ["--socket=" + socket, "set", "--auto-update=false", "--update-check=false"];

    /// <summary>The box name for the tailnet: letters, digits and hyphens only, "couchbox" when nothing is left.</summary>
    public static string Hostname(string? name)
    {
        var text = new string((name ?? string.Empty).ToLowerInvariant().Where(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-').ToArray()).Trim('-');
        if (text.Length > 63)
        {
            text = text[..63].Trim('-');
        }

        return text.Length == 0 ? "couchbox" : text;
    }
}

/// <summary>What <c>tailscale up --json --qr</c> printed. Only an address and an image that look right are used.</summary>
public static class TailscaleSignIn
{
    public const int MaxQrBytes = 200 * 1024;
    public const string QrPrefix = "data:image/png;base64,";

    private static readonly Regex AuthUrl = new(@"\Ahttps://login\.tailscale\.com/a/[A-Za-z0-9]+\z", RegexOptions.CultureInvariant);
    private static readonly Regex Base64 = new(@"\A[A-Za-z0-9+/]+={0,2}\z", RegexOptions.CultureInvariant);

    public static bool ValidAuthUrl(string? url) => url is { Length: <= 200 } && AuthUrl.IsMatch(url);

    public static bool ValidQr(string? qr) =>
        qr is not null && qr.Length < MaxQrBytes && qr.StartsWith(QrPrefix, StringComparison.Ordinal)
        && qr.Length > QrPrefix.Length && Base64.IsMatch(qr[QrPrefix.Length..]);

    public sealed record Output(string? AuthUrl, string? Qr, string? Backend);

    /// <summary>The newest values in the output file. It can hold several JSON objects, and half of one while it is being written.</summary>
    public static Output Parse(string? text)
    {
        string? url = null;
        string? qr = null;
        string? backend = null;
        foreach (var block in TopLevelObjects(text ?? string.Empty))
        {
            try
            {
                using var doc = JsonDocument.Parse(block);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (Str(doc.RootElement, "AuthURL") is { Length: > 0 } u && ValidAuthUrl(u))
                {
                    url = u;
                }

                if (Str(doc.RootElement, "QR") is { Length: > 0 } q && ValidQr(q))
                {
                    qr = q;
                }

                if (Str(doc.RootElement, "BackendState") is { Length: > 0 } b)
                {
                    backend = b;
                }
            }
            catch (JsonException)
            {
            }
        }

        return new Output(url, qr, backend);
    }

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Splits text into its complete top-level {...} blocks, ignoring braces inside strings. A cut-off last block is dropped.</summary>
    internal static IEnumerable<string> TopLevelObjects(string text)
    {
        var depth = 0;
        var start = -1;
        var inString = false;
        var escaped = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (c == '\\')
                {
                    escaped = true;
                }
                else if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            switch (c)
            {
                case '"' when depth > 0:
                    inString = true;
                    break;
                case '{':
                    if (depth++ == 0)
                    {
                        start = i;
                    }

                    break;
                case '}' when depth > 0:
                    if (--depth == 0)
                    {
                        yield return text[start..(i + 1)];
                    }

                    break;
            }
        }
    }
}

/// <summary>What <c>tailscale status --json</c> said, as far as we use it. Unknown fields are ignored; anything odd leaves a field empty.</summary>
public sealed record TailscaleReading(
    string Backend,
    string? AuthUrl,
    string? Login,
    string? Device,
    string? DnsName,
    string? Ip4,
    string? Ip6,
    bool HasSelf,
    bool? Online,
    bool KeyExpired,
    bool HadKey,
    bool HealthProblem);

public static class TailscaleParser
{
    private static readonly Regex Dns = new(@"\A[A-Za-z0-9]([A-Za-z0-9.-]{0,251}[A-Za-z0-9])?\z", RegexOptions.CultureInvariant);
    private static readonly Regex ProblemWords = new(
        "coordination server|control (plane|server)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Null when the text is not a status at all.</summary>
    public static TailscaleReading? Read(string? json, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 4 * 1024 * 1024)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Str(root, "BackendState") is not { Length: > 0 } backend)
            {
                return null;
            }

            var authUrl = Str(root, "AuthURL");
            string? login = null, device = null, dns = null, ip4 = null, ip6 = null;
            var hasSelf = false;
            bool? online = null;
            var expired = false;
            var hadKey = false;
            if (root.TryGetProperty("Self", out var self) && self.ValueKind == JsonValueKind.Object)
            {
                hasSelf = true;
                device = Clean(Str(self, "HostName"), 63);
                dns = Dns.IsMatch((Str(self, "DNSName") ?? string.Empty).TrimEnd('.')) ? Str(self, "DNSName")!.TrimEnd('.') : null;
                online = self.TryGetProperty("Online", out var o) && o.ValueKind is JsonValueKind.True or JsonValueKind.False ? o.GetBoolean() : null;
                expired = self.TryGetProperty("Expired", out var e) && e.ValueKind == JsonValueKind.True;
                if (self.TryGetProperty("KeyExpiry", out var ke) && ke.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(ke.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var expiry)
                    && expiry.Year > 2000 && expiry <= now)
                {
                    expired = true;
                }

                var ips = Ips(self);
                hadKey = ips.Count > 0 || expired;
                (ip4, ip6) = Pick(ips);
                if (self.TryGetProperty("UserID", out var uid) && uid.ValueKind == JsonValueKind.Number)
                {
                    login = LoginFor(root, uid.GetRawText());
                }
            }

            if (ip4 is null && ip6 is null)
            {
                (ip4, ip6) = Pick(Ips(root));
            }

            var health = false;
            if (root.TryGetProperty("Health", out var h) && h.ValueKind == JsonValueKind.Array)
            {
                health = h.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && ProblemWords.IsMatch(x.GetString() ?? string.Empty));
            }

            return new TailscaleReading(backend, authUrl, login, device, dns, ip4, ip6, hasSelf, online, expired, hadKey, health);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? Clean(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var cleaned = new string(text.Where(c => c is >= ' ' and <= '~').ToArray()).Trim();
        return cleaned.Length == 0 ? null : cleaned.Length > max ? cleaned[..max] : cleaned;
    }

    private static string? LoginFor(JsonElement root, string userId)
    {
        if (root.TryGetProperty("User", out var users) && users.ValueKind == JsonValueKind.Object
            && users.TryGetProperty(userId, out var user) && user.ValueKind == JsonValueKind.Object)
        {
            return Clean(Str(user, "LoginName"), 100);
        }

        return null;
    }

    private static List<IPAddress> Ips(JsonElement element)
    {
        var list = new List<IPAddress>();
        if (element.TryGetProperty("TailscaleIPs", out var ips) && ips.ValueKind == JsonValueKind.Array)
        {
            foreach (var ip in ips.EnumerateArray())
            {
                if (ip.ValueKind == JsonValueKind.String && IPAddress.TryParse(ip.GetString(), out var parsed))
                {
                    list.Add(parsed);
                }
            }
        }

        return list;
    }

    // The first 100.x address (any IPv4 if there is none), and the first IPv6.
    private static (string? Ip4, string? Ip6) Pick(List<IPAddress> ips)
    {
        var four = ips.Where(i => i.AddressFamily == AddressFamily.InterNetwork).ToList();
        var chosen = four.FirstOrDefault(i => { var b = i.GetAddressBytes(); return b[0] == 100 && (b[1] & 0xC0) == 64; }) ?? four.FirstOrDefault();
        var six = ips.FirstOrDefault(i => i.AddressFamily == AddressFamily.InterNetworkV6);
        return (chosen?.ToString(), six?.ToString());
    }

    /// <summary>
    /// Our own small model. <paramref name="signInRunning"/>: the sign-in unit is running.
    /// <paramref name="unreachableFor"/>: how long Tailscale has been up but unable to reach its servers.
    /// </summary>
    public static TailscaleStatus Map(TailscaleReading? reading, bool signInRunning, TimeSpan unreachableFor, TimeSpan unreachableGrace)
    {
        if (reading is null)
        {
            return new TailscaleStatus(TailscaleStates.Error);
        }

        TailscaleStatus Make(string state) => new(state, reading.Login, reading.Device, reading.DnsName, reading.Ip4, reading.Ip6);

        switch (reading.Backend)
        {
            case "Running":
                if (reading.KeyExpired)
                {
                    return Make(TailscaleStates.NeedsSignInAgain);
                }

                return unreachableFor >= unreachableGrace && (reading.Online == false || reading.HealthProblem)
                    ? Make(TailscaleStates.CantReach)
                    : Make(TailscaleStates.SignedIn);
            case "NeedsLogin":
                if (signInRunning)
                {
                    return new TailscaleStatus(TailscaleStates.Waiting);
                }

                return reading.HadKey || reading.KeyExpired
                    ? Make(TailscaleStates.NeedsSignInAgain)
                    : new TailscaleStatus(TailscaleStates.NotSignedIn);
            case "Stopped":
                return Make(TailscaleStates.Off);
            default:
                // NoState, Starting, NeedsMachineAuth and anything newer: not ready yet.
                return Make(TailscaleStates.Starting);
        }
    }

    /// <summary>True when a Running reading means "up but cannot reach the servers" (for the helper's grace timer).</summary>
    public static bool Unreachable(TailscaleReading? reading) =>
        reading is { Backend: "Running" } && (reading.Online == false || reading.HealthProblem);
}
