using System.Globalization;
using System.Text;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// One connected controller on a GameCube port: who it is, which of several identical ones it is (Dolphin counts same-named devices from 0), and
/// the map it plays with (its own saved one, else the starting layout of its kind).
/// </summary>
public sealed record DolphinPad(ControllerKey Key, int Index, ControllerMap Map);

/// <summary>
/// The configuration files of the standalone Dolphin (Retro Games 1.3), written fresh before every GameCube game so no Dolphin window, dialog or
/// menu can ever show: the settings (full screen, Vulkan, no questions asked, no hotkeys), the graphics, the controller profile of each port and
/// the sound device. Dolphin reads them from its user folder (<see cref="DolphinFiles.UserDir"/>).
/// </summary>
public static class DolphinConfig
{
    public const string AppId = "org.DolphinEmu.dolphin-emu";
    public const string EngineId = "dolphin";

    /// <summary>Dolphin's "standard controller" for a port, and "nothing plugged in".</summary>
    private const int SiStandard = 6;
    private const int SiNone = 0;

    /// <summary>The longest list of ports Dolphin has.</summary>
    public const int Ports = 4;

    /// <summary>
    /// Dolphin.ini. Never asks to send usage data (that question is a dialog), never asks to confirm stopping, never shows the NKit disc warning
    /// ([Interface] SkipNKitWarning, read by Dolphin's NKitWarningDialog), shows no on-screen messages, and plays full screen on Vulkan.
    /// <paramref name="pads"/> is how many ports have a controller (port 1 always has one: a keyboard or a TV remote when no pad is there).
    /// Sound is always the "Cubeb" backend: the pinned Dolphin has no backend called "ALSA" (it would say "Unknown backend ALSA" and pick Cubeb anyway),
    /// and Cubeb plays through ALSA's default device, which <see cref="AlsaConf"/> points at the box's sound device.
    /// </summary>
    public static string DolphinIni(int pads)
    {
        var text = new StringBuilder();
        text.Append("[Analytics]\nEnabled = False\nPermissionAsked = True\n");
        text.Append("[Interface]\nConfirmStop = False\nSkipNKitWarning = True\nUsePanicHandlers = False\nOnScreenDisplayMessages = False\nShowActiveTitle = False\nPauseOnFocusLost = False\n");
        text.Append("[Display]\nFullscreen = True\nKeepWindowOnTop = False\n");
        text.Append("[General]\nUsePanicHandlers = False\n");
        text.Append("[Core]\nGFXBackend = Vulkan\nCPUCore = 1\nSlotA = 1\nSlotB = 255\nEnableCheats = False\nWiiSDCardAllowWrites = False\n");
        for (var port = 0; port < Ports; port++)
        {
            text.Append("SIDevice").Append(port.ToString(CultureInfo.InvariantCulture)).Append(" = ")
                .Append((port == 0 || port < pads ? SiStandard : SiNone).ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        text.Append("[DSP]\nBackend = Cubeb\nVolume = 100\n");
        return text.ToString();
    }

    /// <summary>GFX.ini: no counters on screen, the picture size the Systems page suggests for this box, no vertical sync (the compositor paces, like RetroArch here).</summary>
    public static string GfxIni(int resolution)
    {
        var factor = Math.Clamp(resolution, 1, 8).ToString(CultureInfo.InvariantCulture);
        return "[Settings]\nShowFPS = False\nShowGraphs = False\nShowSpeed = False\nShowFTimes = False\nAspectRatio = 0\nInternalResolution = " + factor + "\n"
            + "[Hardware]\nVSync = False\n";
    }

    /// <summary>
    /// Hotkeys.ini: every hotkey is bound to a device that does not exist, so nothing (not Escape, not Alt+Enter, not a pad button) can stop the game,
    /// open a menu or change the picture. Guide, Home and the leave-game combination are caught by the Couchbox game session, not by Dolphin.
    /// </summary>
    public static string HotkeysIni() => "[Hotkeys]\nDevice = SDL/9/Couchbox no hotkeys\n";

    /// <summary>The unused controller files Dolphin would otherwise fill with its own defaults (and keep dialogs about).</summary>
    public static string EmptyProfile(string section) => "[" + section + "]\nDevice = SDL/9/Couchbox none\n";

    /// <summary>
    /// The sound configuration ALSA is started with (ALSA_CONFIG_PATH): the sandbox's stock alsa.conf, then <paramref name="defaultFile"/>, which makes the box's
    /// game sound device ALSA's default (<see cref="AlsaDefaultConf"/>). Two separate load entries on purpose: ALSA runs a file's hooks after reading the file, so a
    /// "pcm.!default" written in this same file is read first and the stock "pcm.default" in alsa.conf then fails with "default is not a string", which
    /// throws the whole configuration away and leaves Dolphin without any sound device. Loaded as its own entry the override comes last and wins.
    /// </summary>
    public static string AlsaConf(string defaultFile) =>
        "@hooks [\n  { func load files [ \"/usr/share/alsa/alsa.conf\" ] errors false }\n  { func load files [ \"" + defaultFile + "\" ] errors false }\n]\n";

    /// <summary>The second file: ALSA's default device is the box's game sound device (the same one RetroArch is given), with rate and format converted.</summary>
    public static string AlsaDefaultConf(string device) =>
        "pcm.!default { type plug\n  slave.pcm \"" + device + "\" }\n";

    // Only what GameAudio makes: the value goes between quotes in an ALSA configuration.
    private static readonly System.Text.RegularExpressions.Regex SafeDevice = new("^[A-Za-z0-9_:=,.-]{1,80}$");

    public static bool IsSafeAudioDevice(string? device) => device is not null && SafeDevice.IsMatch(device);

    // ---- controllers -------------------------------------------------------------------------------------------------------------------------------

    /// <summary>Dolphin's SDL name of each place on the player's controller (the same on an Xbox, PlayStation, Switch Pro or 8BitDo pad: SDL names buttons by where they are).</summary>
    public static string? InputOf(string? place) => place switch
    {
        "bottom" => "Button S",
        "right" => "Button E",
        "left" => "Button W",
        "top" => "Button N",
        "lb" => "Shoulder L",
        "rb" => "Shoulder R",
        "lt" => "Trigger L",
        "rt" => "Trigger R",
        "back" => "Back",
        "start" => "Start",
        "l3" => "Thumb L",
        "r3" => "Thumb R",
        _ => null,
    };

    /// <summary>
    /// The names Dolphin's SDL may give this controller. SDL names a pad it knows ("Xbox 360 Controller") from its own list and any other by the
    /// name the kernel gives, so a pad that is known gets its likely names and every pad gets the kernel's. A name Dolphin does not have just never matches.
    /// </summary>
    public static IReadOnlyList<string> DeviceNames(ControllerKey key)
    {
        var names = new List<string>();
        void Add(params string[] more)
        {
            foreach (var n in more)
            {
                if (IsSafeDeviceName(n) && !names.Contains(n))
                {
                    names.Add(n);
                }
            }
        }

        switch (N64Layouts.KindOf(key))
        {
            case N64PadKind.Xbox:
                if (key.Product is "028e" or "028f" or "0291" or "02a1" or "0719" || key.Name.Contains("360", StringComparison.Ordinal))
                {
                    Add("Xbox 360 Controller");
                }
                else
                {
                    Add("Xbox Series X Controller", "Xbox One Controller", "Xbox One S Controller", "Xbox Wireless Controller", "Xbox 360 Controller");
                }

                break;
            case N64PadKind.PlayStation:
                Add("PS5 Controller", "PS4 Controller", "PS3 Controller", "DualSense Wireless Controller");
                break;
            case N64PadKind.SwitchPro:
                Add("Nintendo Switch Pro Controller", "Switch Pro Controller");
                break;
        }

        Add(key.Name);
        return names;
    }

    /// <summary>A device name that can sit in a Dolphin expression: no backquote, colon, bar, equals or other character the expression or the file uses.</summary>
    public static bool IsSafeDeviceName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= 80 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '.' or '_' or '(' or ')' or '+' or '-' or '/' or '\'');

    /// <summary>One input as a Dolphin expression for a controller: its SDL input under every name the controller may have ("`SDL/0/A:Button S` | `SDL/0/B:Button S`").</summary>
    public static string Expression(DolphinPad pad, string input)
    {
        var parts = DeviceNames(pad.Key).Select(n => "`SDL/" + pad.Index.ToString(CultureInfo.InvariantCulture) + "/" + n + ":" + input + "`");
        return string.Join(" | ", parts);
    }

    private static void Line(StringBuilder text, string key, string value) => text.Append(key).Append(" = ").Append(value).Append('\n');

    /// <summary>The keyboard (and TV remote) keys of player 1, as Dolphin names them: arrows are the stick, Enter is A, Backspace is B.</summary>
    public static readonly IReadOnlyDictionary<string, string> Keyboard = new Dictionary<string, string>
    {
        ["Buttons/A"] = "Return",
        ["Buttons/B"] = "BackSpace",
        ["Buttons/X"] = "S",
        ["Buttons/Y"] = "A",
        ["Buttons/Z"] = "D",
        ["Buttons/Start"] = "space",
        ["Triggers/L"] = "Q",
        ["Triggers/R"] = "W",
        ["Triggers/L-Analog"] = "Q",
        ["Triggers/R-Analog"] = "W",
        ["Main Stick/Up"] = "Up",
        ["Main Stick/Down"] = "Down",
        ["Main Stick/Left"] = "Left",
        ["Main Stick/Right"] = "Right",
        ["C-Stick/Up"] = "I",
        ["C-Stick/Down"] = "K",
        ["C-Stick/Left"] = "J",
        ["C-Stick/Right"] = "L",
    };

    private static string Key(string control) => "`XInput2/0/Virtual core pointer:" + Keyboard[control] + "`";

    /// <summary>
    /// GCPadNew.ini: one profile per port. A port with a controller reads it by its map (A, B, X, Y, Z, L, R and Start from where the Controller map puts
    /// them; the main stick on the left stick, the C-stick on the right stick and the d-pad on the d-pad, which the map never moves). Port 1 also reads the
    /// keyboard or a TV remote (arrows and Enter), with or without a controller. L and R are analog: a trigger gives the whole range and a button gives all of it.
    /// </summary>
    public static string GcPadIni(IReadOnlyList<DolphinPad> pads)
    {
        var text = new StringBuilder();
        for (var port = 0; port < Ports; port++)
        {
            text.Append("[GCPad").Append((port + 1).ToString(CultureInfo.InvariantCulture)).Append("]\n");
            var keys = port == 0;
            if (port < pads.Count)
            {
                var pad = pads[port];
                Line(text, "Device", "SDL/" + pad.Index.ToString(CultureInfo.InvariantCulture) + "/" + DeviceNames(pad.Key)[0]);
                string Pad(string control, string input) => Expression(pad, input) + (keys ? " | " + Key(control) : string.Empty);
                string Button(string control, string button) => Pad(control, InputOf(pad.Map.PositionOf(button)) ?? "Button S");
                Line(text, "Buttons/A", Button("Buttons/A", "a"));
                Line(text, "Buttons/B", Button("Buttons/B", "b"));
                Line(text, "Buttons/X", Button("Buttons/X", "x"));
                Line(text, "Buttons/Y", Button("Buttons/Y", "y"));
                Line(text, "Buttons/Z", Button("Buttons/Z", "z"));
                Line(text, "Buttons/Start", Button("Buttons/Start", "start"));
                Line(text, "Triggers/L", Button("Triggers/L", "l"));
                Line(text, "Triggers/R", Button("Triggers/R", "r"));
                Line(text, "Triggers/L-Analog", Button("Triggers/L-Analog", "l"));
                Line(text, "Triggers/R-Analog", Button("Triggers/R-Analog", "r"));
                Line(text, "Main Stick/Up", Pad("Main Stick/Up", "Left Y+"));
                Line(text, "Main Stick/Down", Pad("Main Stick/Down", "Left Y-"));
                Line(text, "Main Stick/Left", Pad("Main Stick/Left", "Left X-"));
                Line(text, "Main Stick/Right", Pad("Main Stick/Right", "Left X+"));
                Line(text, "C-Stick/Up", Pad("C-Stick/Up", "Right Y+"));
                Line(text, "C-Stick/Down", Pad("C-Stick/Down", "Right Y-"));
                Line(text, "C-Stick/Left", Pad("C-Stick/Left", "Right X-"));
                Line(text, "C-Stick/Right", Pad("C-Stick/Right", "Right X+"));
                Line(text, "D-Pad/Up", Expression(pad, "Pad N"));
                Line(text, "D-Pad/Down", Expression(pad, "Pad S"));
                Line(text, "D-Pad/Left", Expression(pad, "Pad W"));
                Line(text, "D-Pad/Right", Expression(pad, "Pad E"));
                Line(text, "Rumble/Motor", Expression(pad, "Motor L"));
            }
            else if (keys)
            {
                // No controller: the keyboard (and a TV remote, which sends keys) alone.
                Line(text, "Device", "XInput2/0/Virtual core pointer");
                foreach (var (control, _) in Keyboard)
                {
                    Line(text, control, Key(control));
                }
            }
            else
            {
                Line(text, "Device", "SDL/9/Couchbox none");
            }
        }

        return text.ToString();
    }
}
