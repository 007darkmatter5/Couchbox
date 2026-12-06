using System.Security.Cryptography;
using System.Text;

namespace Couchbox.Launcher.Web;

/// <summary>
/// The sign-in typed to look at a server's folders, kept for the next few clicks so the password never has to ride in a
/// page or a link. Memory only, tied to the computer sign-in that typed it, a short life, and a small table. The link
/// carries a random ticket, never the password.
/// </summary>
public sealed class WebBrowseSignIns
{
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(15);
    public const int MaxEntries = 16;

    private sealed record Entry(string Session, string Server, string User, string Password, DateTimeOffset Expires);

    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _entries = [];

    public WebBrowseSignIns(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <summary>Remember a sign-in; the ticket for it.</summary>
    public string Add(string? sessionToken, string server, string user, string password)
    {
        var ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        lock (_lock)
        {
            Sweep();
            while (_entries.Count >= MaxEntries)
            {
                _entries.Remove(_entries.OrderBy(e => e.Value.Expires).First().Key);
            }

            _entries[ticket] = new Entry(Key(sessionToken), server, user, password, _time.GetUtcNow() + Life);
        }

        return ticket;
    }

    /// <summary>The sign-in for this ticket, if it is still good, is for this server and belongs to this computer sign-in.</summary>
    public bool TryGet(string? ticket, string? sessionToken, string server, out string user, out string password)
    {
        user = password = string.Empty;
        if (string.IsNullOrEmpty(ticket))
        {
            return false;
        }

        lock (_lock)
        {
            Sweep();
            if (!_entries.TryGetValue(ticket, out var entry) || entry.Session != Key(sessionToken) || entry.Server != server)
            {
                return false;
            }

            _entries[ticket] = entry with { Expires = _time.GetUtcNow() + Life };
            user = entry.User;
            password = entry.Password;
            return true;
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

    private void Sweep()
    {
        var now = _time.GetUtcNow();
        foreach (var key in _entries.Where(e => e.Value.Expires <= now).Select(e => e.Key).ToList())
        {
            _entries.Remove(key);
        }
    }

    private static string Key(string? token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token ?? string.Empty)));
}
