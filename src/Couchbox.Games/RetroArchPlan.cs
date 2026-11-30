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
        string autoconfigDirectory)
    {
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
        File.WriteAllText(systemConfig, SystemConfig(scale));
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

    public static string QuitCommands => "SAVE_STATE\nQUIT\n";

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
        stdin_cmd_enable = "true"
        system_directory = "{Path.Combine(Directory.GetParent(dataRoot)!.FullName, "bios")}"
        rewind_enable = "false"
        cheats_enable = "false"
        netplay_mitm_server = ""
        """;

    private static string SystemConfig(int scale) =>
        $"""
        aspect_ratio_index = "22"
        video_scale_integer = "false"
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
