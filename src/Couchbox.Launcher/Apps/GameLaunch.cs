using System.Text;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// The settings file written fresh (into RAM) before every game. The emulator's own menus are never
/// shown: there is no way to open them, and no hotkey (fast-forward, rewind, save state, screenshots,
/// exit) can fire, because the key that has to be held with them is one that no keyboard or remote sends.
/// </summary>
public static class RetroArchConfig
{
    /// <summary>A key nobody has: it gates every hotkey.</summary>
    public const string HotkeyGate = "f15";

    public const string AppId = "org.libretro.RetroArch";

    // Only what GameAudio makes: the value goes between quotes in a settings file.
    private static readonly System.Text.RegularExpressions.Regex SafeDevice = new("^[A-Za-z0-9_:=,-]{1,80}$");

    /// <summary>
    /// The device is the explicit ALSA name from <see cref="GameAudio"/>; null leaves RetroArch to ALSA's default.
    /// With <paramref name="arcade"/> (an arcade game, MAME 2010) the core remap, core options and system folder of
    /// <see cref="ArcadeLaunch"/> are switched on; without it the text is exactly what it was for NES and SNES.
    /// With <paramref name="loading"/> (the Loading card was written, see <see cref="LoadingCardFiles"/>) the overlay, stdin-command and
    /// screenshot keys are added; without it the text has none of them.
    /// With <paramref name="n64"/> (0.6.46: a Nintendo 64 game and the core chosen for it) the core options file, the Vulkan video driver (for ParaLLEl) and the N64 keyboard keys
    /// are added; without it the text is exactly what it was.
    /// With <paramref name="playerOne"/> (0.6.40: the controller last used in the launcher) RetroArch's own device reservation puts that controller in
    /// port 1 whatever order the kernel lists the pads in (PREFERRED, so a pad that is not there never blocks the others); without it the text has no such key.
    /// </summary>
    public static string Build(AppsPaths paths, string? audioDevice = null, GamesPaths? games = null, string? autoconfigDir = null, bool verbose = false, bool arcade = false, bool loading = false, PlayerOnePad? playerOne = null, N64Plan? n64 = null)
    {
        var lines = new List<(string Key, string Value)>
        {
            ("video_fullscreen", "true"),
            ("video_windowed_fullscreen", "true"),
            ("video_driver", "gl"),
            ("video_smooth", "false"),
            ("video_shader_enable", "false"),
            ("video_aspect_ratio_auto", "true"),
            ("video_font_enable", "false"),
            // WHY: cage composites in software at the TV's size, so frame callbacks come at about 30 Hz on a 4K TV.
            // With vsync on, RetroArch ran at half speed, the HDMI sound underran and restarted constantly and the TV
            // stayed silent. With vsync off audio_sync paces the game; a Wayland compositor never tears.
            ("video_vsync", "false"),
            ("audio_driver", "alsa"),
            ("audio_enable", "true"),
            ("audio_mute_enable", "false"),
            ("audio_sync", "true"),
            // WHY: 64 ms (RetroArch's default) still underran every 20-30 s on a 4K software-rendered TV; 96 ms didn't in 30 s runs.
            ("audio_latency", "96"),
            ("input_driver", "wayland"),
            ("input_joypad_driver", "udev"),
            ("input_autodetect_enable", "true"),
            // The stock profiles, or the per-game folder of Couchbox's per-controller maps (see ControllerAutoconfig).
            ("joypad_autoconfig_dir", autoconfigDir ?? ControllerAutoconfig.StockDirInApp),
            ("libretro_info_path", "/app/share/libretro/info"),
            ("assets_directory", "/app/share/libretro/assets/"),
            ("savefile_directory", paths.SavesDir),
            ("savestate_directory", paths.SavesDir),
            // A .7z (or a core that wants a real file) is unpacked by RetroArch before it runs. The game folder is
            // read-only, so give it a place that is always writable: flatpak gives the app its own private /tmp.
            ("cache_directory", "/tmp/couchbox-retroarch-cache"),
            ("sort_savefiles_enable", "false"),
            ("sort_savestates_enable", "false"),
            ("sort_savefiles_by_content_enable", "false"),
            ("sort_savestates_by_content_enable", "false"),
            ("config_save_on_exit", "false"),
            ("quit_press_twice", "false"),
            ("pause_nonactive", "false"),
            ("menu_enable_widgets", "false"),
            ("menu_show_load_content_animation", "false"),
            ("menu_show_core_updater", "false"),
            ("menu_show_online_updater", "false"),
            ("savestate_auto_load", "false"),
            ("savestate_auto_save", "false"),
            ("network_cmd_enable", "false"),
            ("network_remote_enable", "false"),
            ("cloud_sync_enable", "false"),
            ("cheevos_enable", "false"),
            ("discord_enable", "false"),
            ("netplay_public_announce", "false"),
            // No menu: not by keyboard, not by pad, not by pad combination.
            ("input_menu_toggle_gamepad_combo", "0"),
            ("input_menu_toggle", "nul"),
            ("input_menu_toggle_btn", "nul"),
            ("input_menu_toggle_axis", "nul"),
            // Every hotkey needs this key held, and nothing sends it.
            ("input_enable_hotkey", HotkeyGate),
            ("input_enable_hotkey_btn", "nul"),
            ("input_enable_hotkey_axis", "nul"),
            ("input_enable_hotkey_mbtn", "nul"),
            // Player 1 on a keyboard or a TV remote: arrows, Enter is A, Backspace is B.
            ("input_player1_up", "up"),
            ("input_player1_down", "down"),
            ("input_player1_left", "left"),
            ("input_player1_right", "right"),
            ("input_player1_a", "enter"),
            ("input_player1_b", "backspace"),
            ("input_player1_y", "a"),
            ("input_player1_x", "s"),
            ("input_player1_start", "space"),
            ("input_player1_select", "tab"),
            ("input_player1_l", "q"),
            ("input_player1_r", "w"),
            // Controller maps are joypad profiles now (joypad_autoconfig_dir): no core remap may stack on them.
            ("auto_remaps_enable", arcade ? "true" : "false"),
        };
        if (arcade)
        {
            var run = games ?? GamesPaths.Default;
            lines.AddRange(
            [
                // The arcade button layout (a core remap written before the game), and no screen of MAME's that waits for a key.
                ("input_remapping_directory", ArcadeLaunch.RemapDir(run)),
                ("remap_save_on_exit", "false"),
                ("input_remap_sort_by_controller_enable", "false"),
                ("global_core_options", "true"),
                ("core_options_path", ArcadeLaunch.CoreOptionsFile(run)),
                // WHY: the game folder and the run folder are read-only in the sandbox; the saves folder is the one place a game can write.
                ("system_directory", ArcadeLaunch.SystemDir(paths)),
            ]);
        }

        if (n64 is not null)
        {
            var run = games ?? GamesPaths.Default;
            void Put(string key, string value)
            {
                var at = lines.FindIndex(l => l.Key == key);
                if (at >= 0)
                {
                    lines[at] = (key, value);
                }
                else
                {
                    lines.Add((key, value));
                }
            }

            if (n64.Vulkan)
            {
                Put("video_driver", "vulkan");
            }

            foreach (var (key, value) in N64Launch.KeyboardKeys)
            {
                Put(key, value);
            }

            lines.AddRange(
            [
                ("global_core_options", "true"),
                ("core_options_path", N64Launch.CoreOptionsFile(run)),
                // WHY: the game folder and the run folder are read-only in the sandbox; the saves folder is the one place a game can write (memory pak saves).
                ("system_directory", ArcadeLaunch.SystemDir(paths)),
            ]);
        }

        if (loading)
        {
            var run = games ?? GamesPaths.Default;
            lines.AddRange(
            [
                // The Loading card is an overlay RetroArch draws from its first frame; the launcher switches it off with a stdin command
                // once a screenshot (the core's own frame: no GPU readback, so no overlay in it) shows a real picture.
                ("input_overlay_enable", "true"),
                ("input_overlay", LoadingCardFiles.OverlayFile(run)),
                ("input_overlay_opacity", "1.0"),
                ("stdin_cmd_enable", "true"),
                // The file is named after the content, so every request overwrites it. The folder must exist before RetroArch starts.
                ("video_gpu_screenshot", "false"),
                ("auto_screenshot_filename", "false"),
                ("screenshot_directory", LoadingCardFiles.ShotsDir(paths)),
            ]);
        }

        if (playerOne is not null)
        {
            // RetroArch (tasks/task_autodetect.c, reallocate_port_if_needed): 1 = INPUT_DEVICE_RESERVATION_PREFERRED. "vvvv:pppp rest" matches by ids, anything else by exact name.
            lines.Add(("input_player1_device_reservation_type", "1"));
            lines.Add(("input_player1_reserved_device", playerOne.ReservedDevice));
        }

        if (audioDevice is not null && SafeDevice.IsMatch(audioDevice))
        {
            lines.Add(("audio_device", audioDevice));
        }

        foreach (var name in new[]
        {
            "autoconfig", "cheats_applied", "config_override_load", "fast_forward", "patch_applied", "refresh_rate",
            "remap_load", "screenshot", "set_initial_disk", "when_menu_is_alive", "save_state",
        })
        {
            // Diagnostic mode only: the log then shows which profile each controller got ("[Autoconf] ... configured in port N").
            lines.Add(("notification_show_" + name, name == "autoconfig" && verbose ? "true" : "false"));
        }

        var text = new StringBuilder();
        foreach (var (key, value) in lines)
        {
            text.Append(key).Append(" = \"").Append(value).Append("\"\n");
        }

        return text.ToString();
    }

    /// <summary>Writes the file fresh. It is in RAM and belongs to the launcher user.</summary>
    public static void Write(GamesPaths games, AppsPaths paths, string? audioDevice = null, GameEntry? game = null, ControllerMapStore? padMaps = null, bool verbose = false, bool loading = false, PlayerOnePad? playerOne = null, N64Plan? n64 = null)
    {
        Directory.CreateDirectory(games.RunDir);
        // An earlier game's profiles never stay: the folder is cleared, then written only if a controller has a map of its own for this console.
        // (Arcade has its own map too, 0.6.38: its Button 1..6, Coin and Start; the fixed core remap below is applied on top, unchanged.)
        var autoconfig = ControllerAutoconfig.Prepare(games, paths, game, padMaps);
        var arcade = ArcadeLaunch.IsArcade(game);
        if (arcade)
        {
            // Throws when it can't: an arcade game never starts without these, so MAME's own menu can never open.
            ArcadeLaunch.Prepare(games, paths);
        }
        else
        {
            ArcadeLaunch.Clear(games);
        }

        if (n64 is not null)
        {
            // Throws when it can't: a Nintendo 64 game never starts without these, so no core menu can show.
            if (!N64Launch.Prepare(games, n64))
            {
                throw new IOException("could not write the Nintendo 64 core options");
            }

            Directory.CreateDirectory(ArcadeLaunch.SystemDir(paths));
        }
        else
        {
            N64Launch.Clear(games);
        }

        File.WriteAllText(games.ConfigFile, Build(paths, audioDevice, games, autoconfig, verbose, arcade, loading, playerOne, n64));
        // The 0.6.31 core remaps are gone: an old folder of them is removed so nothing stacks on the new profiles.
        try
        {
            var old = Path.Combine(games.RunDir, "remaps");
            if (Directory.Exists(old))
            {
                Directory.Delete(old, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>The command that plays one game.</summary>
public static class GameLaunch
{
    public const string SetprivBinary = "/usr/bin/setpriv";

    /// <summary>
    /// The file and arguments that start flatpak. The launcher service holds CAP_NET_BIND_SERVICE (web settings page) and
    /// children inherit it; flatpak's bubblewrap refuses to run with capabilities, so setpriv clears them first.
    /// Without setpriv it is the plain flatpak start.
    /// </summary>
    public static (string File, string[] Args) Command(string flatpak, string[] flatpakArgs, bool setprivPresent) =>
        setprivPresent
            ? (SetprivBinary, ["--ambient-caps=-all", "--inh-caps=-all", flatpak, .. flatpakArgs])
            : (flatpak, flatpakArgs);

    /// <summary>
    /// The sound test runs python3 from the same flatpak runtime, in the same sandbox as a game, so ALSA behaves the same.
    /// Only the run folder (the script and the chime) is handed in.
    /// </summary>
    public static string[] SoundTestArgs(GamesPaths games, string device) =>
    [
        "run",
        "--installation=couchbox",
        "--nofilesystem=host",
        $"--filesystem={games.RunDir}:ro",
        "--command=python3",
        RetroArchConfig.AppId,
        Path.Combine(games.RunDir, GameSoundTest.ScriptName),
        device,
        Path.Combine(games.RunDir, GameSoundTest.ChimeName),
    ];

    public static string[] FlatpakArgs(GamesPaths games, AppsPaths paths, GameEntry game, bool softwareGraphics, bool verbose = false, string? coreFile = null)
    {
        var args = new List<string>
        {
            "run",
            "--installation=couchbox",
            // The app asks for the whole box. Take that away, then give back exactly what a game needs.
            "--nofilesystem=host",
            $"--filesystem={game.Folder}:ro",
            $"--filesystem={paths.CoresDir}:ro",
            $"--filesystem={paths.SavesDir}",
            $"--filesystem={games.RunDir}:ro",
        };
        args.AddRange(GameEnvironment.PointerArgs);
        if (softwareGraphics)
        {
            args.Add("--env=LIBGL_ALWAYS_SOFTWARE=1");
        }

        args.AddRange(
        [
            RetroArchConfig.AppId,
            "-f",
        ]);
        if (verbose)
        {
            // Only while Diagnostic mode is on: its log (filtered by FlatpakGameRunner) shows the sound and video setup.
            args.Add("--verbose");
        }

        args.AddRange(
        [
            "--config",
            games.ConfigFile,
            "-L",
            Path.Combine(paths.CoresDir, coreFile ?? game.Core),
            game.Path,
        ]);
        return [.. args];
    }
}
