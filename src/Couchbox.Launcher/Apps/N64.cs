using System.Globalization;
using System.Text;
using System.Text.Json;
using Couchbox.Launcher.Hardware;

namespace Couchbox.Launcher.Apps;

/// <summary>Where the Nintendo 64 bits of Retro Games are named (the catalog's system id and the data files' names).</summary>
public static class N64Systems
{
    public const string Id = "n64";

    public static bool IsN64(GameEntry? game) => game is not null && game.SystemId == Id;
}

/// <summary>The two Nintendo 64 emulators Retro Games has (libretro cores pinned in the catalog, see <see cref="GameSystem.FallbackCore"/>).</summary>
public enum N64Core
{
    /// <summary>ParaLLEl N64 with ParaLLEl-RDP on Vulkan: the accurate one, the default on a PC with working Vulkan.</summary>
    ParaLLEl,

    /// <summary>Mupen64Plus-Next with GLideN64 on OpenGL: the fallback (known problem games, no Vulkan) and the only one on a Pi.</summary>
    Mupen,
}

/// <summary>What the first 64 bytes of a Nintendo 64 game say about it (see <see cref="N64Rom"/>).</summary>
public sealed record N64Header(string Title, string Code, string Crc)
{
    /// <summary>The 3 letters of the game's id without its region letter ("NFU" for Conker's Bad Fur Day in any region); empty when the header has none.</summary>
    public string GameId => Code.Length >= 3 ? Code[..3] : string.Empty;
}

/// <summary>
/// Reads the header of a Nintendo 64 game file. The same game comes in three byte orders: .z64 (big-endian, the one the console reads),
/// .v64 (every pair of bytes swapped) and .n64 (every 4 bytes reversed). The cores play all three by themselves; this only turns the
/// first 64 bytes into the big-endian order so the title and the id can be read whatever the file is.
/// </summary>
public static class N64Rom
{
    public const int HeaderBytes = 0x40;

    /// <summary>The byte order the first word shows, or null when it is none of the three.</summary>
    public static string? ByteOrder(ReadOnlySpan<byte> head)
    {
        if (head.Length < 4)
        {
            return null;
        }

        return (head[0], head[1], head[2], head[3]) switch
        {
            (0x80, 0x37, 0x12, 0x40) => "z64",
            (0x37, 0x80, 0x40, 0x12) => "v64",
            (0x40, 0x12, 0x37, 0x80) => "n64",
            _ => null,
        };
    }

    /// <summary>The header of the first <see cref="HeaderBytes"/> bytes of a file in any of the three orders; null when it is not a Nintendo 64 game.</summary>
    public static N64Header? Parse(ReadOnlySpan<byte> head)
    {
        if (head.Length < HeaderBytes || ByteOrder(head) is not { } order)
        {
            return null;
        }

        var b = new byte[HeaderBytes];
        for (var i = 0; i < HeaderBytes; i++)
        {
            // The byte at big-endian position i, whichever way the file stores it.
            var at = order switch
            {
                "v64" => i ^ 1,
                "n64" => i ^ 3,
                _ => i,
            };
            b[i] = head[at];
        }

        var title = new string(b.Skip(0x20).Take(20).Select(c => c is >= 0x20 and < 0x7f ? (char)c : ' ').ToArray()).Trim();
        var code = new string(b.Skip(0x3B).Take(4).Select(c => c is >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9' ? (char)c : ' ').ToArray()).Trim();
        var crc = Convert.ToHexString(b, 0x10, 4) + "-" + Convert.ToHexString(b, 0x14, 4);
        return new N64Header(title, code, crc);
    }

    /// <summary>The header of a file on disk; null when it can't be read or is not a game. Reads 64 bytes only (a NAS never streams the game just to list it).</summary>
    public static N64Header? ReadHeader(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var head = new byte[HeaderBytes];
            var read = 0;
            while (read < head.Length)
            {
                var n = stream.Read(head, read, head.Length - read);
                if (n <= 0)
                {
                    return null;
                }

                read += n;
            }

            return Parse(head);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>One game of the Mupen-only list: any of its id, its title (as written in the game's header) or its CRC pair matches.</summary>
public sealed record N64ListedGame(string? Id, string? Title, string? Crc, string? Note)
{
    public bool Matches(N64Header header) =>
        (!string.IsNullOrEmpty(Id) && header.GameId.Length > 0 && string.Equals(Id, header.GameId, StringComparison.OrdinalIgnoreCase))
        || (!string.IsNullOrEmpty(Title) && string.Equals(Title.Trim(), header.Title, StringComparison.OrdinalIgnoreCase))
        || (!string.IsNullOrEmpty(Crc) && string.Equals(Crc, header.Crc, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The small list of games that play better on Mupen64Plus-Next than on ParaLLEl: the image's /usr/share/couchbox/n64-games.json
/// ({"version":1,"mupenOnly":[{"id":"NFU","title":"...","crc":"...","note":"..."}]}) plus the same file in the Retro Games config folder
/// (added to it, so a game can be added without a new image). Strict: a missing, big or odd file is an empty list.
/// </summary>
public sealed class N64GameList(IReadOnlyList<N64ListedGame> mupenOnly)
{
    public const int MaxBytes = 64 * 1024;
    public const int MaxGames = 500;

    public static N64GameList Empty { get; } = new([]);

    public IReadOnlyList<N64ListedGame> MupenOnly => mupenOnly;

    public bool NeedsMupen(N64Header? header) => header is not null && mupenOnly.Any(g => g.Matches(header));

    public static N64GameList Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var v) || v.ValueKind != JsonValueKind.Number || v.GetInt32() != 1
                || !root.TryGetProperty("mupenOnly", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return Empty;
            }

            string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            var games = new List<N64ListedGame>();
            foreach (var e in list.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object || games.Count >= MaxGames)
                {
                    continue;
                }

                var game = new N64ListedGame(Text(e, "id"), Text(e, "title"), Text(e, "crc"), Text(e, "note"));
                if (!string.IsNullOrWhiteSpace(game.Id) || !string.IsNullOrWhiteSpace(game.Title) || !string.IsNullOrWhiteSpace(game.Crc))
                {
                    games.Add(game);
                }
            }

            return new N64GameList(games);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            return Empty;
        }
    }

    public static N64GameList Load(params string[] paths)
    {
        var games = new List<N64ListedGame>();
        foreach (var path in paths)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Exists && info.Length <= MaxBytes)
                {
                    games.AddRange(Parse(File.ReadAllText(path)).MupenOnly);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        return new N64GameList(games);
    }
}

/// <summary>Which core plays a game and why (the why goes to the log), and the picture size it draws at.</summary>
/// <param name="Resolution">The upscaling factor, 1 to 8 ("4x" in the data file).</param>
public sealed record N64Plan(N64Core Core, string CoreFile, string Why, int Resolution)
{
    public bool Vulkan => Core == N64Core.ParaLLEl;
}

/// <summary>Picks the core. ParaLLEl is the default on a PC; Mupen64Plus-Next is used on a Pi, where Vulkan can't be used, and for a game on the Mupen-only list.</summary>
public static class N64Cores
{
    public const string DefaultResolution = "2x";

    /// <summary>ParaLLEl-RDP needs a working Vulkan 1.1 device: a real graphics chip that passed the draw test, not a software renderer.</summary>
    public static bool ParaLLElUsable(HardwareProfile? hardware)
    {
        if (hardware is null || !hardware.VulkanUsable)
        {
            return false;
        }

        // "1.4.309": anything below 1.1 can't run it. An unreadable version is taken as fine (the draw test passed).
        var version = hardware.Gpu.VulkanVersion;
        if (version is { Length: > 0 } && Version.TryParse(version, out var v))
        {
            return v >= new Version(1, 1);
        }

        return true;
    }

    /// <summary>
    /// The core for one game. <paramref name="board"/> is "pc", "pi4" or "pi5" (the image's own word; anything else counts as a PC).
    /// With no hardware result yet the safe one, Mupen, is used. A core file that is not on the box is never chosen when the other one is.
    /// </summary>
    public static (N64Core Core, string Why) Choose(string? board, HardwareProfile? hardware, N64Header? header, N64GameList list)
    {
        if (board is "pi4" or "pi5")
        {
            return (N64Core.Mupen, "this is a Raspberry Pi: Mupen64Plus-Next only");
        }

        if (hardware is null)
        {
            return (N64Core.Mupen, "no hardware check result yet");
        }

        if (!ParaLLElUsable(hardware))
        {
            return (N64Core.Mupen, $"Vulkan is not usable here (vulkan={hardware.Gpu.Vulkan}, draw test={hardware.Gpu.DrawTest})");
        }

        if (list.NeedsMupen(header))
        {
            return (N64Core.Mupen, "this game is on the Mupen-only list");
        }

        return (N64Core.ParaLLEl, "Vulkan works and the game is not on the Mupen-only list");
    }

    /// <summary>"4x" to 4; anything else is the default.</summary>
    public static int Factor(string? resolution)
    {
        var text = (resolution ?? DefaultResolution).Trim().TrimEnd('x', 'X');
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 8 ? n : Factor(DefaultResolution);
    }

    /// <summary>
    /// The whole decision for a game: core, file and resolution. <paramref name="coreThere"/> says whether a core file is on the box. Null for
    /// a system that has no fallback core (not a Nintendo 64 game).
    /// </summary>
    public static N64Plan? Plan(GameEntry game, GameSystem? system, string? board, HardwareProfile? hardware, SystemNeeds? needs, N64GameList list, Func<string, bool> coreThere, Func<string, N64Header?>? header = null)
    {
        if (!N64Systems.IsN64(game) || system?.FallbackCore is not { } mupenFile)
        {
            return null;
        }

        var head = (header ?? N64Rom.ReadHeader)(game.Path);
        var (core, why) = Choose(board, hardware, head, list);
        var file = core == N64Core.ParaLLEl ? system.Core : mupenFile;
        if (!coreThere(file))
        {
            var other = core == N64Core.ParaLLEl ? mupenFile : system.Core;
            if (coreThere(other))
            {
                core = core == N64Core.ParaLLEl ? N64Core.Mupen : N64Core.ParaLLEl;
                why += "; that core is not on the box, so the other one is used";
                file = other;
            }
        }

        string? resolution = null;
        if (needs is not null && hardware is not null)
        {
            resolution = needs.ResolutionFor(N64Systems.Id, needs.TierFor(hardware.Gpu));
        }

        return new N64Plan(core, file, why, Factor(resolution));
    }
}

/// <summary>
/// What a Nintendo 64 game needs besides the usual settings so a family never meets a menu, ParaLLEl's, Mupen's or RetroArch's: the core's
/// options (graphics plugin, picture size, the independent C-button layout the pad profiles are made for) in a file written fresh before every
/// launch, the Vulkan video driver for ParaLLEl, and a keyboard layout. Nothing is written for any other system.
/// </summary>
public static class N64Launch
{
    public const string CoreOptionsFileName = "n64-core-options.opt";

    public static string CoreOptionsFile(GamesPaths games) => Path.Combine(games.RunDir, CoreOptionsFileName);

    /// <summary>
    /// The core options. Both cores are put in their "independent C-button" layout: the C buttons, Z, L and R are then plain RetroPad buttons (see
    /// <see cref="ControllerPads.N64"/>), which is what lets any N64 button be moved to any place on the pad. ParaLLEl: its Vulkan RDP and
    /// RSP. Mupen: GLideN64 on OpenGL with the high-level RSP, no threaded renderer (it adds input lag).
    /// </summary>
    public static string CoreOptionsText(N64Plan plan)
    {
        var text = new StringBuilder();
        var factor = plan.Resolution.ToString(CultureInfo.InvariantCulture);
        if (plan.Core == N64Core.ParaLLEl)
        {
            text.Append("parallel-n64-gfxplugin = \"parallel\"\n");
            text.Append("parallel-n64-rspplugin = \"parallel\"\n");
            // The core offers 1x, 2x, 4x and 8x.
            var steps = plan.Resolution >= 8 ? 8 : plan.Resolution >= 4 ? 4 : plan.Resolution >= 2 ? 2 : 1;
            text.Append("parallel-n64-parallel-rdp-upscaling = \"").Append(steps.ToString(CultureInfo.InvariantCulture)).Append("x\"\n");
            text.Append("parallel-n64-alt-map = \"enabled\"\n");
        }
        else
        {
            text.Append("mupen64plus-rdp-plugin = \"gliden64\"\n");
            text.Append("mupen64plus-rsp-plugin = \"hle\"\n");
            text.Append("mupen64plus-EnableNativeResFactor = \"").Append(factor).Append("\"\n");
            text.Append("mupen64plus-ThreadedRenderer = \"False\"\n");
            text.Append("mupen64plus-alt-map = \"True\"\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// The keyboard (and TV remote) layout, as RetroArch's player 1 keys: arrows are the d-pad, Enter is A, Backspace is B, Space is Start, Z is Z, Q and W are L and R,
    /// and J I K L are the C buttons (left, up, down, right). These replace the NES and SNES keys, because the cores read other RetroPad buttons.
    /// </summary>
    public static readonly (string Key, string Value)[] KeyboardKeys =
    [
        ("input_player1_b", "enter"),
        ("input_player1_y", "backspace"),
        ("input_player1_start", "space"),
        ("input_player1_l2", "z"),
        ("input_player1_select", "q"),
        ("input_player1_r2", "w"),
        ("input_player1_l", "j"),
        ("input_player1_x", "i"),
        ("input_player1_a", "k"),
        ("input_player1_r", "l"),
    ];

    /// <summary>Writes the options file (a game that can't get it never starts: false).</summary>
    public static bool Prepare(GamesPaths games, N64Plan plan)
    {
        try
        {
            Directory.CreateDirectory(games.RunDir);
            File.WriteAllText(CoreOptionsFile(games), CoreOptionsText(plan));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Takes away what an earlier Nintendo 64 launch left in the run folder.</summary>
    public static void Clear(GamesPaths games)
    {
        try
        {
            if (File.Exists(CoreOptionsFile(games)))
            {
                File.Delete(CoreOptionsFile(games));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Works out, for a game about to start, which core plays it (see <see cref="N64Cores.Plan"/>) from what this box is: the hardware result, the data files and the cores on the box.</summary>
public sealed class N64PlanSource(GamesPaths games, AppsPaths apps, HardwareService hardware, Func<SystemNeeds?> needs, Func<IReadOnlyList<GameSystem>> systems)
{
    /// <summary>Null for a game that is not a Nintendo 64 game.</summary>
    public N64Plan? Plan(GameEntry game)
    {
        if (!N64Systems.IsN64(game))
        {
            return null;
        }

        // Read each time: the config folder's list can change between two games, and the files are tiny.
        var list = N64GameList.Load(games.N64ImageGamesFile, games.N64GamesFile);
        var profile = hardware.Current;
        var system = systems().FirstOrDefault(s => s.Id == N64Systems.Id);
        return N64Cores.Plan(game, system, profile?.Board, profile, needs(), list, file => File.Exists(Path.Combine(apps.CoresDir, file)));
    }
}
