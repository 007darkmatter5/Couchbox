namespace Couchbox.Launcher.Look;

/// <summary>What <see cref="LookStore"/> asks of rotation: the picture to show now (null while rotation is off) and its credit.</summary>
public interface IRotationLook
{
    LookPicture? CurrentPicture { get; }

    string? Credit { get; }
}

/// <summary>
/// The brain of rotating backgrounds, with no timer of its own: <see cref="TickAsync"/> is called about once a minute by
/// <see cref="RotationService"/> (and by tests with a fake clock). While rotation is off a tick does nothing at all: no
/// file reads beyond the settings, no network. When on, a tick (1) changes the picture if the chosen time has passed,
/// from the pictures already cached, and (2) fetches one more picture for the cache while fewer than five wait unseen
/// and there is room on the disk. So a change never waits on the internet, and with the internet down it keeps changing
/// among the cached pictures. Nothing here logs a name, a path, a key or an address.
/// </summary>
public sealed class RotationEngine : IRotationLook
{
    private readonly RotationSettingsStore _settings;
    private readonly RotationCache _cache;
    private readonly IReadOnlyList<IRotationSource> _sources;
    private readonly TimeProvider _time;
    private readonly Func<(long Free, long Total)?> _room;
    private readonly Func<byte[], LookProcessed> _process;
    private readonly Random _rng;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _unusable = [];
    private bool _changedThisRun;
    private int _changes;

    public RotationEngine(
        RotationSettingsStore settings,
        RotationCache cache,
        IReadOnlyList<IRotationSource> sources,
        TimeProvider time,
        Func<(long Free, long Total)?> room,
        Random? rng = null,
        Func<byte[], LookProcessed>? process = null)
    {
        _settings = settings;
        _cache = cache;
        _sources = sources;
        _time = time;
        _room = room;
        _rng = rng ?? new Random();
        _process = process ?? BackgroundImage.Process;
    }

    /// <summary>Raised when the picture on screen changes, so Home can notice.</summary>
    public event Action? Changed;

    public LookPicture? CurrentPicture
    {
        get
        {
            if (!_settings.Current.Enabled || _cache.Current is not { } entry)
            {
                return null;
            }

            var file = _cache.PathOf(entry);
            return File.Exists(file)
                ? new LookPicture(file, entry.Extension == ".png" ? "image/png" : "image/jpeg", entry.Key + "-" + _cache.LastChange.ToUnixTimeSeconds().ToString("x") + "-" + Volatile.Read(ref _changes).ToString("x"))
                : null;
        }
    }

    public string? Credit => CurrentPicture is null ? null : _cache.Current?.Credit;

    /// <summary>The line the settings show: what is on screen, or that Couchbox is waiting. Null while rotation is off.</summary>
    public string? StatusLine => !_settings.Current.Enabled ? null : Credit is { Length: > 0 } credit ? "Showing: " + credit : CurrentPicture is not null ? "Showing a picture." : RotationText.Waiting;

    /// <summary>The pictures waiting in the cache that have not been shown yet.</summary>
    public int WaitingCount => _cache.Items.Count(i => !i.Shown && i.Key != _cache.Current?.Key);

    /// <summary>
    /// One look. Returns how long to wait before the next one: a few seconds while the stash is filling, else a minute.
    /// </summary>
    public async Task<TimeSpan> TickAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var s = _settings.Current;
            if (!s.Enabled)
            {
                return RotationLimits.Tick;
            }

            var pings = new List<(IRotationSource Source, string Url)>();
            if (IsDue(s))
            {
                Rotate(s, pings);
            }

            var filling = false;
            if (WaitingCount < RotationLimits.PrefetchAhead && DiskRoom.Enough(_room()))
            {
                var added = await FetchOneAsync(s, ct);
                filling = added && WaitingCount < RotationLimits.PrefetchAhead;
                if (added && _cache.Current is null)
                {
                    // The first picture of a fresh start is shown as soon as it is ready.
                    Rotate(s, pings);
                }
            }

            foreach (var (source, url) in pings)
            {
                try
                {
                    await source.NotifyShownAsync(url, ct);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // Errors from the "shown" ping are ignored.
                }
            }

            return filling || _cache.Current is null ? RotationLimits.FillingTick : RotationLimits.Tick;
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool IsDue(RotationSettings s)
    {
        if (_cache.Current is null)
        {
            return true;
        }

        if (s.Frequency == RotationFrequency.EachStart)
        {
            return !_changedThisRun;
        }

        var interval = RotationText.Interval(s.Frequency)!.Value;
        var since = _time.GetUtcNow() - _cache.LastChange;
        // A clock that jumped backwards must not freeze the picture for good.
        return since >= interval || since < -TimeSpan.FromDays(1);
    }

    // Changes the picture to a cached one: a random one not shown lately, preferring the sources switched on now.
    private void Rotate(RotationSettings s, List<(IRotationSource, string)> pings)
    {
        var current = _cache.Current?.Key;
        var recent = _cache.RecentIds;
        var others = _cache.Items.Where(i => i.Key != current && File.Exists(_cache.PathOf(i))).ToList();
        var wanted = others.Where(i => s.IsOn(i.Source)).ToList();
        var pool = wanted.Count > 0 ? wanted : others;
        var fresh = pool.Where(i => !recent.Contains(i.Id)).ToList();
        var choices = fresh.Count > 0 ? fresh : pool;
        if (choices.Count == 0)
        {
            return;
        }

        var picked = choices[_rng.Next(choices.Count)];
        if (_cache.SetCurrent(picked.Key) is not { } entry)
        {
            return;
        }

        _changedThisRun = true;
        Interlocked.Increment(ref _changes);
        if (entry.ShownPing is { } ping && _sources.FirstOrDefault(x => x.Kind == entry.Source) is { } source)
        {
            // The picture is on screen now, so (and only now) Unsplash is told. Sent once.
            pings.Add((source, ping));
            _cache.ClearPing(entry.Key);
        }

        Changed?.Invoke();
    }

    // Fetches one new picture from one source: a random source that can give one, then a random theme, then a random
    // picture not shown lately. A source that gives nothing is skipped for this look.
    private async Task<bool> FetchOneAsync(RotationSettings s, CancellationToken ct)
    {
        var avoid = _cache.RecentIds.Concat(_cache.Items.Select(i => i.Id)).Concat(_unusable).ToHashSet();
        foreach (var source in _sources.Where(x => x.CanGive(s)).OrderBy(_ => _rng.Next()))
        {
            var themes = source.ThemesFor(s);
            if (themes.Count == 0)
            {
                continue;
            }

            try
            {
                var found = await source.FindAsync(new RotationRequest(themes[_rng.Next(themes.Count)], avoid, _rng), ct);
                if (found.Count == 0)
                {
                    continue;
                }

                var pick = found[_rng.Next(found.Count)];
                var bytes = await source.FetchAsync(pick, ct);
                if (bytes is null)
                {
                    continue;
                }

                var processed = await ProcessAsync(bytes, ct);
                if (processed is not { Ok: true })
                {
                    // Not a usable picture: never tried again in this run.
                    _unusable.Add(pick.Id);
                    continue;
                }

                if (_cache.Add(pick.Id, pick.Source, pick.Theme, pick.Credit, pick.ShownPingUrl, processed.Bytes!, processed.Extension!))
                {
                    return true;
                }
            }
            catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
            {
                // One bad answer never stops the rest.
                Console.Error.WriteLine("couchbox-look: a rotating picture could not be fetched");
            }
        }

        return false;
    }

    // Decoding is slow and big: a pool thread, with a limit. A late result is dropped.
    private async Task<LookProcessed?> ProcessAsync(byte[] bytes, CancellationToken ct)
    {
        var work = Task.Run(() => _process(bytes), ct);
        var done = await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(60), ct));
        return done == work ? await work : null;
    }
}
