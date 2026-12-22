using System.Text;

namespace Couchbox.Launcher.Toast;

/// <summary>
/// Works out from Plex HTPC's own log whether a video is playing. Lines used (all written at Plex's normal log level):
/// "[PlaybackSessionController] playback state changed to: buffering|playing|paused|stopped",
/// "Navigating to screen: VisualMediaPlaybackScreen" / "Navigation: Closing screen: VisualMediaPlaybackScreen" and the
/// "Debug info:" block Plex writes every ~15 s while a stream is loaded (its "State: playing" line). Pure text in, answer out.
/// </summary>
public sealed class PlexPlaybackState
{
    /// <summary>No line for this long: the log has gone quiet, so we do not know and do not hide anything.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(60);

    public const string StateMarker = "playback state changed to:";
    public const string PlaybackScreen = "VisualMediaPlaybackScreen";

    private string _state = "";
    private bool? _screenOpen;
    private DateTimeOffset _lastLine = DateTimeOffset.MinValue;
    private bool _inDebug;

    /// <summary>The last state word seen: buffering, playing, paused, stopped, or "" when none yet.</summary>
    public string State => _state;

    /// <summary>Forget everything (Plex was started or has ended).</summary>
    public void Reset()
    {
        _state = "";
        _screenOpen = null;
        _lastLine = DateTimeOffset.MinValue;
        _inDebug = false;
    }

    public void Feed(string line, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(line))
        {
            return;
        }

        _lastLine = now;
        var at = line.IndexOf(StateMarker, StringComparison.Ordinal);
        if (at >= 0)
        {
            var word = line[(at + StateMarker.Length)..].Trim().ToLowerInvariant();
            var end = 0;
            while (end < word.Length && char.IsLetter(word[end]))
            {
                end++;
            }

            word = word[..end];
            if (word is "buffering" or "playing" or "paused" or "stopped")
            {
                _state = word;
            }

            return;
        }

        // "Navigating to screen: X" / "Navigated to screen: X": the playback screen is open exactly while X is it. Any other screen
        // (the guide, home) means playback has been left, even though Plex keeps a small preview playing in its menus.
        var screenAt = line.IndexOf("to screen:", StringComparison.Ordinal);
        if (screenAt >= 0 && (line.Contains("Navigating", StringComparison.Ordinal) || line.Contains("Navigated", StringComparison.Ordinal)))
        {
            _screenOpen = line[(screenAt + 10)..].Trim().StartsWith(PlaybackScreen, StringComparison.Ordinal);
            return;
        }

        if (line.Contains(PlaybackScreen, StringComparison.Ordinal) && line.Contains("Closing screen", StringComparison.Ordinal))
        {
            _screenOpen = false;
            return;
        }

        if (line.Contains("Debug info:", StringComparison.Ordinal))
        {
            _inDebug = true;
            return;
        }

        if (_inDebug)
        {
            var t = line.TrimStart();
            var i = t.IndexOf("State:", StringComparison.Ordinal);
            if (i >= 0 && i <= 40)
            {
                // The heartbeat repeats the state: it keeps the log "fresh" and fills in the state when we started tailing mid-playback.
                var word = t[(i + 6)..].Trim().ToLowerInvariant();
                if (word.StartsWith("playing", StringComparison.Ordinal))
                {
                    _state = "playing";
                }
                else if (word.StartsWith("paused", StringComparison.Ordinal))
                {
                    _state = "paused";
                }

                _inDebug = false;
            }
        }
    }

    /// <summary>
    /// True when a video is playing full screen: buffering or playing, the playback screen seen open (the small preview Plex plays in
    /// its menus logs the same states, so the state alone is not enough), and the log not stale.
    /// </summary>
    public bool IsPlaying(DateTimeOffset now) =>
        _state is "buffering" or "playing"
        && _screenOpen == true
        && now - _lastLine <= StaleAfter;
}

/// <summary>
/// Follows Plex HTPC's log file for new lines. It opens the file by name on every look, so a rotated log (renamed away and a new one
/// started) is picked up at once; a file that shrank, or whose first bytes changed, is read from its start.
/// </summary>
public sealed class PlexLogTail
{
    private const int MaxChunk = 256 * 1024;

    private readonly string _path;
    private long _position = -1;
    private byte[] _fingerprint = [];
    private string _partial = "";

    public PlexLogTail(string path) => _path = path;

    /// <summary>Start reading from the end of whatever is there now (Plex was just started, old lines say nothing about it).</summary>
    public void SeekToEnd()
    {
        _partial = "";
        try
        {
            var info = new FileInfo(_path);
            if (info.Exists)
            {
                _position = info.Length;
                _fingerprint = Fingerprint();
            }
            else
            {
                _position = 0;
                _fingerprint = [];
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _position = 0;
            _fingerprint = [];
        }
    }

    /// <summary>The complete lines written since the last look. Never throws.</summary>
    public IReadOnlyList<string> ReadNew()
    {
        var lines = new List<string>();
        try
        {
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var fingerprint = FingerprintOf(stream);
            if (_position < 0)
            {
                _position = 0;
            }

            // The same file keeps its first bytes as it grows (a short one grows into a longer fingerprint, so compare the common part).
            var common = Math.Min(fingerprint.Length, _fingerprint.Length);
            var sameFile = common == 0 || fingerprint.AsSpan(0, common).SequenceEqual(_fingerprint.AsSpan(0, common));
            if (stream.Length < _position || !sameFile)
            {
                // Rotated or truncated: the new file is read from its start.
                _position = 0;
                _partial = "";
            }

            _fingerprint = fingerprint;
            var remaining = stream.Length - _position;
            if (remaining > MaxChunk)
            {
                // A huge gap (the launcher was away): only the end matters.
                _position = stream.Length - MaxChunk;
                _partial = "";
                remaining = MaxChunk;
            }

            if (remaining <= 0)
            {
                return lines;
            }

            stream.Seek(_position, SeekOrigin.Begin);
            var buffer = new byte[remaining];
            var read = stream.Read(buffer, 0, buffer.Length);
            _position += read;
            var text = _partial + Encoding.UTF8.GetString(buffer, 0, read);
            var parts = text.Split('\n');
            _partial = parts[^1];
            for (var i = 0; i < parts.Length - 1; i++)
            {
                lines.Add(parts[i].TrimEnd('\r'));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // No log yet (Plex is still starting) or it is being swapped: look again next time.
        }

        return lines;
    }

    private byte[] Fingerprint()
    {
        try
        {
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return FingerprintOf(stream);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The first bytes of the file: the same file keeps them as it grows, a new file has others.</summary>
    private static byte[] FingerprintOf(FileStream stream)
    {
        var n = (int)Math.Min(96, stream.Length);
        if (n <= 0)
        {
            return [];
        }

        var buffer = new byte[n];
        stream.Seek(0, SeekOrigin.Begin);
        var read = stream.Read(buffer, 0, n);
        return read == n ? buffer : buffer[..read];
    }
}

/// <summary>
/// The pause source the toast service uses: a game running, or Plex running with a video playing.
/// Plex's log is read only while Plex is running.
/// </summary>
public sealed class ToastPauseSource : IToastPauseSource
{
    private readonly Func<bool> _gameRunning;
    private readonly Func<bool> _plexRunning;
    private readonly PlexPlaybackState _state = new();
    private readonly PlexLogTail _tail;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private bool _plexWasRunning;

    public ToastPauseSource(Func<bool> gameRunning, Func<bool> plexRunning, string plexLogPath, TimeProvider? time = null)
    {
        _gameRunning = gameRunning;
        _plexRunning = plexRunning;
        _tail = new PlexLogTail(plexLogPath);
        _time = time ?? TimeProvider.System;
    }

    public PauseKind Current
    {
        get
        {
            if (_gameRunning())
            {
                return PauseKind.Game;
            }

            lock (_lock)
            {
                if (!_plexRunning())
                {
                    if (_plexWasRunning)
                    {
                        _plexWasRunning = false;
                        _state.Reset();
                    }

                    return PauseKind.None;
                }

                if (!_plexWasRunning)
                {
                    // Plex just started: lines from before say nothing about this run.
                    _plexWasRunning = true;
                    _state.Reset();
                    _tail.SeekToEnd();
                }

                var now = _time.GetUtcNow();
                foreach (var line in _tail.ReadNew())
                {
                    _state.Feed(line, now);
                }

                return _state.IsPlaying(now) ? PauseKind.Plex : PauseKind.None;
            }
        }
    }
}
