using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Toast;

/// <summary>
/// Puts a notification over everything, on cage's XWayland: a 32-bit transparent override-redirect window with an empty input region
/// (clicks go through) and the window type NOTIFICATION set before it is mapped (without it cage gives the window the keyboard). It never
/// selects input events and never calls XSetInputFocus, so Plex, a game and the launcher keep the keyboard and the controller.
/// The connection to the X server is made when the first card is shown and closed after a while without one; while Notifications are
/// off nothing here ever runs. All X calls happen on one worker thread, so Show and Hide return at once.
/// </summary>
public sealed class XToastPresenter : IToastPresenter, IDisposable
{
    private const string X11 = "libX11.so.6";
    private const string Xext = "libXext.so.6";
    private static readonly TimeSpan IdleClose = TimeSpan.FromSeconds(20);

    private static readonly XErrorHandler Quiet = (_, _) => 0;

    private readonly Action<string> _log;
    private readonly Func<string> _display;
    private readonly BlockingCollection<ToastCard?> _commands = new(new ConcurrentQueue<ToastCard?>());
    private readonly Thread _worker;
    private IntPtr _dpy;
    private ulong _window;
    private ulong _colormap;
    private int _failures;

    public XToastPresenter(Action<string>? log = null, Func<string>? display = null)
    {
        _log = log ?? (_ => { });
        _display = display ?? DefaultDisplay;
        _worker = new Thread(Run) { IsBackground = true, Name = "couchbox-toast-x" };
        _worker.Start();
    }

    public void Show(ToastCard card) => _commands.Add(card);

    public void Hide() => _commands.Add(null);

    public void Dispose()
    {
        _commands.CompleteAdding();
        _worker.Join(TimeSpan.FromSeconds(2));
    }

    private static string DefaultDisplay()
    {
        try
        {
            var names = Directory.Exists("/tmp/.X11-unix")
                ? Directory.EnumerateFileSystemEntries("/tmp/.X11-unix").Select(Path.GetFileName).OfType<string>().ToList()
                : [];
            return Apps.PlexApp.PickDisplay(names);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ":0";
        }
    }

    private void Run()
    {
        try
        {
            while (true)
            {
                if (!_commands.TryTake(out var command, _dpy == IntPtr.Zero ? Timeout.Infinite : (int)IdleClose.TotalMilliseconds))
                {
                    // Idle: let go of the X server.
                    if (_window == 0)
                    {
                        Disconnect();
                    }

                    continue;
                }

                // Only the newest command matters when several piled up.
                while (_commands.TryTake(out var newer))
                {
                    command = newer;
                }

                try
                {
                    if (command is null)
                    {
                        DestroyWindow();
                    }
                    else
                    {
                        Display(command);
                    }
                }
                catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
                {
                    LogOnce($"couchbox-toast: the X libraries are not there ({e.GetType().Name})");
                }
                catch (Exception e)
                {
                    LogOnce($"couchbox-toast: could not draw ({e.GetType().Name})");
                    DestroyWindow();
                    Disconnect();
                }
            }
        }
        catch (InvalidOperationException)
        {
            // Completed: shutting down.
        }
        finally
        {
            try
            {
                DestroyWindow();
                Disconnect();
            }
            catch (Exception)
            {
                // Closing anyway.
            }
        }
    }

    private void LogOnce(string text)
    {
        if (_failures++ < 3)
        {
            _log(text);
        }
    }

    private void Display(ToastCard card)
    {
        DestroyWindow();
        if (_dpy == IntPtr.Zero)
        {
            _ = XSetErrorHandler(Quiet);
            _dpy = XOpenDisplay(_display());
            if (_dpy == IntPtr.Zero)
            {
                LogOnce("couchbox-toast: could not reach the display");
                return;
            }
        }

        var root = XDefaultRootWindow(_dpy);
        var surface = ToastCardRenderer.Render(card, XDisplayWidth(_dpy, 0), XDisplayHeight(_dpy, 0));
        if (surface is null)
        {
            return;
        }

        var vi = new XVisualInfo();
        if (XMatchVisualInfo(_dpy, 0, 32, 4, ref vi) == 0)
        {
            LogOnce("couchbox-toast: no 32-bit visual");
            return;
        }

        _colormap = XCreateColormap(_dpy, root, vi.Visual, 0);
        var attrs = new XSetWindowAttributes { OverrideRedirect = 1, Colormap = _colormap };
        // CWBackPixel | CWBorderPixel | CWOverrideRedirect | CWColormap. No CWEventMask: the window asks for no events at all.
        const ulong mask = (1UL << 1) | (1UL << 3) | (1UL << 9) | (1UL << 13);
        _window = XCreateWindow(_dpy, root, 0, 0, (uint)surface.Width, (uint)surface.Height, 0, 32, 1, vi.Visual, mask, ref attrs);

        // The type must be there before the window is mapped.
        var type = XInternAtom(_dpy, "_NET_WM_WINDOW_TYPE", 0);
        var notification = XInternAtom(_dpy, "_NET_WM_WINDOW_TYPE_NOTIFICATION", 0);
        var value = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            Marshal.WriteIntPtr(value, (IntPtr)(long)notification);
            _ = XChangeProperty(_dpy, _window, type, 4, 32, 0, value, 1);
        }
        finally
        {
            Marshal.FreeHGlobal(value);
        }

        // An empty input region: every click and key goes to whatever is underneath.
        XShapeCombineRectangles(_dpy, _window, 2, 0, 0, IntPtr.Zero, 0, 0, 0);

        var size = surface.Bgra.Length;
        var data = Marshal.AllocHGlobal(size);
        Marshal.Copy(surface.Bgra, 0, data, size);
        var image = XCreateImage(_dpy, vi.Visual, 32, 2, 0, data, (uint)surface.Width, (uint)surface.Height, 32, 0);
        if (image == IntPtr.Zero)
        {
            Marshal.FreeHGlobal(data);
            DestroyWindow();
            return;
        }

        var gc = XCreateGC(_dpy, _window, 0, IntPtr.Zero);
        _ = XMapRaised(_dpy, _window);
        _ = XPutImage(_dpy, _window, gc, image, 0, 0, 0, 0, (uint)surface.Width, (uint)surface.Height);
        _ = XFreeGC(_dpy, gc);
        _ = XDestroyImage(image);
        _ = XSync(_dpy, 0);
    }

    private void DestroyWindow()
    {
        if (_dpy == IntPtr.Zero)
        {
            _window = 0;
            return;
        }

        if (_window != 0)
        {
            _ = XUnmapWindow(_dpy, _window);
            _ = XDestroyWindow(_dpy, _window);
            _window = 0;
        }

        if (_colormap != 0)
        {
            _ = XFreeColormap(_dpy, _colormap);
            _colormap = 0;
        }

        _ = XSync(_dpy, 0);
    }

    private void Disconnect()
    {
        if (_dpy != IntPtr.Zero)
        {
            _ = XCloseDisplay(_dpy);
            _dpy = IntPtr.Zero;
        }
    }

    private delegate int XErrorHandler(IntPtr display, IntPtr errorEvent);

    [StructLayout(LayoutKind.Sequential)]
    private struct XVisualInfo
    {
        public IntPtr Visual;
        public ulong VisualId;
        public int Screen;
        public int Depth;
        public int Class;
        public ulong RedMask;
        public ulong GreenMask;
        public ulong BlueMask;
        public int ColormapSize;
        public int BitsPerRgb;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XSetWindowAttributes
    {
        public ulong BackgroundPixmap;
        public ulong BackgroundPixel;
        public ulong BorderPixmap;
        public ulong BorderPixel;
        public int BitGravity;
        public int WinGravity;
        public int BackingStore;
        public ulong BackingPlanes;
        public ulong BackingPixel;
        public int SaveUnder;
        public long EventMask;
        public long DoNotPropagateMask;
        public int OverrideRedirect;
        public ulong Colormap;
        public ulong Cursor;
    }

    [DllImport(X11)]
    private static extern IntPtr XOpenDisplay([MarshalAs(UnmanagedType.LPUTF8Str)] string? name);

    [DllImport(X11)]
    private static extern int XCloseDisplay(IntPtr display);

    [DllImport(X11)]
    private static extern int XSetErrorHandler(XErrorHandler handler);

    [DllImport(X11)]
    private static extern ulong XDefaultRootWindow(IntPtr display);

    [DllImport(X11)]
    private static extern int XDisplayWidth(IntPtr display, int screen);

    [DllImport(X11)]
    private static extern int XDisplayHeight(IntPtr display, int screen);

    [DllImport(X11)]
    private static extern int XMatchVisualInfo(IntPtr display, int screen, int depth, int cls, ref XVisualInfo info);

    [DllImport(X11)]
    private static extern ulong XCreateColormap(IntPtr display, ulong window, IntPtr visual, int alloc);

    [DllImport(X11)]
    private static extern int XFreeColormap(IntPtr display, ulong colormap);

    [DllImport(X11)]
    private static extern ulong XCreateWindow(IntPtr display, ulong parent, int x, int y, uint width, uint height, uint border, int depth, uint cls, IntPtr visual, ulong mask, ref XSetWindowAttributes attributes);

    [DllImport(X11)]
    private static extern ulong XInternAtom(IntPtr display, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int onlyIfExists);

    [DllImport(X11)]
    private static extern int XChangeProperty(IntPtr display, ulong window, ulong property, ulong type, int format, int mode, IntPtr data, int count);

    [DllImport(X11)]
    private static extern IntPtr XCreateImage(IntPtr display, IntPtr visual, uint depth, int format, int offset, IntPtr data, uint width, uint height, int bitmapPad, int bytesPerLine);

    [DllImport(X11)]
    private static extern int XDestroyImage(IntPtr image);

    [DllImport(X11)]
    private static extern IntPtr XCreateGC(IntPtr display, ulong drawable, ulong mask, IntPtr values);

    [DllImport(X11)]
    private static extern int XFreeGC(IntPtr display, IntPtr gc);

    [DllImport(X11)]
    private static extern int XPutImage(IntPtr display, ulong drawable, IntPtr gc, IntPtr image, int srcX, int srcY, int dstX, int dstY, uint width, uint height);

    [DllImport(X11)]
    private static extern int XMapRaised(IntPtr display, ulong window);

    [DllImport(X11)]
    private static extern int XUnmapWindow(IntPtr display, ulong window);

    [DllImport(X11)]
    private static extern int XDestroyWindow(IntPtr display, ulong window);

    [DllImport(X11)]
    private static extern int XSync(IntPtr display, int discard);

    [DllImport(Xext)]
    private static extern void XShapeCombineRectangles(IntPtr display, ulong window, int kind, int xOff, int yOff, IntPtr rectangles, int count, int op, int ordering);
}
