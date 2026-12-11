using System.Globalization;
using System.Text;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// What an arcade game (MAME 2010 core) needs besides the usual settings so that a family never meets a menu, MAME's or
/// RetroArch's: a button layout, three core options and a MAME settings file. All of it is written fresh before every
/// arcade launch. Nothing is written for NES or SNES, whose settings stay exactly as they were.
/// </summary>
public static class ArcadeLaunch
{
    /// <summary>The core's own name, which RetroArch uses for the folder and file of a core remap.</summary>
    public const string CoreName = "MAME 2010";

    public const string RemapFolder = "arcade-remaps";
    public const string CoreOptionsFileName = "arcade-core-options.opt";

    /// <summary>MAME 2010 keeps its settings (cfg, nvram, hi) under the saves folder in this folder.</summary>
    public const string MameFolder = "mame2010";

    /// <summary>The place RetroArch's "system directory" points to for arcade, inside the saves folder (MAME keeps samples and artwork in mame2010/ there).</summary>
    public const string SystemFolder = "system";

    public static bool IsArcade(GameEntry? game) => game is not null && game.SystemId == Catalog.ArcadeId;

    public static string RemapDir(GamesPaths games) => Path.Combine(games.RunDir, RemapFolder);

    public static string CoreOptionsFile(GamesPaths games) => Path.Combine(games.RunDir, CoreOptionsFileName);

    public static string SystemDir(AppsPaths paths) => Path.Combine(paths.SavesDir, SystemFolder);

    public static string MameCfgDir(AppsPaths paths) => Path.Combine(paths.SavesDir, MameFolder, "cfg");

    public static string DefaultCfgFile(AppsPaths paths) => Path.Combine(MameCfgDir(paths), "default.cfg");

    // ---- the button layout ----

    /// <summary>
    /// What each RetroPad button of the controller becomes for the core, by RetroPad id (the order of <see cref="ControllerPads.RetroNames"/>).
    /// RetroArch's pad profiles make bottom = B (0), right = A (8), left = Y (1) and top = X (9). MAME 2010 reads A as
    /// Button 1, B as Button 2, X as Button 3 and Y as Button 4, so the pad is swapped to give: bottom = Button 1,
    /// right = Button 2, left = Button 3, top = Button 4. LB (L) = Button 5, RB (R) = Button 6; Select = coin and Start = start stay.
    /// </summary>
    public static readonly int[] ButtonTargets = [8, 9, 2, 3, 4, 5, 6, 7, 0, 1, 10, 11, 12, 13, 14, 15];

    public const int Players = 4;

    /// <summary>The core remap file for players 1 to 4: input_playerN_btn_* lines, KEY = button from the pad, VALUE = button the core gets.</summary>
    public static string RemapText()
    {
        var text = new StringBuilder();
        for (var player = 1; player <= Players; player++)
        {
            var p = player.ToString(CultureInfo.InvariantCulture);
            text.Append("input_libretro_device_p").Append(p).Append(" = \"1\"\n");
            text.Append("input_remap_port_p").Append(p).Append(" = \"").Append((player - 1).ToString(CultureInfo.InvariantCulture)).Append("\"\n");
        }

        for (var player = 1; player <= Players; player++)
        {
            for (var id = 0; id < ControllerPads.RetroNames.Length; id++)
            {
                text.Append("input_player").Append(player.ToString(CultureInfo.InvariantCulture)).Append("_btn_").Append(ControllerPads.RetroNames[id])
                    .Append(" = \"").Append(ButtonTargets[id].ToString(CultureInfo.InvariantCulture)).Append("\"\n");
            }
        }

        return text.ToString();
    }

    // ---- no screen waits for a key ----

    /// <summary>MAME's own screens (the warning about an imperfect game, the game information, the "nag" screen) all skipped.</summary>
    public static string CoreOptionsText() =>
        "mame_current_skip_gameinfo = \"enabled\"\n"
        + "mame_current_skip_nagscreen = \"enabled\"\n"
        + "mame_current_skip_warnings = \"enabled\"\n";

    // ---- no key or button opens MAME's own menu ----

    /// <summary>
    /// The ports whose standard key is taken away (set to NONE): every MAME interface key (menu, quit, pause, reset, save state,
    /// frame skip, fast forward, on-screen display, debugger ...), the service switches and the tilt switches. The game's own
    /// ports (coins, starts, joysticks, buttons) are not in the file, so they keep their defaults.
    /// </summary>
    public static readonly string[] DisabledPorts =
    [
        "UI_CONFIGURE", "UI_CANCEL", "UI_PAUSE", "UI_ON_SCREEN_DISPLAY", "UI_DEBUG_BREAK", "UI_RESET_MACHINE", "UI_SOFT_RESET",
        "UI_SHOW_GFX", "UI_FRAMESKIP_DEC", "UI_FRAMESKIP_INC", "UI_THROTTLE", "UI_FAST_FORWARD", "UI_SHOW_FPS", "UI_SNAPSHOT",
        "UI_TOGGLE_CHEAT", "UI_SHOW_PROFILER", "UI_TOGGLE_UI", "UI_TOGGLE_DEBUG", "UI_SAVE_STATE", "UI_LOAD_STATE",
        "UI_RECORD_MOVIE", "UI_TOGGLE_CROSSHAIR", "UI_PASTE", "UI_HOME", "UI_END",
        "SERVICE", "SERVICE1", "SERVICE2", "SERVICE3", "SERVICE4", "TILT", "TILT1", "TILT2", "TILT3", "TILT4",
    ];

    /// <summary>MAME 0.139's default.cfg (version 10, system "default") with those ports set to NONE.</summary>
    public static string DefaultCfgText()
    {
        var text = new StringBuilder();
        text.Append("<?xml version=\"1.0\"?>\n");
        text.Append("<!-- This file is autogenerated; comments and unknown tags will be stripped -->\n");
        text.Append("<mameconfig version=\"10\">\n");
        text.Append("    <system name=\"default\">\n");
        text.Append("        <input>\n");
        foreach (var port in DisabledPorts)
        {
            text.Append("            <port type=\"").Append(port).Append("\">\n");
            text.Append("                <newseq type=\"standard\">\n");
            text.Append("                    NONE\n");
            text.Append("                </newseq>\n");
            text.Append("            </port>\n");
        }

        text.Append("        </input>\n");
        text.Append("    </system>\n");
        text.Append("</mameconfig>\n");
        return text.ToString();
    }

    // ---- writing ----

    /// <summary>Takes away what an earlier arcade launch left in the run folder (it is RAM, and nothing in it is the player's).</summary>
    public static void Clear(GamesPaths games)
    {
        try
        {
            if (Directory.Exists(RemapDir(games)))
            {
                Directory.Delete(RemapDir(games), recursive: true);
            }

            if (File.Exists(CoreOptionsFile(games)))
            {
                File.Delete(CoreOptionsFile(games));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Writes the three files fresh for an arcade launch. The remap and the core options are in the run folder (RAM, the
    /// launcher's own; the game sees it read-only). The MAME settings are in the saves folder, which belongs to the player user
    /// the launcher runs as and which the game can write: so every folder there is checked not to be a link, and an existing
    /// file (or link) is removed and written again, never followed. Throws an IOException when it can't: an arcade game must not
    /// start without them, or MAME's own menu could open.
    /// </summary>
    public static void Prepare(GamesPaths games, AppsPaths paths)
    {
        Clear(games);
        var remaps = Path.Combine(RemapDir(games), CoreName);
        Directory.CreateDirectory(remaps);
        File.WriteAllText(Path.Combine(remaps, CoreName + ".rmp"), RemapText());
        File.WriteAllText(CoreOptionsFile(games), CoreOptionsText());

        // The folders MAME and RetroArch use: made here as the player user, so they belong to it.
        EnsureRealDirectory(SystemDir(paths));
        EnsureRealDirectory(Path.Combine(paths.SavesDir, MameFolder));
        EnsureRealDirectory(MameCfgDir(paths));
        WriteFresh(DefaultCfgFile(paths), DefaultCfgText());
    }

    private static bool IsLink(string path) => new FileInfo(path).LinkTarget is not null;

    private static void EnsureRealDirectory(string path)
    {
        // A link (or a plain file) where a folder should be is removed, never followed.
        if (IsLink(path) || File.Exists(path))
        {
            File.Delete(path);
        }

        Directory.CreateDirectory(path);
    }

    private static void WriteFresh(string path, string text)
    {
        if (IsLink(path) || File.Exists(path))
        {
            File.Delete(path);
        }
        else if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }

        // CreateNew never opens an existing file or follows a link.
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(new UTF8Encoding(false).GetBytes(text));
    }
}
