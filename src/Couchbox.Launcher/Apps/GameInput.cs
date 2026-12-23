using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Couchbox.Launcher.Apps;

/// <summary>One Linux input_event on a 64-bit system: 16 bytes of time, then type, code and value.</summary>
public readonly record struct InputEvent(ushort Type, ushort Code, int Value)
{
    public const int Size = 24;
    public const ushort KeyType = 1;
    public const int Down = 1;

    // The Guide / Xbox button, the keyboard's Home page key and F12 (the VM's Home key) leave a full-screen app. Esc and Back (the Shield remote's
    // Back) never do: they stay "back" inside the app. They are only named here so tests can say so.
    public const ushort BtnMode = 0x13c;
    public const ushort KeyHomepage = 172;
    public const ushort KeyF12 = 88;
    public const ushort KeyEsc = 1;
    public const ushort KeyBack = 158;

    private static readonly HashSet<ushort> EndKeys = [BtnMode, KeyHomepage, KeyF12];

    public static bool IsEndGameKey(ushort code) => EndKeys.Contains(code);

    /// <summary>A key going down (not up, not held) that ends the game: Guide, Home or F12. Never Esc or Back.</summary>
    public bool EndsGame => Type == KeyType && Value == Down && IsEndGameKey(Code);

    /// <summary>
    /// A key going down that asks Plex to leave: Guide, the Home page key and F12 (the VM's Home). Not Esc and not Back: they
    /// stay "back" inside Plex (and, the same way, inside every other full-screen app).
    /// </summary>
    public bool LeavesPlex => Type == KeyType && Value == Down && Code is BtnMode or KeyHomepage or KeyF12;

    /// <summary>Steam (0.6.65): the Home page key and F12 only. Guide stays Steam's own (it opens Steam's side menu), and so do Back and Esc.</summary>
    public bool LeavesSteam => Type == KeyType && Value == Down && Code is KeyHomepage or KeyF12;

    /// <summary>Whether this event is a leave key for the app being watched.</summary>
    public bool Leaves(LeaveKeys keys) => keys switch
    {
        LeaveKeys.Plex => LeavesPlex,
        LeaveKeys.Steam => LeavesSteam,
        _ => EndsGame,
    };

    /// <summary>Reads the events in a buffer. A partial event at the end is left alone and its size is not counted.</summary>
    public static List<InputEvent> Parse(ReadOnlySpan<byte> buffer, out int consumed)
    {
        var events = new List<InputEvent>();
        consumed = 0;
        while (buffer.Length - consumed >= Size)
        {
            var record = buffer.Slice(consumed, Size);
            events.Add(new InputEvent(
                BinaryPrimitives.ReadUInt16LittleEndian(record[16..]),
                BinaryPrimitives.ReadUInt16LittleEndian(record[18..]),
                BinaryPrimitives.ReadInt32LittleEndian(record[20..])));
            consumed += Size;
        }

        return events;
    }
}

/// <summary>Which keys leave the app that is running: the game's or Plex's: both are now Guide, Home and F12 (Esc and Back stay inside the app).</summary>
public enum LeaveKeys
{
    Game,
    Plex,

    /// <summary>Steam: Home and F12 (and the held leave buttons); never Guide.</summary>
    Steam,
}

/// <summary>Watches for a key, or two held buttons, that end the game.</summary>
public interface IGameInput
{
    /// <summary>Starts watching. The callback runs on another thread. Dispose to stop.</summary>
    IDisposable Watch(Action endKeyPressed, LeaveGameSetting leave);

    /// <summary>The same with the keys of one app. A watcher that does not know the Plex set watches the game keys.</summary>
    IDisposable Watch(Action endKeyPressed, LeaveGameSetting leave, LeaveKeys keys) => Watch(endKeyPressed, leave);
}

/// <summary>Listens for the two pad buttons a person holds for 2 seconds (Retro Games > Settings).</summary>
public interface IComboRecorder
{
    /// <summary>The two codes, or null when nothing was held in time (or it was cancelled).</summary>
    Task<(ushort A, ushort B)?> RecordAsync(TimeSpan timeout, CancellationToken ct);
}

/// <summary>
/// Reads /dev/input/event* with plain reads, never taking a device over (no EVIOCGRAB), so the game
/// still gets every event. Devices that appear while a game runs are picked up (a scan every 2 seconds).
/// </summary>
public sealed class EvdevGameInput : IGameInput, IComboRecorder
{
    private readonly string _dir;
    private readonly TimeSpan _rescan;

    public EvdevGameInput(string dir, TimeSpan? rescan = null)
    {
        _dir = dir;
        _rescan = rescan ?? TimeSpan.FromSeconds(2);
    }

    public IDisposable Watch(Action endKeyPressed, LeaveGameSetting leave) => Watch(endKeyPressed, leave, LeaveKeys.Game);

    public IDisposable Watch(Action endKeyPressed, LeaveGameSetting leave, LeaveKeys keys)
    {
        var watcher = new Watcher(_dir, _rescan, new GameSink(endKeyPressed, leave, keys));
        watcher.Start();
        return watcher;
    }

    public async Task<(ushort A, ushort B)?> RecordAsync(TimeSpan timeout, CancellationToken ct)
    {
        var found = new TaskCompletionSource<(ushort, ushort)?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watcher = new Watcher(_dir, _rescan, new RecordSink(pair => found.TrySetResult(pair)));
        watcher.Start();
        try
        {
            var done = await Task.WhenAny(found.Task, Task.Delay(timeout, ct));
            return done == found.Task ? await found.Task : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>What a watcher tells: devices coming and going, their events, and the passing of time.</summary>
    private interface ISink
    {
        void Opened(string path, DeviceKeys keys);

        void Closed(string path);

        void Event(string path, InputEvent e, TimeSpan now);

        void Tick(TimeSpan now);
    }

    // A game: the keys that end it at once, and two held buttons on a pad.
    private sealed class GameSink(Action onEnd, LeaveGameSetting leave, LeaveKeys keys) : ISink
    {
        private readonly ComboDetector _combo = new();

        public void Opened(string path, DeviceKeys keys)
        {
            if (LeaveCombo.Resolve(leave, keys) is { } pair)
            {
                _combo.Add(path, pair);
            }
        }

        public void Closed(string path) => _combo.Remove(path);

        public void Event(string path, InputEvent e, TimeSpan now)
        {
            if (e.Leaves(keys))
            {
                onEnd();
            }

            _combo.Feed(path, e, now);
        }

        public void Tick(TimeSpan now)
        {
            if (_combo.Check(now))
            {
                onEnd();
            }
        }
    }

    private sealed class RecordSink(Action<(ushort, ushort)?> onFound) : ISink
    {
        private readonly ComboRecorder _recorder = new();

        public void Opened(string path, DeviceKeys keys)
        {
        }

        public void Closed(string path) => _recorder.Remove(path);

        public void Event(string path, InputEvent e, TimeSpan now) => _recorder.Feed(path, e, now);

        public void Tick(TimeSpan now)
        {
            if (_recorder.Check(now) is { } pair)
            {
                onFound(pair);
            }
        }
    }

    private sealed class Watcher : IDisposable
    {
        private const int ONonblock = 0x800;
        private const int OCloexec = 0x80000;

        // EVIOCGBIT(EV_KEY, 96) and EVIOCGID: _IOC(read, 'E', nr, size).
        private const int KeyBitmapBytes = 96;
        private const nuint EviocGbitKey = (2u << 30) | (KeyBitmapBytes << 16) | (0x45 << 8) | (0x20 + 1);
        private const nuint EviocGid = (2u << 30) | (8 << 16) | (0x45 << 8) | 0x02;

        private readonly string _dir;
        private readonly TimeSpan _rescan;
        private readonly ISink _sink;
        private readonly CancellationTokenSource _stop = new();
        private readonly Dictionary<string, int> _open = [];
        private readonly Thread _thread;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

        public Watcher(string dir, TimeSpan rescan, ISink sink)
        {
            _dir = dir;
            _rescan = rescan;
            _sink = sink;
            _thread = new Thread(Loop) { IsBackground = true, Name = "game-input" };
        }

        public void Start() => _thread.Start();

        public void Dispose()
        {
            _stop.Cancel();
            if (_thread.IsAlive)
            {
                _thread.Join(TimeSpan.FromSeconds(2));
            }

            foreach (var fd in _open.Values)
            {
                close(fd);
            }

            _open.Clear();
            _stop.Dispose();
        }

        private void Loop()
        {
            var buffer = new byte[InputEvent.Size * 64];
            var nextScan = DateTime.MinValue;
            while (!_stop.IsCancellationRequested)
            {
                if (DateTime.UtcNow >= nextScan)
                {
                    Scan();
                    nextScan = DateTime.UtcNow + _rescan;
                }

                foreach (var (path, fd) in _open.ToList())
                {
                    if (!Drain(path, fd, buffer))
                    {
                        // The device went away.
                        close(fd);
                        _open.Remove(path);
                        _sink.Closed(path);
                    }
                }

                _sink.Tick(_clock.Elapsed);
                Thread.Sleep(15);
            }
        }

        private void Scan()
        {
            try
            {
                foreach (var path in Directory.EnumerateFiles(_dir, "event*"))
                {
                    if (!_open.ContainsKey(path))
                    {
                        var fd = open(path, ONonblock | OCloexec);
                        if (fd >= 0)
                        {
                            _open[path] = fd;
                            _sink.Opened(path, ReadKeys(fd));
                        }
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        // What the device can send. A device that refuses the question has no keys and never takes part in a combo.
        private static DeviceKeys ReadKeys(int fd)
        {
            var bits = new byte[KeyBitmapBytes];
            if (ioctl(fd, EviocGbitKey, bits) < 0)
            {
                bits = new byte[KeyBitmapBytes];
            }

            var id = new byte[8];
            ushort vendor = 0, product = 0;
            if (ioctl(fd, EviocGid, id) >= 0)
            {
                vendor = BinaryPrimitives.ReadUInt16LittleEndian(id.AsSpan(2));
                product = BinaryPrimitives.ReadUInt16LittleEndian(id.AsSpan(4));
            }

            return new DeviceKeys(bits, vendor, product);
        }

        // Reads everything waiting on one device. False when the device is gone.
        private bool Drain(string path, int fd, byte[] buffer)
        {
            while (true)
            {
                var n = read(fd, buffer, buffer.Length);
                if (n < 0)
                {
                    var errno = Marshal.GetLastPInvokeError();
                    return errno is 11 or 4; // EAGAIN, EINTR: nothing more right now
                }

                if (n == 0)
                {
                    return false;
                }

                foreach (var e in InputEvent.Parse(buffer.AsSpan(0, (int)n), out _))
                {
                    _sink.Event(path, e, _clock.Elapsed);
                }
            }
        }

        [DllImport("libc", SetLastError = true)]
        private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

        [DllImport("libc", SetLastError = true)]
        private static extern nint read(int fd, byte[] buffer, nint count);

        [DllImport("libc", SetLastError = true)]
        private static extern int ioctl(int fd, nuint request, byte[] data);

        [DllImport("libc")]
        private static extern int close(int fd);
    }
}
