using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Couchbox.Launcher.Apps;

/// <summary>One Linux input_event on a 64-bit system: 16 bytes of time, then type, code and value.</summary>
public readonly record struct InputEvent(ushort Type, ushort Code, int Value)
{
    public const int Size = 24;
    public const ushort KeyType = 1;
    public const int Down = 1;

    // The Guide / Xbox button, the keyboard's Home page key, F12 (the VM's Home key), Esc and Back.
    public const ushort BtnMode = 0x13c;
    public const ushort KeyHomepage = 172;
    public const ushort KeyF12 = 88;
    public const ushort KeyEsc = 1;
    public const ushort KeyBack = 158;

    private static readonly HashSet<ushort> EndKeys = [BtnMode, KeyHomepage, KeyF12, KeyEsc, KeyBack];

    public static bool IsEndGameKey(ushort code) => EndKeys.Contains(code);

    /// <summary>A key going down (not up, not held) that ends the game.</summary>
    public bool EndsGame => Type == KeyType && Value == Down && IsEndGameKey(Code);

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

/// <summary>Watches for a key that ends the game.</summary>
public interface IGameInput
{
    /// <summary>Starts watching. The callback runs on another thread. Dispose to stop.</summary>
    IDisposable Watch(Action endKeyPressed);
}

/// <summary>
/// Reads /dev/input/event* with plain reads, never taking a device over (no EVIOCGRAB), so the game
/// still gets every event. Devices that appear while a game runs are picked up (a scan every 2 seconds).
/// </summary>
public sealed class EvdevGameInput : IGameInput
{
    private readonly string _dir;
    private readonly TimeSpan _rescan;

    public EvdevGameInput(string dir, TimeSpan? rescan = null)
    {
        _dir = dir;
        _rescan = rescan ?? TimeSpan.FromSeconds(2);
    }

    public IDisposable Watch(Action endKeyPressed)
    {
        var watcher = new Watcher(_dir, _rescan, endKeyPressed);
        watcher.Start();
        return watcher;
    }

    private sealed class Watcher : IDisposable
    {
        private const int ONonblock = 0x800;
        private const int OCloexec = 0x80000;

        private readonly string _dir;
        private readonly TimeSpan _rescan;
        private readonly Action _onEnd;
        private readonly CancellationTokenSource _stop = new();
        private readonly Dictionary<string, int> _open = [];
        private readonly Thread _thread;

        public Watcher(string dir, TimeSpan rescan, Action onEnd)
        {
            _dir = dir;
            _rescan = rescan;
            _onEnd = onEnd;
            _thread = new Thread(Loop) { IsBackground = true, Name = "game-input" };
        }

        public void Start() => _thread.Start();

        public void Dispose()
        {
            _stop.Cancel();
            _thread.Join(TimeSpan.FromSeconds(2));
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
                    if (!Drain(fd, buffer))
                    {
                        // The device went away.
                        close(fd);
                        _open.Remove(path);
                    }
                }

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
                        }
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        // Reads everything waiting on one device. False when the device is gone.
        private bool Drain(int fd, byte[] buffer)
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
                    if (e.EndsGame)
                    {
                        _onEnd();
                    }
                }
            }
        }

        [DllImport("libc", SetLastError = true)]
        private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

        [DllImport("libc", SetLastError = true)]
        private static extern nint read(int fd, byte[] buffer, nint count);

        [DllImport("libc")]
        private static extern int close(int fd);
    }
}
