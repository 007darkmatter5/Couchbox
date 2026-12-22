using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Couchbox.Launcher.Toast;

/// <summary>The access token: 160 random bits as 32 letters and digits, kept in a file only the launcher can read.</summary>
public sealed class ToastTokenStore
{
    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz234567";

    private readonly ToastPaths _paths;
    private readonly object _lock = new();
    private string? _cached;

    public ToastTokenStore(ToastPaths paths) => _paths = paths;

    /// <summary>True when a token file exists (it is made the first time notifications are turned on).</summary>
    public bool Exists
    {
        get
        {
            lock (_lock)
            {
                return ReadLocked() is not null;
            }
        }
    }

    /// <summary>The token, made (and saved) when there is none yet. Null only when the disk refuses.</summary>
    public string? GetOrCreate()
    {
        lock (_lock)
        {
            return ReadLocked() ?? WriteLocked(New());
        }
    }

    /// <summary>A new token; the old one stops working at once.</summary>
    public string? Regenerate()
    {
        lock (_lock)
        {
            return WriteLocked(New());
        }
    }

    /// <summary>The token if one exists. Never creates one.</summary>
    public string? Peek()
    {
        lock (_lock)
        {
            return ReadLocked();
        }
    }

    public bool Matches(string? candidate)
    {
        if (string.IsNullOrEmpty(candidate) || candidate.Length > 256)
        {
            return false;
        }

        string? token;
        lock (_lock)
        {
            token = ReadLocked();
        }

        if (token is null)
        {
            return false;
        }

        // Same time whatever the candidate: compare the hashes, not the text.
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(candidate)),
            SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    public static string New()
    {
        var bytes = RandomNumberGenerator.GetBytes(20);
        var sb = new StringBuilder(32);
        var buffer = 0;
        var bits = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        return sb.ToString();
    }

    private string? ReadLocked()
    {
        if (_cached is not null)
        {
            return _cached;
        }

        try
        {
            if (!File.Exists(_paths.TokenFile))
            {
                return null;
            }

            var text = File.ReadAllText(_paths.TokenFile).Trim();
            if (text.Length is < 20 or > 64 || !text.All(c => char.IsAsciiLetterOrDigit(c)))
            {
                return null;
            }

            return _cached = text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private string? WriteLocked(string token)
    {
        try
        {
            Directory.CreateDirectory(_paths.Directory);
            var temp = Path.Combine(_paths.Directory, $".token.{Environment.ProcessId}.tmp");
            using (var stream = new FileStream(temp, new FileStreamOptions
            {
                Mode = FileMode.Create,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            }))
            {
                var bytes = Encoding.ASCII.GetBytes(token + "\n");
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }

            File.Move(temp, _paths.TokenFile, overwrite: true);
            return _cached = token;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Finds the token in a request: Authorization: Bearer, X-Couchbox-Token, the password of HTTP Basic, or ?token=.</summary>
public static class ToastAuth
{
    public const string HeaderName = "X-Couchbox-Token";

    /// <summary>Every token the request offers, in this order. The first one that matches wins; none is ever logged.</summary>
    public static IEnumerable<string> Candidates(IHeaderDictionary headers, IQueryCollection query)
    {
        var auth = headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            yield return auth[7..].Trim();
        }

        var custom = headers[HeaderName].ToString().Trim();
        if (custom.Length > 0)
        {
            yield return custom;
        }

        if (auth.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            string? pass = null;
            try
            {
                var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(auth[6..].Trim()));
                var colon = decoded.IndexOf(':');
                pass = colon >= 0 ? decoded[(colon + 1)..] : decoded;
            }
            catch (FormatException)
            {
                // Not valid Basic: no candidate from it.
            }

            if (!string.IsNullOrEmpty(pass))
            {
                yield return pass;
            }
        }

        var q = query["token"].ToString().Trim();
        if (q.Length > 0)
        {
            yield return q;
        }
    }

    public static bool IsAuthorized(ToastTokenStore tokens, IHeaderDictionary headers, IQueryCollection query)
    {
        var ok = false;
        foreach (var candidate in Candidates(headers, query))
        {
            // Check every candidate (no early exit): the time does not say which one was right.
            ok |= tokens.Matches(candidate);
        }

        return ok;
    }
}

/// <summary>Counts things per address over a sliding minute (requests, or wrong tokens).</summary>
public sealed class ToastRateLimiter
{
    private readonly object _lock = new();
    private readonly Dictionary<string, Queue<DateTimeOffset>> _hits = new();
    private readonly int _limit;
    private readonly TimeSpan _window;
    private readonly TimeProvider _time;

    public ToastRateLimiter(int limit, TimeSpan? window = null, TimeProvider? time = null)
    {
        _limit = limit;
        _window = window ?? TimeSpan.FromMinutes(1);
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Counts one more and says whether it is still within the limit.</summary>
    public bool Allow(string who)
    {
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            if (!_hits.TryGetValue(who, out var q))
            {
                if (_hits.Count > 512)
                {
                    foreach (var key in _hits.Where(p => p.Value.Count == 0 || now - p.Value.Peek() >= _window).Select(p => p.Key).ToList())
                    {
                        _hits.Remove(key);
                    }
                }

                q = new Queue<DateTimeOffset>();
                _hits[who] = q;
            }

            while (q.Count > 0 && now - q.Peek() >= _window)
            {
                q.Dequeue();
            }

            if (q.Count >= _limit)
            {
                return false;
            }

            q.Enqueue(now);
            return true;
        }
    }

    /// <summary>Counts one without refusing (used for failures, checked by <see cref="IsOver"/>).</summary>
    public void Note(string who) => Allow(who);

    public bool IsOver(string who)
    {
        lock (_lock)
        {
            if (!_hits.TryGetValue(who, out var q))
            {
                return false;
            }

            var now = _time.GetUtcNow();
            while (q.Count > 0 && now - q.Peek() >= _window)
            {
                q.Dequeue();
            }

            return q.Count >= _limit;
        }
    }

    public int RetryAfterSeconds => (int)Math.Ceiling(_window.TotalSeconds);
}
