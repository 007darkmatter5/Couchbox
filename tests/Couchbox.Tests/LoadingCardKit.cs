using Couchbox.Launcher.Apps;
using StbImageSharp;
using StbImageWriteSharp;
using Xunit;
using WriteColor = StbImageWriteSharp.ColorComponents;

namespace Couchbox.Tests;

/// <summary>
/// A clock tests move by hand. Task.Delay and timers on it fire only when the test advances it, so the Loading card's 400 ms, 300 ms,
/// 250 ms and 90 s run in milliseconds. One tick is 100 ns of its own time.
/// </summary>
public sealed class CardClock : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<ManualTimer> _timers = [];
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp()
    {
        lock (_gate)
        {
            return _ticks;
        }
    }

    public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero) + Now;

    public TimeSpan Now
    {
        get
        {
            lock (_gate)
            {
                return TimeSpan.FromTicks(_ticks);
            }
        }
    }

    /// <summary>Timers that are waiting to fire. 0 once everything that waited has stopped (nothing leaks).</summary>
    public int Pending
    {
        get
        {
            lock (_gate)
            {
                return _timers.Count(t => t.Due is not null);
            }
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        timer.Change(dueTime, period);
        lock (_gate)
        {
            _timers.Add(timer);
        }

        return timer;
    }

    /// <summary>Moves time forward, firing the timers that fall due on the way, in order.</summary>
    public void Advance(TimeSpan by)
    {
        var target = Now + by;
        while (true)
        {
            ManualTimer? next;
            lock (_gate)
            {
                next = _timers.Where(t => t.Due is not null && t.Due <= target.Ticks).MinBy(t => t.Due);
                if (next is null)
                {
                    _ticks = target.Ticks;
                    return;
                }

                _ticks = Math.Max(_ticks, next.Due!.Value);
            }

            next.Fire();
        }
    }

    /// <summary>Waits (real time) until something waits on this clock, then moves to when it fires. False if nothing waits in time.</summary>
    public async Task<bool> StepAsync(TimeSpan? limit = null, Func<bool>? giveUp = null)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < until && giveUp?.Invoke() != true)
        {
            long? due;
            lock (_gate)
            {
                due = _timers.Where(t => t.Due is not null).Select(t => t.Due).Min();
            }

            if (due is { } d)
            {
                var span = TimeSpan.FromTicks(Math.Max(0, d - _ticks));
                if (limit is { } max && Now + span > max)
                {
                    Advance(max - Now);
                    return true;
                }

                Advance(span);
                return true;
            }

            await Task.Delay(1);
        }

        return false;
    }

    /// <summary>Steps until the clock reads at least <paramref name="at"/> or the condition holds.</summary>
    public async Task RunAsync(TimeSpan at, Func<bool>? stopWhen = null)
    {
        while (Now < at && stopWhen?.Invoke() != true)
        {
            if (!await StepAsync(at, stopWhen))
            {
                return;
            }
        }
    }

    private sealed class ManualTimer(CardClock owner, TimerCallback callback, object? state) : ITimer
    {
        public long? Due { get; private set; }

        private long _period;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._gate)
            {
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : owner._ticks + dueTime.Ticks;
                _period = period == Timeout.InfiniteTimeSpan ? 0 : period.Ticks;
            }

            return true;
        }

        public void Fire()
        {
            lock (owner._gate)
            {
                Due = _period > 0 ? owner._ticks + _period : null;
            }

            callback(state);
        }

        public void Dispose()
        {
            lock (owner._gate)
            {
                Due = null;
                owner._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>Pictures for the Loading card tests.</summary>
internal static class CardKit
{
    public static byte[] Png(int w, int h, Func<int, int, (byte R, byte G, byte B)> pixel)
    {
        var rgb = new byte[w * h * 3];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var (r, g, b) = pixel(x, y);
                var i = ((y * w) + x) * 3;
                rgb[i] = r;
                rgb[i + 1] = g;
                rgb[i + 2] = b;
            }
        }

        using var ms = new MemoryStream();
        new ImageWriter().WritePng(rgb, w, h, WriteColor.RedGreenBlue, ms);
        return ms.ToArray();
    }

    public static byte[] Solid(int w, int h, byte r, byte g, byte b) => Png(w, h, (_, _) => (r, g, b));

    /// <summary>What a black game frame is: all zero.</summary>
    public static byte[] Black(int w = 384, int h = 224) => Solid(w, h, 0, 0, 0);

    /// <summary>A picture: a gradient and a bright block, like the first frame of a game.</summary>
    public static byte[] Real(int w = 384, int h = 224) => Png(w, h, (x, y) => x < w / 3 && y < h / 3 ? ((byte)200, (byte)180, (byte)60) : ((byte)(x % 40), (byte)0, (byte)10));

    public static byte[] RgbaPng(int w, int h, byte r, byte g, byte b, byte a)
    {
        var data = new byte[w * h * 4];
        for (var i = 0; i < data.Length; i += 4)
        {
            data[i] = r;
            data[i + 1] = g;
            data[i + 2] = b;
            data[i + 3] = a;
        }

        using var ms = new MemoryStream();
        new ImageWriter().WritePng(data, w, h, WriteColor.RedGreenBlueAlpha, ms);
        return ms.ToArray();
    }

    public static ImageResult Decode(byte[] png, StbImageSharp.ColorComponents c = StbImageSharp.ColorComponents.RedGreenBlue) => ImageResult.FromMemory(png, c);

    public static (byte R, byte G, byte B) At(ImageResult image, int x, int y)
    {
        var i = ((y * image.Width) + x) * 3;
        return (image.Data[i], image.Data[i + 1], image.Data[i + 2]);
    }

    public static bool Has(ImageResult image, CardRect area, Func<(byte R, byte G, byte B), bool> test)
    {
        for (var y = area.Y; y < area.Y + area.H; y++)
        {
            for (var x = area.X; x < area.X + area.W; x++)
            {
                if (test(At(image, x, y)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static void Until(Func<bool> done, int ms = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!done() && DateTime.UtcNow < until)
        {
            Thread.Sleep(2);
        }

        Assert.True(done(), "timed out");
    }
}
