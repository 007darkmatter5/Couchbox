using System.Security.Cryptography;

namespace Couchbox.Games;

/// <summary>
/// The RetroArch command and the configs written onto /var. Play stays on the
/// share path until a finished cache copy exists. The menu is unbound.
/// </summary>
public static class RetroArchPlan
{
    public const string BiosSentence = "Add the BIOS file to the BIOS folder on the game shelf, then come back.";
    public const string UnsortedSentence = "Couchbox doesn't know this system. It is listed under Unsorted.";
    public const string NotReadySentence = "This system isn't ready on this box yet.";
    public const string LiteSentence = "This box has no graphics chip for that system.";
    public const string MissingRetroArch = "RetroArch is not on this box yet.";

    public const string NotPlayableSentence = BoardPlay.NotPlayable;

    private static readonly HashSet<string> Heavy = new(StringComparer.OrdinalIgnoreCase)
    {
        "n64", "gc", "wii", "segacd", "saturn", "dreamcast", "psx", "ps2", "psp",
        "pcecd", "arcade", "mame", "dos", "n3ds",
    };

    private static readonly Dictionary<string, string> CoreFile = new(StringComparer.Ordinal)
    {
        ["Mesen"] = "mesen_libretro.so",
        ["Snes9x"] = "snes9x_libretro.so",
        ["Gambatte"] = "gambatte_libretro.so",
        ["mGBA"] = "mgba_libretro.so",
        ["Mupen64Plus-Next"] = "mupen64plus_next_libretro.so",
        ["melonDS"] = "melonds_libretro.so",
        ["Dolphin"] = "dolphin_libretro.so",
        ["Genesis Plus GX"] = "genesis_plus_gx_libretro.so",
        ["PicoDrive"] = "picodrive_libretro.so",
        ["Beetle Saturn"] = "mednafen_saturn_libretro.so",
        ["Flycast"] = "flycast_libretro.so",
        ["SwanStation"] = "swanstation_libretro.so",
        ["PCSX2"] = "pcsx2_libretro.so",
        ["PPSSPP"] = "ppsspp_libretro.so",
        ["Beetle PCE Fast"] = "mednafen_pce_fast_libretro.so",
        ["Beetle PCE"] = "mednafen_pce_libretro.so",
        ["FinalBurn Neo"] = "fbneo_libretro.so",
        ["MAME"] = "mame_libretro.so",
        ["Stella"] = "stella_libretro.so",
        ["DOSBox-Pure"] = "dosbox_pure_libretro.so",
        ["Beetle VB"] = "mednafen_vb_libretro.so",
        ["Beetle Cygne"] = "mednafen_wswan_libretro.so",
        ["Beetle NeoPop"] = "mednafen_ngp_libretro.so",
        ["ProSystem"] = "prosystem_libretro.so",
        ["Handy"] = "handy_libretro.so",
        ["Gearcoleco"] = "gearcoleco_libretro.so",
    };

    public static bool IsHeavy(string systemId) => Heavy.Contains(systemId);

    public static IReadOnlyCollection<string> CoreLibraries => CoreFile.Values;

    public static string? CoreLibrary(string coreName) =>
        coreName.Length == 0 ? null : CoreFile.TryGetValue(coreName, out var file) ? file : null;

    public static LaunchPlan Create(
        LibraryGame game,
        GameSystem? system,
        string libraryRoot,
        string dataRoot,
        bool lite,
        string retroarchPath,
        IEnumerable<string> coreDirectories,
        string autoconfigDirectory,
        string? board = null)
    {
        if (BoardPlay.IsBlocked(board, game.SystemId))
        {
            return LaunchPlan.Blocked(NotPlayableSentence);
        }

        if (game.SystemId.Equals("unsorted", StringComparison.OrdinalIgnoreCase) || system is null || system.Core.Length == 0)
        {
            return LaunchPlan.Blocked(game.SystemId == "unsorted" ? UnsortedSentence : NotReadySentence);
        }

        if (game.BiosNeeded)
        {
            return LaunchPlan.Blocked(BiosSentence);
        }

        if (lite && IsHeavy(game.SystemId))
        {
            return LaunchPlan.Blocked(LiteSentence);
        }

        var library = CoreLibrary(system.Core);
        var corePath = library is null ? null : FindCore(coreDirectories, library);
        if (corePath is null)
        {
            return LaunchPlan.Blocked(NotReadySentence);
        }

        if (!File.Exists(retroarchPath))
        {
            return LaunchPlan.Blocked(MissingRetroArch);
        }

        var content = ContentPath(game, libraryRoot, dataRoot, out var damaged);
        if (content is null)
        {
            return LaunchPlan.Blocked(damaged
                ? RomCache.DamagedLine
                : "This one isn't stored on the box, and the shelf isn't answering.");
        }

        // RetroArch names the state after the content file. A share path and a
        // cache path would otherwise be two different saves for one game.
        content = StableContent(dataRoot, game.Id, content);

        var version = CoreVersion(corePath);
        var saveDir = Path.Combine(dataRoot, "saves", "default", game.Id);
        var stateDir = Path.Combine(dataRoot, "states", "default", game.Id, version);
        Directory.CreateDirectory(saveDir);
        Directory.CreateDirectory(stateDir);
        var configDir = Path.Combine(dataRoot, "retroarch");
        var systemConfig = Path.Combine(configDir, "systems", game.SystemId + ".cfg");
        var baseConfig = Path.Combine(configDir, "couchbox.cfg");
        Directory.CreateDirectory(Path.GetDirectoryName(systemConfig)!);
        var scale = game.SystemId is "psx" or "psp" ? 2 : 1;
        File.WriteAllText(baseConfig, BaseConfig(lite, autoconfigDirectory, dataRoot));
        // One file name for every session. RetroArch otherwise switches to a
        // content hash after the core starts, and slot 0 of the ROM name is empty.
        var stateFile = UnifyState(stateDir);
        File.WriteAllText(systemConfig, SystemConfig(scale, stateDir, saveDir, HasState(stateDir)));
        var resume = HasState(stateDir);
        var args = new List<string>
        {
            "-f",
            "-L", corePath,
            "--config", baseConfig,
            "--appendconfig", systemConfig,
            content,
        };
        return new LaunchPlan(true, null, retroarchPath, args, stateDir, resume, "SAVE_STATE\nQUIT\n", resume ? "LOAD_STATE\n" : "");
    }

    public const int CommandPort = 55355;

    public const string SaveCommand = "SAVE_STATE\n";

    /// <summary>How long a slow box may take before the core will accept LOAD_STATE.</summary>
    public static readonly TimeSpan ResumeWait = TimeSpan.FromSeconds(45);

    /// <summary>
    /// A log line that means the core has the game. GET_STATUS is not used:
    /// RetroArch 1.20 segfaults when that UDP command arrives.
    /// </summary>
    public static bool CoreReadyLine(string? line) =>
        !string.IsNullOrEmpty(line)
        && (line.Contains("SET_INPUT_DESCRIPTORS", StringComparison.Ordinal)
            || line.Contains("Loading content file", StringComparison.Ordinal));

    public const string ResumeMissed = "Couldn't pick up where you left off, starting from the beginning.";

    /// <summary>On-screen notice. RetroArch shows the words after SHOW_MSG.</summary>
    public static string ShowResumeMissed => "SHOW_MSG " + ResumeMissed + "\n";

    /// <summary>RetroArch's own success line. It can appear even when the load then fails.</summary>
    public static bool LoadedStateOsd(string? line) =>
        !string.IsNullOrEmpty(line)
        && line.Contains("Loaded state from slot", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Watches RetroArch's log for a real load of our state file.
    /// A save also logs "Loading state" while it copies the old file into
    /// the undo buffer. That line is not a resume.
    /// </summary>
    public sealed class StateLoadWatch
    {
        private readonly object _gate = new();
        private bool _backup;

        public bool Loaded
        {
            get { lock (_gate) return _loaded; }
        }

        public bool Failed
        {
            get { lock (_gate) return _failed; }
        }

        private bool _loaded;
        private bool _failed;

        public void Reset()
        {
            lock (_gate)
            {
                _backup = false;
                _loaded = false;
                _failed = false;
            }
        }

        public void Note(string? line)
        {
            if (string.IsNullOrEmpty(line))
            {
                return;
            }

            lock (_gate)
            {
                if (line.Contains("Saving to backup buffer", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("File already exists", StringComparison.OrdinalIgnoreCase))
                {
                    _backup = true;
                    return;
                }

                var ours = line.Contains("couchbox.state", StringComparison.Ordinal);
                if (line.Contains("Failed to load state", StringComparison.OrdinalIgnoreCase))
                {
                    // The failure often follows "Loading state …, N bytes" and
                    // does not repeat the file name. That load did not happen.
                    if (ours || _loaded)
                    {
                        _loaded = false;
                        _failed = true;
                    }

                    _backup = false;
                    return;
                }

                if (!line.Contains("Loading state", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (ours && !_backup && !line.Contains(", 0 bytes", StringComparison.Ordinal))
                {
                    _loaded = true;
                }

                _backup = false;
            }
        }
    }

    public const string QuitCommand = "QUIT\n";

    public static string QuitCommands => SaveCommand + QuitCommand;

    /// <summary>
    /// A state file RetroArch has already written. A later save has to be newer than this
    /// before it counts, or an exit would quit while the new file is still being written.
    /// </summary>
    public readonly record struct StateSnapshot(string? Path, long Size, DateTime WrittenUtc)
    {
        public static StateSnapshot Missing => new(null, 0, DateTime.MinValue);
    }

    public static StateSnapshot CaptureState(string? directory)
    {
        var path = NewestState(directory);
        if (path is null)
        {
            return StateSnapshot.Missing;
        }

        try
        {
            var info = new FileInfo(path);
            return new StateSnapshot(path, info.Length, info.LastWriteTimeUtc);
        }
        catch (IOException)
        {
            return StateSnapshot.Missing;
        }
    }

    /// <summary>
    /// True once a non-empty state file is newer than <paramref name="baseline"/> and has kept the same size.
    /// </summary>
    public static bool StateSettled(StateSnapshot current, StateSnapshot observed, StateSnapshot baseline, TimeSpan stableFor, TimeSpan elapsed) =>
        current.Path is not null
        && current.Size > 0
        && current.Path == observed.Path
        && current.Size == observed.Size
        && current.WrittenUtc == observed.WrittenUtc
        && NewerThan(current, baseline)
        && elapsed >= stableFor;

    public static bool NewerThan(StateSnapshot current, StateSnapshot baseline) =>
        current.Path is not null
        && (baseline.Path is null
            || !string.Equals(current.Path, baseline.Path, StringComparison.Ordinal)
            || current.WrittenUtc > baseline.WrittenUtc
            || current.Size != baseline.Size);

    public static async Task<bool> WaitForSettledState(string? directory, StateSnapshot baseline, TimeSpan budget, TimeSpan settle)
    {
        var deadline = DateTimeOffset.UtcNow + budget;
        var observed = StateSnapshot.Missing;
        var changedAt = DateTimeOffset.UtcNow;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var current = CaptureState(directory);
            var now = DateTimeOffset.UtcNow;
            if (StateSettled(current, observed, baseline, settle, now - changedAt))
            {
                return true;
            }

            if (current.Path != observed.Path || current.Size != observed.Size || current.WrittenUtc != observed.WrittenUtc)
            {
                observed = current;
                changedAt = now;
            }

            var left = deadline - now;
            if (left <= TimeSpan.Zero)
            {
                break;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(100, left.TotalMilliseconds)));
        }

        return false;
    }

    /// <summary>The only savestate path Play and resume use.</summary>
    public static string StateFile(string stateDirectory) => Path.Combine(stateDirectory, "couchbox.state");

    /// <summary>Last save that was fsynced. Used when the live file is empty or will not load.</summary>
    public static string GoodStateFile(string stateDirectory) => Path.Combine(stateDirectory, "couchbox.state.good");

    public static bool UsableState(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length > 0;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Fsync the live save and keep a second copy. RetroArch does not fsync,
    /// so a power cut can leave couchbox.state empty.
    /// </summary>
    public static void SealState(string stateDirectory)
    {
        var canonical = StateFile(stateDirectory);
        if (!UsableState(canonical))
        {
            return;
        }

        DurableFile.SyncFile(canonical);
        DurableFile.Copy(canonical, GoodStateFile(stateDirectory));
    }

    /// <summary>
    /// Put the known-good copy in place of a save that did not load.
    /// Returns false when there is no different copy to try.
    /// </summary>
    public static bool ReplaceWithGoodCopy(string stateDirectory)
    {
        var canonical = StateFile(stateDirectory);
        var good = GoodStateFile(stateDirectory);
        if (!UsableState(good))
        {
            return false;
        }

        if (UsableState(canonical) && SameBytes(canonical, good))
        {
            return false;
        }

        DurableFile.Copy(good, canonical);
        return true;
    }

    private static bool SameBytes(string left, string right)
    {
        var a = File.ReadAllBytes(left);
        var b = File.ReadAllBytes(right);
        return a.AsSpan().SequenceEqual(b);
    }

    /// <summary>
    /// Keep <see cref="StateFile"/> as the newest state in the directory.
    /// A share session writes nestest.state and a later cache session writes
    /// the hash name. The newer of those is the one resume should load.
    /// </summary>
    public static string UnifyState(string stateDirectory)
    {
        Directory.CreateDirectory(stateDirectory);
        var canonical = StateFile(stateDirectory);
        var newest = NewestState(stateDirectory);
        if (newest is null || string.Equals(newest, canonical, StringComparison.OrdinalIgnoreCase))
        {
            return canonical;
        }

        // An empty file can be newer than the last good save. It is not a save.
        var newer = !UsableState(canonical);
        if (!newer)
        {
            newer = File.GetLastWriteTimeUtc(newest) > File.GetLastWriteTimeUtc(canonical);
        }

        if (newer)
        {
            DurableFile.Copy(newest, canonical);
        }

        return canonical;
    }

    /// <summary>
    /// A link whose name does not change when play moves from the share to the cache.
    /// RetroArch builds the state file from this name.
    /// </summary>
    public static string StableContent(string dataRoot, string gameId, string realPath)
    {
        var extension = Path.GetExtension(realPath);
        if (string.IsNullOrEmpty(extension))
        {
            extension = ".bin";
        }

        var safeId = new string(gameId.Where(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_').ToArray());
        if (safeId.Length == 0)
        {
            safeId = "game";
        }

        var dir = Path.Combine(dataRoot, "play", safeId);
        Directory.CreateDirectory(dir);
        var link = Path.Combine(dir, "couchbox" + extension);
        var full = Path.GetFullPath(realPath);
        try
        {
            File.Delete(link);
            File.CreateSymbolicLink(link, full);
            return link;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return full;
        }
    }

    public static string? NewestState(string? directory)
    {
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return null;
        }

        string? best = null;
        var bestTime = DateTime.MinValue;
        foreach (var file in Directory.EnumerateFiles(directory, "*.state*", SearchOption.AllDirectories))
        {
            DateTime written;
            try
            {
                written = File.GetLastWriteTimeUtc(file);
            }
            catch (IOException)
            {
                continue;
            }

            if (!UsableState(file))
            {
                continue;
            }

            if (best is null || written >= bestTime)
            {
                best = file;
                bestTime = written;
            }
        }

        return best;
    }

    private static string? ContentPath(LibraryGame game, string libraryRoot, string dataRoot, out bool damaged)
    {
        damaged = false;
        var rom = game.Roms.FirstOrDefault(item => item.Role is "primary" or "disc") ?? game.Roms.FirstOrDefault();
        if (rom is null || string.IsNullOrEmpty(rom.RelativePath))
        {
            return null;
        }

        if (rom.CacheComplete && !string.IsNullOrEmpty(rom.CachePath) && File.Exists(rom.CachePath))
        {
            if (RomCache.HashMatchesName(rom.CachePath))
            {
                return rom.CachePath;
            }

            try
            {
                File.Delete(rom.CachePath);
            }
            catch (IOException)
            {
            }

            damaged = true;
        }

        var relative = rom.RelativePath.Split('#')[0];
        var playlist = Directory.Exists(Path.Combine(dataRoot, "playlists"))
            ? Directory.EnumerateFiles(Path.Combine(dataRoot, "playlists"), "*.m3u")
                .FirstOrDefault(file => File.ReadAllText(file).Contains(Path.GetFileName(relative), StringComparison.Ordinal))
            : null;
        if (playlist is not null && File.Exists(playlist))
        {
            damaged = false;
            return playlist;
        }

        var full = Path.Combine(libraryRoot, relative.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(full))
        {
            damaged = false;
            return full;
        }

        return null;
    }

    private static string BaseConfig(bool lite, string autoconfigDirectory, string dataRoot) =>
        $"""
        video_fullscreen = "true"
        video_driver = "{(lite ? "gl" : "vulkan")}"
        video_scale_integer = "false"
        video_shader_enable = "false"
        audio_sync = "true"
        input_joypad_driver = "udev"
        input_autodetect_enable = "true"
        joypad_autoconfig_dir = "{autoconfigDirectory}"
        input_menu_toggle_btn = "nul"
        input_menu_toggle_gamepad_combo = "0"
        menu_show_start_screen = "false"
        content_show_settings = "0"
        quick_menu_show_resume_content = "false"
        core_info_savestate_bypass = "true"
        quit_press_twice = "false"
        stdin_cmd_enable = "true"
        network_cmd_enable = "true"
        network_cmd_port = "{CommandPort}"
        log_verbosity = "true"
        sort_savestates_enable = "false"
        sort_savestates_by_content_enable = "false"
        system_directory = "{Path.Combine(Directory.GetParent(dataRoot)!.FullName, "bios")}"
        rewind_enable = "false"
        cheats_enable = "false"
        netplay_mitm_server = ""
        """;

    private static string SystemConfig(int scale, string stateDir, string saveDir, bool resume) =>
        $"""
        aspect_ratio_index = "22"
        video_scale_integer = "false"
        savestate_directory = "{stateDir}"
        savefile_directory = "{saveDir}"
        savestate_auto_load = "false"
        savestate_auto_save = "true"
        {(scale == 2 ? "swanstation_GPU_ResolutionScale = \"2\"\nppsspp_internal_resolution = \"2\"" : "")}
        """;

    private static string? FindCore(IEnumerable<string> directories, string file)
    {
        foreach (var directory in directories)
        {
            var path = Path.Combine(directory, file);
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    private static string CoreVersion(string corePath)
    {
        using var stream = File.OpenRead(corePath);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    private static bool HasState(string stateDir) =>
        Directory.Exists(stateDir) && Directory.EnumerateFiles(stateDir, "*.state*").Any();
}

public sealed record LaunchPlan(
    bool CanPlay,
    string? Reason,
    string RetroArch,
    IReadOnlyList<string> Arguments,
    string StateDirectory,
    bool ResumeAvailable,
    string QuitCommands,
    string LoadCommands)
{
    public static LaunchPlan Blocked(string reason) =>
        new(false, reason, "", [], "", false, RetroArchPlan.QuitCommands, "");
}
