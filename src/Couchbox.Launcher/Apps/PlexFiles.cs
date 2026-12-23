using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Network;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// Lets one app run at a time. Retro Games and Plex both ask it before they start and give it back when they are over, so a game and
/// Plex can never run together, however the two requests race.
/// </summary>
public sealed class RunGate
{
    public const string Game = "game";
    public const string Plex = "plex";
    public const string Steam = "steam";

    private readonly object _lock = new();
    private string? _owner;

    /// <summary>Who holds the gate now, or null.</summary>
    public string? Owner
    {
        get
        {
            lock (_lock)
            {
                return _owner;
            }
        }
    }

    /// <summary>True when the gate was free (and is now held by <paramref name="who"/>).</summary>
    public bool TryEnter(string who)
    {
        lock (_lock)
        {
            if (_owner is not null)
            {
                return false;
            }

            _owner = who;
            return true;
        }
    }

    /// <summary>Gives the gate back. Only the holder can: anyone else's call is ignored.</summary>
    public void Exit(string who)
    {
        lock (_lock)
        {
            if (_owner == who)
            {
                _owner = null;
            }
        }
    }
}

/// <summary>Sends a key chord to the X server (cage's XWayland) as if it was typed. Never throws.</summary>
public interface IKeyInjector
{
    /// <summary>
    /// Holds the keys down in order, then lets go in reverse. <paramref name="keys"/> are X key names ("Control_L").
    /// False (and logged by the caller) when it could not be done.
    /// </summary>
    bool TryChord(string display, IReadOnlyList<string> keys);
}

/// <summary>
/// The XTest extension through libX11 and libXtst, which the image has. XTest events go into the X server, not through
/// /dev/input, so the evdev watcher never sees them.
/// </summary>
public sealed class XTestKeyInjector : IKeyInjector
{
    private const string X11 = "libX11.so.6";
    private const string Xtst = "libXtst.so.6";

    private readonly Action<string> _log;
    private readonly int _holdMs;

    public XTestKeyInjector(Action<string>? log = null, int holdMs = 50)
    {
        _log = log ?? (_ => { });
        _holdMs = holdMs;
    }

    public bool TryChord(string display, IReadOnlyList<string> keys)
    {
        var dpy = IntPtr.Zero;
        try
        {
            dpy = XOpenDisplay(display);
            if (dpy == IntPtr.Zero)
            {
                _log("couchbox-plex: could not reach the display to send the exit keys");
                return false;
            }

            var codes = new List<uint>();
            foreach (var name in keys)
            {
                var code = XKeysymToKeycode(dpy, XStringToKeysym(name));
                if (code == 0)
                {
                    _log("couchbox-plex: a key of the exit chord has no keycode");
                    return false;
                }

                codes.Add(code);
            }

            foreach (var code in codes)
            {
                _ = XTestFakeKeyEvent(dpy, code, 1, 0);
            }

            _ = XFlush(dpy);
            Thread.Sleep(_holdMs);
            for (var i = codes.Count - 1; i >= 0; i--)
            {
                _ = XTestFakeKeyEvent(dpy, codes[i], 0, 0);
            }

            _ = XFlush(dpy);
            return true;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            _log($"couchbox-plex: the X libraries are not there ({e.GetType().Name})");
            return false;
        }
        catch (Exception e)
        {
            _log($"couchbox-plex: sending the exit keys failed ({e.GetType().Name})");
            return false;
        }
        finally
        {
            if (dpy != IntPtr.Zero)
            {
                try
                {
                    _ = XCloseDisplay(dpy);
                }
                catch (Exception)
                {
                    // Nothing more to do.
                }
            }
        }
    }

    [DllImport(X11)]
    private static extern IntPtr XOpenDisplay([MarshalAs(UnmanagedType.LPUTF8Str)] string? name);

    [DllImport(X11)]
    private static extern nuint XStringToKeysym([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(X11)]
    private static extern byte XKeysymToKeycode(IntPtr display, nuint keysym);

    [DllImport(X11)]
    private static extern int XFlush(IntPtr display);

    [DllImport(X11)]
    private static extern int XCloseDisplay(IntPtr display);

    [DllImport(Xtst)]
    private static extern int XTestFakeKeyEvent(IntPtr display, uint keycode, int isPress, nuint delay);
}

/// <summary>The Plex app: ids, folders, the command that starts it, and the files written before every start.</summary>
public static class PlexApp
{
    public const string AppId = "tv.plex.PlexHTPC";

    /// <summary>Ctrl+Shift+F12: the key HTPC's own exit action is on (see <see cref="PlexFiles.KeyboardMap"/>).</summary>
    public static readonly string[] ExitChord = ["Control_L", "Shift_L", "F12"];

    /// <summary>Where flatpak keeps the app's data under its HOME.</summary>
    public static string DataRoot(AppsPaths apps) => Path.Combine(apps.PlexHomeDir, ".var", "app", AppId);

    /// <summary>
    /// The Plex HTPC commit (Store list) whose /app/bin/Plex launcher script <see cref="FlatpakArgs"/> copies. A test compares it with
    /// store/catalog.json, so a new HTPC cannot ship without someone re-reading that script and the environment below.
    /// </summary>
    public const string ReviewedHtpcCommit = "fe71a2cc809547a884e8489ebe321ae4536bfad56b1a54221a881af975b52f79";

    /// <summary>
    /// "flatpak run --installation=couchbox --command=/app/bin/plex-bin --env=... tv.plex.PlexHTPC": the app's own launcher script
    /// (/app/bin/Plex) done by hand. Reviewed for HTPC 1.70.1 (<see cref="ReviewedHtpcCommit"/>): the script sets the environment below
    /// and runs plex-bin, but it also forces LIBVA_DRIVERS_PATH=/app/bin/../lib/dri, a folder the flatpak does not have, so libva finds
    /// no driver and Plex never decodes in hardware. Here every variable of the script is set to the same value (/app for /app/bin/..,
    /// no empty path elements) except LIBVA_DRIVERS_PATH, which is left unset: libva then searches the runtime's own folders (the Intel
    /// VA-API extension and the GL extension's Mesa drivers). <paramref name="bundledVaapi"/> (0.6.43) is the one exception, set only when
    /// <see cref="PlexVaapi"/> found the stock driver unable to start and the bundled Intel driver able to: it adds LIBVA_DRIVER_NAME and LIBVA_DRIVERS_PATH. Plex's data folders are the script's own PLEX_* values for this HOME, so
    /// an existing sign-in is untouched. SESSION_MANAGER (the script unsets it) is not passed into a flatpak sandbox anyway.
    /// </summary>
    public static string[] FlatpakArgs(bool softwareGraphics, AppsPaths apps, bool bundledVaapi = false)
    {
        var data = DataRoot(apps);
        var userData = Path.Combine(data, "data", "plex");
        var args = new List<string>
        {
            "run",
            FlatpakCommands.Installation,
            "--command=/app/bin/plex-bin",
            "--env=LD_LIBRARY_PATH=/app/lib/:/app",
            "--env=LC_ALL=C.UTF-8",
            "--env=QML_IMPORT_PATH=/app/qml/",
            "--env=QML2_IMPORT_PATH=/app/qml/",
            "--env=QT_PLUGIN_PATH=/app/plugins/",
            "--env=QTWEBENGINEPROCESS_PATH=/app/bin/QtWebEngineProcess",
            "--env=QTDIR=/app",
            "--env=QT_QPA_PLATFORM_PLUGIN_PATH=/app/plugins/platforms",
            "--env=FONTCONFIG_PATH=/etc/fonts",
            "--env=DISABLE_WAYLAND=1",
            "--env=PLEX_USERDATA_DIR=" + userData,
            "--env=PLEX_RESOURCE_PATH=/app/resources",
            "--env=PLEX_CACHE_DIR=" + Path.Combine(data, "cache"),
            "--env=PLEX_STORAGE_INI_DIR=" + userData,
            "--env=PLEX_LOG_DIR=" + Path.Combine(userData, "Logs"),
            "--env=PLEX_MEDIA_SERVER_RESOURCES=/app/resources",
        };
        args.AddRange(GameEnvironment.PointerArgs);
        if (softwareGraphics)
        {
            // flatpak starts the app with a clean environment, so the software switch has to be handed in too.
            args.Add("--env=LIBGL_ALWAYS_SOFTWARE=1");
        }

        if (bundledVaapi)
        {
            // Only when the stock driver failed and the bundled one starts (PlexVaapi): see that class.
            args.AddRange(PlexVaapi.EnvArgs(apps));
        }

        args.Add(AppId);
        return [.. args];
    }

    /// <summary>The lowest X socket cage's XWayland made (":0" when none is there to look at).</summary>
    public static string PickDisplay(IEnumerable<string> socketNames)
    {
        var numbers = new List<int>();
        foreach (var name in socketNames)
        {
            var m = Regex.Match(name, "^X([0-9]{1,3})$", RegexOptions.CultureInvariant);
            if (m.Success)
            {
                numbers.Add(int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        return ":" + (numbers.Count == 0 ? 0 : numbers.Min()).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// The input maps and the sound setup written under Plex's own folder before every start. Plex reads maps from its data folder after
/// its built-in ones, and a file with the same name replaces the built-in one.
/// </summary>
public static partial class PlexFiles
{
    public const string KeyboardFile = "keyboard.json";
    public const string XboxOneFile = "xbox-one.json";
    public const string XboxSeriesFile = "xbox-series.json";
    public const string DualShockFile = "dualshock4.json";
    public const string XboxWirelessFile = "couchbox-xbox-wireless.json";
    public const string PadsFile = "couchbox-pads.json";

    // The built-in maps' names and matchers (the same file name + the same "name" replaces the built-in one).
    public const string KeyboardName = "Generic Keyboard";
    public const string KeyboardMatcher = "Keyboard.*";
    public const string XboxOneName = "Xbox One";
    public const string XboxOneMatcher = "Xbox One S Controller";
    public const string XboxSeriesName = "Xbox Series X|S";
    public const string XboxSeriesMatcher = "Xbox.*Series.*Controller";
    public const string DualShockName = "PlayStation DualShock 4";

    /// <summary>The built-in one is ".*Wireless Controller", which also catches "Xbox Wireless Controller"; this leaves Xbox names out.</summary>
    public const string DualShockMatcher = "^(?!.*Xbox).*Wireless Controller";

    public const string XboxWirelessName = "Couchbox Xbox Wireless Controller";
    public const string XboxWirelessMatcher = "Xbox Wireless Controller";
    public const string PadsName = "Couchbox game controller";

    /// <summary>
    /// Every other pad: Xbox 360 / One, the "Microsoft X-Box 360 pad", generic gamepads and joysticks. The names the files above take are
    /// left out ("Wireless Controller" covers the DualShock, DualSense and Xbox Wireless files), so a pad is never matched by two maps.
    /// </summary>
    public const string PadsMatcher = "(?i)^(?!.*Xbox One S Controller)(?!.*Xbox.*Series.*Controller)(?!.*Wireless Controller).*(controller|gamepad|pad|joystick|x-box).*$";

    [GeneratedRegex(@"^plughw:CARD=([A-Za-z0-9_]{1,32}),DEV=([0-9]{1,2})$")]
    private static partial Regex PlugDevice();

    private readonly record struct Entry(string Key, string? Action, string? Short = null, string? Long = null, string[]? Many = null);

    private static Entry One(string key, string action) => new(key, action);

    private static Entry Two(string key, string shortAction, string longAction) => new(key, null, shortAction, longAction);

    /// <summary>Several actions on one key: Plex picks by context.</summary>
    private static Entry Several(string key, params string[] actions) => new(key, null, Many: actions);

    /// <summary>
    /// Couchbox's own complete keyboard map, in the spelling of Plex's built-in one. No Home Page, F12, F11, Home or End key, nothing
    /// that toggles full screen, and no single letter except through the text pattern (letters must type in search).
    /// </summary>
    public static string KeyboardMap() => Json(KeyboardName, KeyboardMatcher,
    [
        One("Left", "left"),
        One("Right", "right"),
        One("Up", "up"),
        One("Down", "down"),
        Two("Return|Enter", "enter", "menu"),
        Two("Back|Esc|Backspace", "back", "home"),
        One("(?:Shift\\+)?([A-Z0-9.])", "%1"),
        One("Shift\\+([A-Z])", "jump+%1"),
        Several("Space", "space", "play_pause"),
        Several("PgUp", "page_up", "seek_forward"),
        Several("PgDown", "page_down", "seek_backward"),
        One("Ctrl\\+F", "search"),
        One("\\[", "previous_pivot_tab"),
        One("\\]", "next_pivot_tab"),
        One("=", "increase_volume"),
        One("(Shift\\+)?\\+", "increase_volume"),
        One("\\-", "decrease_volume"),
        One("Media Play", "play_pause"),
        One("Media Previous", "skip_previous"),
        One("Media Next", "skip_next"),
        One("(Media Fast Forward)", "seek_forward"),
        One("(Media Rewind)", "seek_backward"),
        One("Ctrl\\+Shift\\+F12", "exit"),
    ]);

    private static Entry[] Directions() =>
    [
        One("KEY_HAT_UP", "up"),
        One("KEY_HAT_DOWN", "down"),
        One("KEY_HAT_LEFT", "left"),
        One("KEY_HAT_RIGHT", "right"),
        One("KEY_AXIS_0_UP", "left"),
        One("KEY_AXIS_0_DOWN", "right"),
        One("KEY_AXIS_1_UP", "up"),
        One("KEY_AXIS_1_DOWN", "down"),
        Two("KEY_BUTTON_0", "enter", "menu"),
        Two("KEY_BUTTON_1", "back", "home"),
    ];

    private static Entry Back(string key) => Several(key, "seek_backward", "previous_pivot_tab");

    private static Entry Forward(string key) => Several(key, "seek_forward", "next_pivot_tab");

    /// <summary>The xpad layout (Xbox One S / Series, and the generic pads). Button 8 (Guide) is not mapped: Couchbox's own watcher has it.</summary>
    private static Entry[] XpadButtons() =>
    [
        One("KEY_BUTTON_2", "play"),
        One("KEY_BUTTON_3", "search"),
        Back("KEY_BUTTON_4"),
        Forward("KEY_BUTTON_5"),
        One("KEY_BUTTON_6", "info"),
        One("KEY_BUTTON_7", "menu"),
        One("KEY_BUTTON_9", "cycle_audio"),
        One("KEY_BUTTON_10", "cycle_subtitles"),
    ];

    /// <summary>The DualShock layout. Button 10 (PS) is not mapped.</summary>
    private static Entry[] DualShockButtons() =>
    [
        One("KEY_BUTTON_2", "search"),
        One("KEY_BUTTON_3", "play"),
        Back("KEY_BUTTON_4"),
        Forward("KEY_BUTTON_5"),
        Several("KEY_BUTTON_6", "page_up", "step_backward"),
        Several("KEY_BUTTON_7", "page_down", "step_forward"),
        One("KEY_BUTTON_8", "info"),
        One("KEY_BUTTON_9", "menu"),
        One("KEY_BUTTON_11", "cycle_audio"),
        One("KEY_BUTTON_12", "cycle_subtitles"),
    ];

    /// <summary>Bluetooth Xbox pads through the kernel's generic HID gamepad: A0 B1 C2 X3 Y4 Z5 LB6 RB7 LT8 RT9 View10 Menu11 Guide12 L3 13 R3 14. Button 12 is not mapped.</summary>
    private static Entry[] XboxWirelessButtons() =>
    [
        One("KEY_BUTTON_3", "play"),
        One("KEY_BUTTON_4", "search"),
        Back("KEY_BUTTON_6"),
        Forward("KEY_BUTTON_7"),
        One("KEY_BUTTON_10", "info"),
        One("KEY_BUTTON_11", "menu"),
        One("KEY_BUTTON_13", "cycle_audio"),
        One("KEY_BUTTON_14", "cycle_subtitles"),
    ];

    private static string Pad(string name, string matcher, Entry[] buttons) => Json(name, matcher, [.. Directions(), .. buttons]);

    /// <summary>All the pad map files (file name, text), from one place. At most one of them matches any pad name.</summary>
    public static (string File, string Text)[] PadMaps() =>
    [
        (XboxOneFile, Pad(XboxOneName, XboxOneMatcher, XpadButtons())),
        (XboxSeriesFile, Pad(XboxSeriesName, XboxSeriesMatcher, XpadButtons())),
        (DualShockFile, Pad(DualShockName, DualShockMatcher, DualShockButtons())),
        (XboxWirelessFile, Pad(XboxWirelessName, XboxWirelessMatcher, XboxWirelessButtons())),
        (PadsFile, Pad(PadsName, PadsMatcher, XpadButtons())),
    ];

    private static string Json(string name, string matcher, Entry[] entries)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("name", name);
            w.WriteString("idmatcher", matcher);
            w.WriteStartObject("mapping");
            foreach (var e in entries)
            {
                if (e.Action is not null)
                {
                    w.WriteString(e.Key, e.Action);
                }
                else if (e.Many is not null)
                {
                    w.WriteStartArray(e.Key);
                    foreach (var action in e.Many)
                    {
                        w.WriteStringValue(action);
                    }

                    w.WriteEndArray();
                }
                else
                {
                    w.WriteStartObject(e.Key);
                    w.WriteString("short", e.Short);
                    w.WriteString("long", e.Long);
                    w.WriteEndObject();
                }
            }

            w.WriteEndObject();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    /// <summary>The ALSA setup that points Plex's player at the box's chosen output, or null for "no sound output" (or a card name this does not trust).</summary>
    public static string? AsoundRc(string? device, SoundPaths? sound = null)
    {
        if (device is null || PlugDevice().Match(device) is not { Success: true } m)
        {
            return null;
        }

        var card = m.Groups[1].Value;
        var dev = m.Groups[2].Value;
        var profile = Profile(device, card, sound);
        // 0.6.42: through dmix, not straight onto hw. A bare hw device can be opened by one client only; Plex's player found it
        // taken ("Device or resource busy") and played video with no sound. dmix lets Plex's web view and its player share the
        // output, and plug converts whatever the player asks for (7.1, 32 bit) to the stereo 48 kHz s32 the HDMI device takes.
        return "pcm.couchbox_out {\n"
            + "    type dmix\n"
            + "    ipc_key 7340201\n"
            + "    ipc_perm 0666\n"
            + "    slave {\n"
            + $"        pcm \"hw:CARD={card},DEV={dev}\"\n"
            + $"        rate {profile.Rate}\n"
            + $"        channels {profile.Channels}\n"
            + $"        format {profile.Format}\n"
            + "        period_size 1024\n"
            + "        buffer_size 8192\n"
            + "    }\n"
            + "}\n"
            + "pcm.!default {\n"
            + "    type plug\n"
            + "    slave.pcm \"couchbox_out\"\n"
            + "}\n"
            + "ctl.!default {\n"
            + "    type hw\n"
            + $"    card \"{card}\"\n"
            + "}\n";
    }

    /// <summary>What Plex's dmix asks the sound device for: the HDMI profile, or the analog / USB output's own (0.6.44).</summary>
    public sealed record SoundProfile(int Rate, int Channels, string Format)
    {
        /// <summary>The 0.6.42 setup, which the TV's HDMI input takes: stereo, 48 kHz, 32 bit.</summary>
        public static SoundProfile Hdmi { get; } = new(48000, 2, "S32_LE");

        /// <summary>Any analog output: stereo, 48 kHz, 16 bit are always there.</summary>
        public static SoundProfile Analog { get; } = new(48000, 2, "S16_LE");
    }

    /// <summary>
    /// HDMI and DisplayPort (and an output the list does not know) keep the 0.6.42 setup exactly. An analog output asks for the plain
    /// stereo 48 kHz 16 bit every codec has. A USB interface is asked for what it says it plays (its first format, its channel count, 48 kHz
    /// if it lists it), because many interfaces play one format only; plug in front of dmix still converts whatever Plex asks for.
    /// </summary>
    private static SoundProfile Profile(string device, string card, SoundPaths? sound)
    {
        var output = SoundOutputs.FindByDevice(device, sound);
        switch (output?.Kind)
        {
            case "analog" or "other":
                return SoundProfile.Analog;
            case "usb":
                return UsbProfile(card, (sound ?? SoundPaths.Default).ProcAsound) ?? SoundProfile.Analog;
            default:
                return SoundProfile.Hdmi;
        }
    }

    /// <summary>Reads the first Playback entry of /proc/asound/CARD/stream0. Null when it is not there or not understood.</summary>
    public static SoundProfile? UsbProfile(string card, string procAsound)
    {
        try
        {
            var path = Path.Combine(procAsound, card, "stream0");
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 16 * 1024)
            {
                return null;
            }

            var inPlayback = false;
            string? format = null;
            int channels = 0;
            List<int>? rates = null;
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.EndsWith(':') && !line.Contains(' '))
                {
                    if (inPlayback)
                    {
                        break; // the next section (Capture:)
                    }

                    inPlayback = line == "Playback:";
                    continue;
                }

                if (!inPlayback)
                {
                    continue;
                }

                if (format is null && line.StartsWith("Format:", StringComparison.Ordinal))
                {
                    var first = line["Format:".Length..].Trim().Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    if (first is not null && FormatName().IsMatch(first))
                    {
                        format = first;
                    }
                }
                else if (channels == 0 && line.StartsWith("Channels:", StringComparison.Ordinal))
                {
                    int.TryParse(line["Channels:".Length..].Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out channels);
                }
                else if (rates is null && line.StartsWith("Rates:", StringComparison.Ordinal))
                {
                    rates = [.. line["Rates:".Length..].Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)
                        .Select(r => int.TryParse(r, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0)
                        .Where(n => n > 0)];
                }
            }

            if (format is null || channels is < 1 or > 32 || rates is null || rates.Count == 0)
            {
                return null;
            }

            return new SoundProfile(rates.Contains(48000) ? 48000 : rates[0], channels, format);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^[A-Z0-9_]{3,16}$")]
    private static partial Regex FormatName();

    /// <summary>
    /// Writes the six input maps (and removes or writes the sound setup). Each one on its own: a failure is logged and the rest are still
    /// tried, and Plex starts anyway. Never throws.
    /// </summary>
    public static void Write(AppsPaths apps, string? audioDevice, Action<string> log, SoundPaths? sound = null)
    {
        var root = PlexApp.DataRoot(apps);
        var maps = Path.Combine(root, "data", "plex", "inputmaps");
        var files = new List<(string Path, string Text)> { (Path.Combine(maps, KeyboardFile), KeyboardMap()) };
        files.AddRange(PadMaps().Select(p => (Path.Combine(maps, p.File), p.Text)));
        foreach (var (path, text) in files)
        {
            try
            {
                AtomicFile.Write(path, text);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log($"couchbox-plex: could not write an input map ({e.GetType().Name})");
            }
        }

        var asound = Path.Combine(root, "config", "alsa", "asoundrc");
        try
        {
            if (AsoundRc(audioDevice, sound) is { } text)
            {
                AtomicFile.Write(asound, text);
            }
            else if (File.Exists(asound))
            {
                // No sound output chosen: never leave an old card behind.
                File.Delete(asound);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log($"couchbox-plex: could not write the sound setup ({e.GetType().Name})");
        }
    }

    /// <summary>
    /// Deletes everything Plex saved (the sign-in too): the app's folder under Plex's HOME and nothing else. True when it is gone.
    /// A link in its place is removed as a link, never followed.
    /// </summary>
    public static bool DeleteSavedData(AppsPaths apps)
    {
        var root = PlexApp.DataRoot(apps);
        try
        {
            if (!Directory.Exists(root))
            {
                return true;
            }

            if (new DirectoryInfo(root).LinkTarget is not null)
            {
                Directory.Delete(root);
            }
            else
            {
                Directory.Delete(root, recursive: true);
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
