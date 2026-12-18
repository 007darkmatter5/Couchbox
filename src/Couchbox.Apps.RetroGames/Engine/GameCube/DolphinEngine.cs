namespace Couchbox.Launcher.Apps;

/// <summary>Where Dolphin's files live, and what is written there before every game.</summary>
public static class DolphinFiles
{
    public const string AlsaFileName = "dolphin-alsa.conf";
    public const string AlsaDefaultFileName = "dolphin-alsa-default.conf";

    /// <summary>Dolphin's user folder: its memory cards, saves and shader cache stay (with the other saves); its Config folder is written fresh before every game.</summary>
    public static string UserDir(AppsPaths apps) => Path.Combine(apps.SavesDir, "dolphin");

    public static string ConfigDir(AppsPaths apps) => Path.Combine(UserDir(apps), "Config");

    public static string AlsaFile(GamesPaths games) => Path.Combine(games.RunDir, AlsaFileName);

    public static string AlsaDefaultFile(GamesPaths games) => Path.Combine(games.RunDir, AlsaDefaultFileName);

    /// <summary>Dolphin's program inside its flatpak, as the Store installed it: the sign that the emulator is on the box.</summary>
    public static string Program(AppsPaths apps) =>
        Path.Combine(apps.FlatpakDir, "app", DolphinConfig.AppId, "current", "active", "files", "bin", "dolphin-emu");

    public static bool IsInstalled(AppsPaths apps) => File.Exists(Program(apps));

    /// <summary>
    /// Writes the whole Config folder again, so nothing an earlier game or Dolphin itself left (a profile, a window position, a question it has not asked yet)
    /// stays. Throws <see cref="IOException"/> when it can't: the game then does not start, because Dolphin without these files asks questions.
    /// </summary>
    public static void Write(GamesPaths games, AppsPaths apps, IReadOnlyList<DolphinPad> pads, int resolution, string? audioDevice)
    {
        try
        {
            var config = ConfigDir(apps);
            if (Directory.Exists(config))
            {
                Directory.Delete(config, recursive: true);
            }

            Directory.CreateDirectory(config);
            var alsa = DolphinConfig.IsSafeAudioDevice(audioDevice);
            File.WriteAllText(Path.Combine(config, "Dolphin.ini"), DolphinConfig.DolphinIni(pads.Count));
            File.WriteAllText(Path.Combine(config, "GFX.ini"), DolphinConfig.GfxIni(resolution));
            File.WriteAllText(Path.Combine(config, "GCPadNew.ini"), DolphinConfig.GcPadIni(pads));
            File.WriteAllText(Path.Combine(config, "Hotkeys.ini"), DolphinConfig.HotkeysIni());
            File.WriteAllText(Path.Combine(config, "WiimoteNew.ini"), string.Concat(Enumerable.Range(1, 4).Select(n => DolphinConfig.EmptyProfile("Wiimote" + n))));
            File.WriteAllText(Path.Combine(config, "GCKeyNew.ini"), DolphinConfig.EmptyProfile("GCKeyboard1"));
            Directory.CreateDirectory(games.RunDir);
            if (alsa)
            {
                File.WriteAllText(AlsaDefaultFile(games), DolphinConfig.AlsaDefaultConf(audioDevice!));
                File.WriteAllText(AlsaFile(games), DolphinConfig.AlsaConf(AlsaDefaultFile(games)));
            }
            else
            {
                foreach (var old in new[] { AlsaFile(games), AlsaDefaultFile(games) })
                {
                    if (File.Exists(old))
                    {
                        File.Delete(old);
                    }
                }
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or PlatformNotSupportedException)
        {
            throw new IOException("could not write Dolphin's settings", e);
        }
    }

    /// <summary>The flatpak arguments that start one game: the sandbox shows only the game's folder, Dolphin's own folder and the run folder, and the X11 display of the compositor.</summary>
    public static string[] FlatpakArgs(GamesPaths games, AppsPaths apps, GameEntry game, bool softwareGraphics, bool alsa)
    {
        var args = new List<string>
        {
            "run",
            "--installation=couchbox",
            // The app asks to see the whole box (host:ro). Take that away, then give back exactly what a game needs.
            "--nofilesystem=host",
            $"--filesystem={game.Folder}:ro",
            $"--filesystem={UserDir(apps)}",
            $"--filesystem={games.RunDir}:ro",
            // Dolphin always draws through X11 (the compositor, cage, runs an X server for it on demand).
            "--socket=x11",
        };
        args.AddRange(GameEnvironment.PointerArgs);
        if (softwareGraphics)
        {
            args.Add("--env=LIBGL_ALWAYS_SOFTWARE=1");
        }

        if (alsa)
        {
            args.Add("--env=ALSA_CONFIG_PATH=" + AlsaFile(games));
        }

        args.AddRange(
        [
            DolphinConfig.AppId,
            "--user=" + UserDir(apps),
            // Batch: no Dolphin window, only the game; Dolphin ends when the game ends.
            "--batch",
            "--exec=" + game.Path,
        ]);
        return [.. args];
    }

    /// <summary>The X display the compositor serves (":0" when its socket is there), or null.</summary>
    public static string? XDisplay(string socketDir = "/tmp/.X11-unix")
    {
        try
        {
            if (!Directory.Exists(socketDir))
            {
                return null;
            }

            var socket = Directory.EnumerateFileSystemEntries(socketDir, "X*")
                .Select(Path.GetFileName)
                .Where(n => n is { Length: > 1 } && n[1..].All(char.IsAsciiDigit))
                .OrderBy(n => int.Parse(n![1..], System.Globalization.CultureInfo.InvariantCulture))
                .FirstOrDefault();
            return socket is null ? null : ":" + socket[1..];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// The Dolphin runner of Retro Games 1.3 (GameCube): standalone Dolphin from its flatpak, started hidden and full screen on Vulkan with the configuration written
/// here before every game, so no Dolphin menu, dialog or window ever shows. The shared game session ends it with Guide, Home or the leave-game combination.
/// </summary>
public sealed class DolphinEngine(AppsPaths apps, ControllerMapStore? padMaps = null, Func<int>? resolution = null, string x11SocketDir = "/tmp/.X11-unix") : IGameEngine
{
    public const string SupervisorShell = "/bin/sh";

    /// <summary>Runs the command given as arguments; on TERM, INT or HUP it ends Dolphin's sandbox (flatpak kill) and the command, then leaves.</summary>
    public const string Supervisor = "\"$@\" & pid=$!; trap 'flatpak kill " + DolphinConfig.AppId + " >/dev/null 2>&1; kill \"$pid\" 2>/dev/null' TERM INT HUP; wait \"$pid\"";

    public string Id => DolphinConfig.EngineId;

    public bool SupportsLoadingCard => false;

    public bool Handles(GameEntry game) => game.Engine == DolphinConfig.EngineId;

    public bool IsInstalled(GameSystem system) => system.Engine == DolphinConfig.EngineId && DolphinFiles.IsInstalled(apps);

    /// <summary>The controllers on the ports: player one first (the pad last used in the launcher), then the rest in the order the kernel lists them; at most four.</summary>
    public static IReadOnlyList<DolphinPad> Pads(IReadOnlyList<DetectedController> connected, PlayerOnePad? playerOne, ControllerMapStore? store, SystemPad pad)
    {
        bool IsPlayerOne(DetectedController c) =>
            playerOne is not null
            && ((playerOne.Ids is { } ids && string.Equals(ids, c.Key.Vendor + ":" + c.Key.Product, StringComparison.OrdinalIgnoreCase))
                || (playerOne.Ids is null && playerOne.Name is { } name && name == c.Key.Name));

        var records = store?.LoadAll() ?? [];
        var ordered = connected.OrderBy(c => IsPlayerOne(c) ? 0 : 1).ThenBy(c => c.Event).ToList();
        var result = new List<DolphinPad>();
        foreach (var c in ordered)
        {
            var map = records.FirstOrDefault(r => r.Key == c.Key)?.Maps.GetValueOrDefault(pad.SystemId) ?? ControllerMap.StartFor(pad, c.Key);
            for (var i = 0; i < Math.Max(1, c.Count) && result.Count < DolphinConfig.Ports; i++)
            {
                result.Add(new DolphinPad(c.Key, i, map));
            }
        }

        return result;
    }

    public GameCommand? Prepare(GameLaunchRequest request)
    {
        if (!DolphinFiles.IsInstalled(apps))
        {
            return null;
        }

        var pad = GameCubePack.GamePad;
        var pads = Pads(ControllerDevices.Scan(request.Games.ProcInputDevices), request.PlayerOne, padMaps, pad);
        var factor = Math.Clamp(resolution?.Invoke() ?? 1, 1, 8);
        request.Log($"couchbox-games: GameCube game, Dolphin, picture {factor}x, {pads.Count} controller(s)");
        // Throws IOException when the settings can't be written: the game does not start (Dolphin without them asks questions).
        DolphinFiles.Write(request.Games, apps, pads, factor, request.AudioDevice);
        var alsa = DolphinConfig.IsSafeAudioDevice(request.AudioDevice);
        var args = DolphinFiles.FlatpakArgs(request.Games, apps, request.Game, request.SoftwareGraphics, alsa);
        var (file, startArgs) = GameLaunch.Command(GamePlayer.FlatpakBinary, args, request.SetprivPresent);
        // Dolphin does not leave when it is only asked to stop (and "flatpak run" itself goes first, so the session never gets to its flatpak kill): a small
        // supervisor starts the command and, when the session asks it to stop, kills Dolphin's sandbox itself.
        string[] supervised = ["-c", Supervisor, "dolphin-run", file, .. startArgs];
        var environment = new Dictionary<string, string>(request.Environment);
        if (DolphinFiles.XDisplay(x11SocketDir) is { } display)
        {
            environment["DISPLAY"] = display;
        }

        return new GameCommand(SupervisorShell, supervised, environment, DolphinConfig.AppId);
    }
}
