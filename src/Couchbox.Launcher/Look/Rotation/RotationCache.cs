using System.Text.Json;

namespace Couchbox.Launcher.Look;

/// <summary>One cached picture. The file name is <see cref="Key"/> plus the extension; the picture's own name is never kept.</summary>
public sealed record CacheEntry(
    string Key,
    string Id,
    RotationSourceKind Source,
    string Theme,
    string Credit,
    long SavedAt,
    long Size,
    string Extension,
    string? ShownPing,
    bool Shown);

/// <summary>What the index file holds besides the pictures: which one is on screen, when it changed and what was shown lately.</summary>
public sealed class CacheState
{
    public string? Current { get; set; }

    public long LastChange { get; set; }

    public List<string> Recent { get; set; } = [];

    public List<CacheEntry> Items { get; set; } = [];
}

/// <summary>
/// The small stash of rotated pictures on the data partition (the rotation folder, 0700), with an index file beside the
/// pictures (0600). At most 50 pictures and 300 MB: the oldest go first and never the one on screen. A picture the
/// index doesn't know is deleted when the cache opens. Nothing here logs a name or a path.
/// </summary>
public sealed class RotationCache
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _dir;
    private readonly string _index;
    private readonly TimeProvider _time;
    private readonly int _maxPictures;
    private readonly long _maxBytes;
    private readonly object _lock = new();
    private CacheState _state = new();

    public RotationCache(string directory, TimeProvider time, int maxPictures = RotationLimits.MaxCachedPictures, long maxBytes = RotationLimits.MaxCacheBytes)
    {
        _dir = directory;
        _index = Path.Combine(directory, "index.json");
        _time = time;
        _maxPictures = maxPictures;
        _maxBytes = maxBytes;
        Load();
    }

    public IReadOnlyList<CacheEntry> Items
    {
        get
        {
            lock (_lock)
            {
                return [.. _state.Items];
            }
        }
    }

    public CacheEntry? Current
    {
        get
        {
            lock (_lock)
            {
                return _state.Items.FirstOrDefault(i => i.Key == _state.Current);
            }
        }
    }

    public DateTimeOffset LastChange
    {
        get
        {
            lock (_lock)
            {
                return DateTimeOffset.FromUnixTimeSeconds(_state.LastChange);
            }
        }
    }

    public IReadOnlySet<string> RecentIds
    {
        get
        {
            lock (_lock)
            {
                return _state.Recent.ToHashSet();
            }
        }
    }

    public string PathOf(CacheEntry entry) => Path.Combine(_dir, entry.Key + entry.Extension);

    public long TotalBytes
    {
        get
        {
            lock (_lock)
            {
                return _state.Items.Sum(i => i.Size);
            }
        }
    }

    /// <summary>Saves a processed picture and prunes. False when it could not be written.</summary>
    public bool Add(string id, RotationSourceKind source, string theme, string credit, string? ping, byte[] bytes, string extension)
    {
        lock (_lock)
        {
            var key = Guid.NewGuid().ToString("N")[..16];
            var entry = new CacheEntry(key, id, source, theme, credit, _time.GetUtcNow().ToUnixTimeSeconds(), bytes.Length, extension, ping, false);
            if (!SecretFile.Write(PathOf(entry), bytes))
            {
                return false;
            }

            _state.Items.Add(entry);
            Prune();
            Save();
            return true;
        }
    }

    /// <summary>Makes a picture the one on screen: marks it shown, remembers its id, and notes the time.</summary>
    public CacheEntry? SetCurrent(string key)
    {
        lock (_lock)
        {
            var index = _state.Items.FindIndex(i => i.Key == key);
            if (index < 0)
            {
                return null;
            }

            var entry = _state.Items[index] with { Shown = true };
            _state.Items[index] = entry;
            _state.Current = key;
            _state.LastChange = _time.GetUtcNow().ToUnixTimeSeconds();
            _state.Recent.Remove(entry.Id);
            _state.Recent.Add(entry.Id);
            while (_state.Recent.Count > RotationLimits.RememberShown)
            {
                _state.Recent.RemoveAt(0);
            }

            Save();
            return entry;
        }
    }

    /// <summary>The "picture shown" ping is sent once: forget it.</summary>
    public void ClearPing(string key)
    {
        lock (_lock)
        {
            var index = _state.Items.FindIndex(i => i.Key == key);
            if (index >= 0)
            {
                _state.Items[index] = _state.Items[index] with { ShownPing = null };
                Save();
            }
        }
    }

    /// <summary>Removes the oldest pictures until the count and the size are inside the bounds. Never the one on screen.</summary>
    private void Prune()
    {
        while (_state.Items.Count > _maxPictures || _state.Items.Sum(i => i.Size) > _maxBytes)
        {
            var oldest = _state.Items.Where(i => i.Key != _state.Current).OrderBy(i => i.SavedAt).FirstOrDefault();
            if (oldest is null)
            {
                return;
            }

            _state.Items.Remove(oldest);
            TryDelete(PathOf(oldest));
        }
    }

    private void Load()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_index))
                {
                    _state = JsonSerializer.Deserialize<CacheState>(File.ReadAllText(_index)) ?? new CacheState();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                _state = new CacheState();
            }

            // Only entries with a plausible key and a picture on disk stay; a damaged index never points outside the folder.
            _state.Items = [.. (_state.Items ?? []).Where(i => i is not null && i.Key is { Length: > 0 and <= 40 } && i.Key.All(char.IsAsciiLetterOrDigit)
                                                           && i.Extension is ".jpg" or ".png" && File.Exists(PathOf(i)))];
            _state.Recent = [.. (_state.Recent ?? []).TakeLast(RotationLimits.RememberShown)];
            if (_state.Items.All(i => i.Key != _state.Current))
            {
                _state.Current = null;
            }

            try
            {
                if (Directory.Exists(_dir))
                {
                    var known = _state.Items.Select(i => i.Key + i.Extension).ToHashSet();
                    foreach (var file in Directory.EnumerateFiles(_dir))
                    {
                        var name = Path.GetFileName(file);
                        if (name != "index.json" && !known.Contains(name))
                        {
                            TryDelete(file);
                        }
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Left as they are.
            }
        }
    }

    private void Save() => SecretFile.Write(_index, JsonSerializer.SerializeToUtf8Bytes(_state, Json));

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Nothing more to do.
        }
    }
}

/// <summary>How much room the data partition has. Unknown (null) is treated as "not enough".</summary>
public static class DiskRoom
{
    /// <summary>True when there is room to download: at least 1 GB free and at least 10% free.</summary>
    public static bool Enough((long Free, long Total)? room) =>
        room is { } r && r.Total > 0 && r.Free >= Math.Max(RotationLimits.MinFreeBytes, (long)(r.Total * RotationLimits.MinFreeFraction));

    /// <summary>Free and total bytes of the disk holding a folder (or its nearest parent that exists).</summary>
    public static (long Free, long Total)? Read(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            while (!Directory.Exists(full) && Path.GetDirectoryName(full) is { } parent)
            {
                full = parent;
            }

            var drive = DriveInfo.GetDrives()
                .Where(d => d.IsReady && full.StartsWith(d.RootDirectory.FullName, StringComparison.Ordinal))
                .OrderByDescending(d => d.RootDirectory.FullName.Length)
                .FirstOrDefault();
            return drive is null ? null : (drive.AvailableFreeSpace, drive.TotalSize);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
