using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Couchbox.Launcher.Web;

/// <summary>Where the on/off choice for Web settings is kept: the data partition, so it survives a restart.</summary>
public sealed record WebSettingsPaths
{
    public string Directory { get; init; } = "/var/lib/couchbox/websettings";

    public string StateFile => Path.Combine(Directory, "state");

    /// <summary>The web accounts (usernames and salted password hashes). Never part of any report or upload.</summary>
    public string AccountsFile => Path.Combine(Directory, "accounts.json");

    public static WebSettingsPaths Default { get; } = new();
}

/// <summary>Which addresses may talk to the web settings page: this box and the home network, nothing else.</summary>
public static class PrivateAddress
{
    /// <summary>Loopback, 10/8, 172.16/12, 192.168/16, fc00::/7 and fe80::/10, also as IPv4-mapped IPv6. Null is not private.</summary>
    public static bool IsPrivate(IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return b[0] == 127
                || b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // Tailscale's fd7a:115c:a1e0::/48 sits inside fc00::/7 but is the tailnet, never "home".
            return !TailnetAddress.IsTailnet(address)
                && (IPAddress.IsLoopback(address)
                    || (b[0] & 0xFE) == 0xFC
                    || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80));
        }

        return false;
    }
}

/// <summary>Tailscale addresses: 100.64.0.0/10 and fd7a:115c:a1e0::/48 (also as IPv4-mapped IPv6). Used for the tailnet door only.</summary>
public static class TailnetAddress
{
    public static bool IsTailnet(IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var b = address.GetAddressBytes();
        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => b[0] == 100 && (b[1] & 0xC0) == 64,
            AddressFamily.InterNetworkV6 => b[0] == 0xFD && b[1] == 0x7A && b[2] == 0x11 && b[3] == 0x5C && b[4] == 0xA1 && b[5] == 0xE0,
            _ => false,
        };
    }
}

/// <summary>
/// Whether the web door is wanted on the tailnet: Tailscale is installed and the web-door flag (a root-owned file under
/// the app's folder on the data partition, so Remove deletes it) is there. Cheap: two small files.
/// </summary>
public sealed class TailnetDoorFlag
{
    private readonly Apps.AppsPaths _paths;

    public TailnetDoorFlag(Apps.AppsPaths? paths = null) => _paths = paths ?? Apps.AppsPaths.Default;

    public string FlagFile => Path.Combine(_paths.SystemDir, Apps.TailscaleHelper.AppId, "web-door");

    public bool IsWanted()
    {
        try
        {
            return File.Exists(FlagFile) && Apps.InstalledStore.IsInstalled(_paths, Apps.TailscaleHelper.AppId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>The box's home-network IPv4 address, found the way the Diagnostic helper does: the address the default route uses.</summary>
public static class LanAddress
{
    public static string? FindIpv4()
    {
        try
        {
            // A UDP "connect" only asks the kernel which address it would send from; no packet leaves.
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(new IPEndPoint(IPAddress.Parse("1.1.1.1"), 53));
            if (socket.LocalEndPoint is IPEndPoint { Address: var ip } && !IPAddress.IsLoopback(ip) && !ip.Equals(IPAddress.Any))
            {
                return ip.ToString();
            }
        }
        catch (Exception e) when (e is SocketException or InvalidOperationException or ObjectDisposedException)
        {
        }

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        return unicast.Address.ToString();
                    }
                }
            }
        }
        catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException)
        {
        }

        return null;
    }
}

/// <summary>Told when a network folder is added or removed, by the TV page or the web pages, so the other side redraws.</summary>
public sealed class FolderChangeNotifier
{
    public event Action? Changed;

    public void Notify()
    {
        foreach (var handler in (Changed?.GetInvocationList() ?? []).Cast<Action>())
        {
            try
            {
                handler();
            }
            catch (Exception)
            {
                // A broken subscriber never stops the others.
            }
        }
    }
}

/// <summary>
/// The six-digit code on the TV. Made from a secure random source, good for five minutes, works once, and
/// replaced after use, after it runs out, or after five wrong tries. Its tries are separate from the PIN's.
/// </summary>
public sealed class TvCode
{
    public const int Digits = 6;
    public const int MaxWrong = 5;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private string? _code;
    private DateTimeOffset _expires;
    private int _wrong;

    public TvCode(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <summary>Raised when too many wrong tries used a code up (not when it was used, or ran out). Called with the code's lock held.</summary>
    public event Action? Burned;

    /// <summary>The code to show now (a new one if there is none or it ran out) and how long it has left.</summary>
    public (string Code, TimeSpan Left) Current()
    {
        lock (_lock)
        {
            EnsureFresh();
            return (_code!, _expires - _time.GetUtcNow());
        }
    }

    /// <summary>True if this is the current code. A wrong try is counted; the fifth replaces the code. Nothing is used up yet.</summary>
    public bool Check(string? attempt)
    {
        lock (_lock)
        {
            EnsureFresh();
            var good = Matches(attempt);
            if (!good && ++_wrong >= MaxWrong)
            {
                Renew();
                Burned?.Invoke();
            }

            return good;
        }
    }

    /// <summary>Use the code up and make a new one.</summary>
    public void Consume()
    {
        lock (_lock)
        {
            Renew();
        }
    }

    /// <summary>Throw the code away (the page was turned off). The next ask makes a new one.</summary>
    public void Discard()
    {
        lock (_lock)
        {
            _code = null;
            _wrong = 0;
        }
    }

    private bool Matches(string? attempt)
    {
        var given = Encoding.UTF8.GetBytes(attempt ?? string.Empty);
        var expected = Encoding.UTF8.GetBytes(_code!);
        // Always compares full-length buffers so the time does not depend on how much was right.
        var padded = new byte[expected.Length];
        Array.Copy(given, padded, Math.Min(given.Length, padded.Length));
        var same = CryptographicOperations.FixedTimeEquals(padded, expected);
        return same & given.Length == expected.Length;
    }

    private void EnsureFresh()
    {
        if (_code is null || _time.GetUtcNow() >= _expires)
        {
            Renew();
        }
    }

    private void Renew()
    {
        _code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D" + Digits, System.Globalization.CultureInfo.InvariantCulture);
        _expires = _time.GetUtcNow() + Lifetime;
        _wrong = 0;
    }
}

/// <summary>What a live session is: an account's (Username), or the first-visit setup session.</summary>
public sealed record WebSessionInfo(string? Username, bool Setup);

/// <summary>
/// Who is signed in on a computer. Memory only: a restart (a new instance) signs everyone out. A session ends after
/// 30 minutes with no activity, when the page is turned off and when the PIN changes.
/// </summary>
public sealed class WebSessions
{
    public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(30);

    private sealed class Entry
    {
        public DateTimeOffset LastSeen;
        public string? Username;
        public bool Setup;
        public (string Text, bool IsError)? Flash;
    }

    private readonly TimeProvider _time;
    private readonly object _lock = new();
    // Keyed by a hash of the token, so the table never holds a usable cookie value.
    private readonly Dictionary<string, Entry> _entries = [];

    public WebSessions(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <summary>A new random 256-bit token. <paramref name="setup"/>: the first-visit session that may only create the first account.</summary>
    public string Create(string? username = null, bool setup = false)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        lock (_lock)
        {
            Sweep();
            _entries[Key(token)] = new Entry { LastSeen = _time.GetUtcNow(), Username = username, Setup = setup };
        }

        return token;
    }

    /// <summary>Who this live session is (counts as activity), or null if the token is not a live session.</summary>
    public WebSessionInfo? Get(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        lock (_lock)
        {
            Sweep();
            if (!_entries.TryGetValue(Key(token), out var entry))
            {
                return null;
            }

            entry.LastSeen = _time.GetUtcNow();
            return new WebSessionInfo(entry.Username, entry.Setup);
        }
    }

    /// <summary>End every session of this account (matched without regard to case).</summary>
    public void EndAccount(string username)
    {
        lock (_lock)
        {
            foreach (var key in _entries.Where(e => string.Equals(e.Value.Username, username, StringComparison.OrdinalIgnoreCase)).Select(e => e.Key).ToList())
            {
                _entries.Remove(key);
            }
        }
    }

    /// <summary>End every first-visit setup session.</summary>
    public void EndSetup()
    {
        lock (_lock)
        {
            foreach (var key in _entries.Where(e => e.Value.Setup).Select(e => e.Key).ToList())
            {
                _entries.Remove(key);
            }
        }
    }

    /// <summary>True if the token is a live session; counts as activity.</summary>
    public bool Touch(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        lock (_lock)
        {
            Sweep();
            if (!_entries.TryGetValue(Key(token), out var entry))
            {
                return false;
            }

            entry.LastSeen = _time.GetUtcNow();
            return true;
        }
    }

    public void End(string? token)
    {
        if (!string.IsNullOrEmpty(token))
        {
            lock (_lock)
            {
                _entries.Remove(Key(token));
            }
        }
    }

    public void EndAll()
    {
        lock (_lock)
        {
            _entries.Clear();
        }
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                Sweep();
                return _entries.Count;
            }
        }
    }

    /// <summary>A line to show once on this person's next page ("Removed Games.").</summary>
    public void SetFlash(string? token, string text, bool isError)
    {
        lock (_lock)
        {
            if (!string.IsNullOrEmpty(token) && _entries.TryGetValue(Key(token), out var entry))
            {
                entry.Flash = (text, isError);
            }
        }
    }

    public (string Text, bool IsError)? TakeFlash(string? token)
    {
        lock (_lock)
        {
            if (!string.IsNullOrEmpty(token) && _entries.TryGetValue(Key(token), out var entry))
            {
                var flash = entry.Flash;
                entry.Flash = null;
                return flash;
            }

            return null;
        }
    }

    private void Sweep()
    {
        var now = _time.GetUtcNow();
        foreach (var key in _entries.Where(e => now - e.Value.LastSeen >= IdleLimit).Select(e => e.Key).ToList())
        {
            _entries.Remove(key);
        }
    }

    private static string Key(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
