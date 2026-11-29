using System.Runtime.InteropServices;
using Couchbox.Input;
using Xunit;

namespace Couchbox.Tests;

public class VirtualGamepadTests
{
    [Fact]
    public async Task Virtual_gamepad_reaches_the_evdev_reader()
    {
        var proof = Environment.GetEnvironmentVariable("COUCHBOX_UINPUT_PROOF");
        if (!File.Exists("/dev/uinput"))
        {
            return;
        }

        UinputPad pad;
        try
        {
            pad = UinputPad.Open();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        using (pad)
        {
            var root = RepoRoot();
            var source = (EvdevNavSource)InputSourceFactory.Create("gamepad", Path.Combine(root, "config/input"));
            var actions = new List<NavAction>();
            source.Emitted += (action, _) => actions.Add(action);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var running = source.StartAsync(cts.Token);
            await Task.Delay(TimeSpan.FromSeconds(3));
            pad.Tap(0x130);
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline && !actions.Contains(NavAction.Select))
            {
                await Task.Delay(50);
            }

            pad.Tap(0x223);
            deadline = DateTime.UtcNow.AddSeconds(2);
            while (DateTime.UtcNow < deadline && !actions.Contains(NavAction.Right))
            {
                await Task.Delay(50);
            }

            cts.Cancel();
            try
            {
                await running;
            }
            catch (OperationCanceledException)
            {
            }

            Assert.Contains(NavAction.Select, actions);
            Assert.Contains(NavAction.Right, actions);
            if (!string.IsNullOrEmpty(proof))
            {
                File.WriteAllText(proof, "ok\n");
            }
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VERSION")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not find the repository root.");
    }

    private sealed class UinputPad : IDisposable
    {
        private const uint UiSetEvbit = 0x40045564;
        private const uint UiSetKeybit = 0x40045565;
        private const uint UiSetAbsbit = 0x40045566;
        private const uint UiDevSetup = 0x405c5503;
        private const uint UiAbsSetup = 0x401c5504;
        private const uint UiDevCreate = 0x5501;
        private const uint UiDevDestroy = 0x5502;
        private const int EvKey = 1;
        private const int EvAbs = 3;
        private readonly int _fd;

        private UinputPad(int fd) => _fd = fd;

        public static UinputPad Open()
        {
            var fd = open("/dev/uinput", 2, 0);
            if (fd < 0)
            {
                throw new IOException("open /dev/uinput failed");
            }

            try
            {
                Check(ioctl(fd, UiSetEvbit, EvKey));
                Check(ioctl(fd, UiSetEvbit, EvAbs));
                Check(ioctl(fd, UiSetKeybit, 0x130));
                Check(ioctl(fd, UiSetKeybit, 0x131));
                Check(ioctl(fd, UiSetKeybit, 0x13c));
                Check(ioctl(fd, UiSetKeybit, 0x13b));
                Check(ioctl(fd, UiSetKeybit, 0x220));
                Check(ioctl(fd, UiSetKeybit, 0x221));
                Check(ioctl(fd, UiSetKeybit, 0x222));
                Check(ioctl(fd, UiSetKeybit, 0x223));
                Check(ioctl(fd, UiSetAbsbit, 0));
                Check(ioctl(fd, UiSetAbsbit, 1));
                var setup = new UinputSetup
                {
                    Name = "Xbox Wireless Controller",
                    Id = new InputId { BusType = 0x03, Vendor = 0x045e, Product = 0x028e },
                };
                Check(ioctl(fd, UiDevSetup, ref setup));
                var absX = Abs(0);
                var absY = Abs(1);
                Check(ioctl(fd, UiAbsSetup, ref absX));
                Check(ioctl(fd, UiAbsSetup, ref absY));
                Check(ioctl(fd, UiDevCreate, 0));
                return new UinputPad(fd);
            }
            catch
            {
                close(fd);
                throw;
            }
        }

        public void Tap(ushort code)
        {
            Write(EvKey, code, 1);
            Write(0, 0, 0);
            Write(EvKey, code, 0);
            Write(0, 0, 0);
        }

        public void Dispose()
        {
            ioctl(_fd, UiDevDestroy, 0);
            close(_fd);
        }

        private void Write(ushort type, ushort code, int value)
        {
            var ev = new InputEvent { Type = type, Code = code, Value = value };
            var wrote = write(_fd, ref ev, Marshal.SizeOf<InputEvent>());
            if (wrote != Marshal.SizeOf<InputEvent>())
            {
                throw new IOException("uinput write failed");
            }
        }

        private static UinputAbsSetup Abs(ushort code) => new()
        {
            Code = code,
            Minimum = -32768,
            Maximum = 32767,
        };

        private static void Check(int rc)
        {
            if (rc < 0)
            {
                throw new IOException($"uinput ioctl failed ({Marshal.GetLastWin32Error()})");
            }
        }

        [DllImport("libc", SetLastError = true)]
        private static extern int open(string path, int flags, int mode);

        [DllImport("libc", SetLastError = true)]
        private static extern int close(int fd);

        [DllImport("libc", SetLastError = true)]
        private static extern int ioctl(int fd, uint request, int value);

        [DllImport("libc", SetLastError = true)]
        private static extern int ioctl(int fd, uint request, ref UinputSetup setup);

        [DllImport("libc", SetLastError = true)]
        private static extern int ioctl(int fd, uint request, ref UinputAbsSetup setup);

        [DllImport("libc", SetLastError = true)]
        private static extern int write(int fd, ref InputEvent ev, int size);

        [StructLayout(LayoutKind.Sequential)]
        private struct InputId
        {
            public ushort BusType;
            public ushort Vendor;
            public ushort Product;
            public ushort Version;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct UinputSetup
        {
            public InputId Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string Name;
            public uint Effects;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct UinputAbsSetup
        {
            public ushort Code;
            public ushort Pad;
            public int Value;
            public int Minimum;
            public int Maximum;
            public int Fuzz;
            public int Flat;
            public int Resolution;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct InputEvent
        {
            public long Sec;
            public long Usec;
            public ushort Type;
            public ushort Code;
            public int Value;
        }
    }
}
