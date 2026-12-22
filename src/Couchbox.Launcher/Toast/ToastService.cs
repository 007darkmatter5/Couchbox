using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Couchbox.Launcher.Toast;

public enum PauseKind
{
    None,
    Plex,
    Game,
}

/// <summary>Draws a card on the TV. Both calls return at once; the work happens on the presenter's own thread.</summary>
public interface IToastPresenter
{
    void Show(ToastCard card);

    void Hide();
}

/// <summary>Plays the soft sound. Returns at once and never throws; a busy sound device just means no sound.</summary>
public interface IToastChime
{
    void Play();
}

/// <summary>What is on the TV right now: Plex playing a video, a game running, or neither.</summary>
public interface IToastPauseSource
{
    PauseKind Current { get; }
}

/// <summary>
/// The rules between "somebody posted something" and "a card on the TV": on/off, per-source switches, repeats (10 minutes), quiet
/// hours, holding while Plex plays or a game runs (with one catch-up card afterwards), merging a burst into one summary, and a queue of
/// at most 20. Everything is in memory, nothing is saved. Time comes from a TimeProvider, so the tests drive it with a fake clock.
/// </summary>
public sealed class ToastService : IToastSink
{
    public const int QueueMax = 20;
    public const int HistoryMax = 20;
    public static readonly TimeSpan DedupeWindow = TimeSpan.FromMinutes(10);

    private readonly object _lock = new();
    private readonly IToastPresenter _presenter;
    private readonly IToastChime _chime;
    private readonly IToastPauseSource _pause;
    private readonly TimeProvider _time;
    private readonly Func<DateTimeOffset, TimeSpan> _localTime;
    private readonly LinkedList<ToastCard> _queue = new();
    private readonly Dictionary<string, DateTimeOffset> _seen = new();
    private readonly Dictionary<(ToastSource, ToastKind), Bucket> _buckets = new();
    private readonly List<ToastLogEntry> _history = new();

    private ToastSettings _settings = new();
    private ToastCard? _current;
    private DateTimeOffset _currentEnds;
    private int _held;
    private PauseKind _heldBy;
    private bool _heldMixed;
    private PauseKind _pausedWas;
    private int _overflow;

    public ToastService(IToastPresenter presenter, IToastChime chime, IToastPauseSource pause, TimeProvider? time = null, Func<DateTimeOffset, TimeSpan>? localTime = null)
    {
        _presenter = presenter;
        _chime = chime;
        _pause = pause;
        _time = time ?? TimeProvider.System;
        _localTime = localTime ?? DefaultLocalTime;
    }

    /// <summary>How long a burst has to be quiet before its summary is shown.</summary>
    public TimeSpan MergeQuiet { get; init; } = TimeSpan.FromSeconds(2.5);

    /// <summary>A burst that never goes quiet is shown anyway after this long.</summary>
    public TimeSpan MergeMax { get; init; } = TimeSpan.FromSeconds(12);

    /// <summary>How long the quick "while you were watching" card stays.</summary>
    public int CatchUpSeconds { get; init; } = 4;

    public ToastSettings Settings
    {
        get
        {
            lock (_lock)
            {
                return _settings;
            }
        }
    }

    /// <summary>The last 20 things that arrived, newest first.</summary>
    public IReadOnlyList<ToastLogEntry> History
    {
        get
        {
            lock (_lock)
            {
                return _history.ToList();
            }
        }
    }

    public int Waiting
    {
        get
        {
            lock (_lock)
            {
                return _queue.Count;
            }
        }
    }

    public bool IsShowing
    {
        get
        {
            lock (_lock)
            {
                return _current is not null;
            }
        }
    }

    private static TimeSpan DefaultLocalTime(DateTimeOffset now) =>
        TimeZoneInfo.ConvertTime(now, Apps.OvernightWindow.ResolveZone()).TimeOfDay;

    /// <summary>Takes new settings. Turning it off clears everything that was waiting.</summary>
    public void Apply(ToastSettings settings)
    {
        lock (_lock)
        {
            _settings = settings.Clamped();
            if (!_settings.Enabled)
            {
                ClearLocked();
            }
        }
    }

    public ToastResult Post(ToastRequest request)
    {
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            var result = PostLocked(request, now);
            AddHistory(request, now, result);
            PumpLocked(now);
            return result;
        }
    }

    /// <summary>Moves things along: hides an expired card, merges bursts, shows the next one, starts the catch-up card. Called every half second.</summary>
    public void Pump()
    {
        lock (_lock)
        {
            PumpLocked(_time.GetUtcNow());
        }
    }

    public static string Describe(ToastResult result) => result.Reason switch
    {
        "ok" => "Sent to the TV.",
        "merged" => "Sent to the TV (merged with others like it).",
        "paused-plex" => "Hidden because Plex is playing a video.",
        "paused-game" => "Hidden because a game is running.",
        "quiet-hours" => "Hidden because of quiet hours.",
        "source-off" => "Hidden because this kind of notification is switched off.",
        "upgrades-off" => "Hidden because upgrade notices are switched off.",
        "duplicate" => "Skipped: the same notification was shown in the last 10 minutes.",
        "off" => "Notifications are off.",
        _ => result.Reason,
    };

    private ToastResult PostLocked(ToastRequest request, DateTimeOffset now)
    {
        var s = _settings;
        if (!s.Enabled)
        {
            return new ToastResult(ToastStatus.Suppressed, "off");
        }

        if (!s.SourceOn(request.Source))
        {
            return new ToastResult(ToastStatus.Suppressed, "source-off");
        }

        if (request.Kind == ToastKind.Upgrade && !s.Upgrades)
        {
            return new ToastResult(ToastStatus.Suppressed, "upgrades-off");
        }

        if (request.Kind != ToastKind.Test)
        {
            PruneSeen(now);
            var key = request.Key is { Length: > 0 } k ? $"{request.Source}|{request.AppId}|{k}" : Fingerprint(request);
            if (_seen.ContainsKey(key))
            {
                return new ToastResult(ToastStatus.Suppressed, "duplicate");
            }

            _seen[key] = now;
        }

        if (s.InQuietHours(_localTime(now)))
        {
            return new ToastResult(ToastStatus.Suppressed, "quiet-hours");
        }

        var paused = ActivePause(s);
        if (paused != PauseKind.None)
        {
            var reason = paused == PauseKind.Plex ? "paused-plex" : "paused-game";
            if (request.Kind == ToastKind.Test)
            {
                return new ToastResult(ToastStatus.Suppressed, reason);
            }

            HoldLocked(request.Count, paused);
            return new ToastResult(ToastStatus.Held, reason);
        }

        if (request.Kind is ToastKind.NewItem or ToastKind.Upgrade)
        {
            var id = (request.Source, request.Kind);
            if (!_buckets.TryGetValue(id, out var bucket))
            {
                bucket = new Bucket(now);
                _buckets[id] = bucket;
            }

            bucket.Requests.Add(request);
            bucket.Last = now;
            return new ToastResult(ToastStatus.Shown, bucket.Requests.Count > 1 ? "merged" : "ok", _queue.Count);
        }

        var queued = EnqueueLocked(new ToastCard(request.Title, request.Message, s.Corner, request.DurationSeconds ?? s.DurationSeconds));
        return queued;
    }

    private ToastResult EnqueueLocked(ToastCard card)
    {
        _queue.AddLast(card);
        while (_queue.Count > QueueMax)
        {
            _queue.RemoveFirst();
            _overflow++;
        }

        return new ToastResult(ToastStatus.Shown, "ok", _queue.Count);
    }

    private void PumpLocked(DateTimeOffset now)
    {
        var s = _settings;
        if (!s.Enabled)
        {
            ClearLocked();
            return;
        }

        var paused = ActivePause(s);
        var quiet = s.InQuietHours(_localTime(now));

        if (_current is not null && (now >= _currentEnds || paused != PauseKind.None || quiet))
        {
            _presenter.Hide();
            if (paused != PauseKind.None && now < _currentEnds)
            {
                // The card that was on screen when playback began was not seen to its end: it counts as held.
                HoldLocked(1, paused);
            }

            _current = null;
        }

        // Bursts that have gone quiet (or run long) become one card.
        foreach (var (id, bucket) in _buckets.ToList())
        {
            if (paused != PauseKind.None)
            {
                HoldLocked(bucket.Requests.Sum(r => r.Count), paused);
                _buckets.Remove(id);
            }
            else if (quiet)
            {
                _buckets.Remove(id);
            }
            else if (now - bucket.Last >= MergeQuiet || now - bucket.First >= MergeMax)
            {
                _buckets.Remove(id);
                EnqueueLocked(Summarise(id.Item1, id.Item2, bucket.Requests, s));
            }
        }

        if (paused != PauseKind.None)
        {
            foreach (var _ in _queue)
            {
                HoldLocked(1, paused);
            }

            _queue.Clear();
            _pausedWas = paused;
            return;
        }

        if (_pausedWas != PauseKind.None)
        {
            _pausedWas = PauseKind.None;
            if (_held > 0 && !quiet)
            {
                var what = _heldMixed ? "While you were away" : _heldBy switch
                {
                    PauseKind.Plex => "While you were watching",
                    PauseKind.Game => "While you were playing",
                    _ => "While you were away",
                };
                var things = _held == 1 ? "1 new thing" : _held.ToString(CultureInfo.InvariantCulture) + " new things";
                _queue.AddFirst(new ToastCard(what, things, s.Corner, CatchUpSeconds));
            }

            _held = 0;
            _heldBy = PauseKind.None;
            _heldMixed = false;
        }

        if (quiet)
        {
            _queue.Clear();
            _overflow = 0;
            return;
        }

        if (_current is null)
        {
            if (_queue.Count == 0 && _overflow > 0)
            {
                _queue.AddLast(new ToastCard("Notifications", _overflow == 1 ? "1 more new thing" : _overflow.ToString(CultureInfo.InvariantCulture) + " more new things", s.Corner, CatchUpSeconds));
                _overflow = 0;
            }

            if (_queue.First is { } next)
            {
                _queue.RemoveFirst();
                _current = next.Value with { Corner = s.Corner };
                _currentEnds = now + TimeSpan.FromSeconds(_current.Seconds);
                _presenter.Show(_current);
                if (s.Chime)
                {
                    _chime.Play();
                }
            }
        }
    }

    private PauseKind ActivePause(ToastSettings s)
    {
        var p = _pause.Current;
        return p switch
        {
            PauseKind.Plex when s.HideWhilePlexPlaying => PauseKind.Plex,
            PauseKind.Game when s.HideWhileGame => PauseKind.Game,
            _ => PauseKind.None,
        };
    }

    private void HoldLocked(int things, PauseKind by)
    {
        _held += Math.Max(1, things);
        if (_heldBy == PauseKind.None)
        {
            _heldBy = by;
        }
        else if (_heldBy != by)
        {
            _heldMixed = true;
        }

        _pausedWas = by;
    }

    private void ClearLocked()
    {
        if (_current is not null)
        {
            _presenter.Hide();
            _current = null;
        }

        _queue.Clear();
        _buckets.Clear();
        _held = 0;
        _heldBy = PauseKind.None;
        _heldMixed = false;
        _pausedWas = PauseKind.None;
        _overflow = 0;
    }

    private void PruneSeen(DateTimeOffset now)
    {
        if (_seen.Count == 0)
        {
            return;
        }

        foreach (var key in _seen.Where(p => now - p.Value >= DedupeWindow).Select(p => p.Key).ToList())
        {
            _seen.Remove(key);
        }

        // A flood of different keys must not grow this without limit.
        while (_seen.Count > 2000)
        {
            _seen.Remove(_seen.OrderBy(p => p.Value).First().Key);
        }
    }

    private static string Fingerprint(ToastRequest r)
    {
        var text = $"{r.Source}|{r.AppId}|{r.Title.ToLowerInvariant()}|{r.Message.ToLowerInvariant()}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private void AddHistory(ToastRequest r, DateTimeOffset now, ToastResult result)
    {
        _history.Insert(0, new ToastLogEntry(now, r.Source, r.Title, r.Message, result.Status, result.Reason));
        if (_history.Count > HistoryMax)
        {
            _history.RemoveRange(HistoryMax, _history.Count - HistoryMax);
        }
    }

    /// <summary>One card for a burst: the single message as it came, or a count / short list.</summary>
    public static ToastCard Summarise(ToastSource source, ToastKind kind, IReadOnlyList<ToastRequest> requests, ToastSettings s)
    {
        var app = ArrPayloads.AppName(source);
        if (requests.Count == 1)
        {
            return new ToastCard(requests[0].Title, requests[0].Message, s.Corner, requests[0].DurationSeconds ?? s.DurationSeconds);
        }

        var total = requests.Sum(r => r.Count);
        var noun = requests[0].Noun ?? "item";
        var plural = noun + "s";
        var names = requests.Select(r => r.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!).ToList();
        string message;
        if (kind == ToastKind.Upgrade)
        {
            message = names.Count > 0 && names.Count == requests.Count && requests.Count <= 3
                ? "Upgraded: " + string.Join(", ", names)
                : $"{total.ToString(CultureInfo.InvariantCulture)} {(total == 1 ? "upgrade" : "upgrades")}";
        }
        else if (noun != "episode" && names.Count == requests.Count && requests.Count <= 3)
        {
            message = $"New {char.ToUpperInvariant(plural[0])}{plural[1..]}: {string.Join(", ", names)}";
        }
        else
        {
            message = $"{total.ToString(CultureInfo.InvariantCulture)} new {plural} added";
        }

        return new ToastCard(app, ToastText.Cap(message, ToastText.MaxMessage), s.Corner, s.DurationSeconds);
    }

    private sealed class Bucket
    {
        public Bucket(DateTimeOffset now)
        {
            First = now;
            Last = now;
        }

        public DateTimeOffset First { get; }

        public DateTimeOffset Last { get; set; }

        public List<ToastRequest> Requests { get; } = new();
    }
}
