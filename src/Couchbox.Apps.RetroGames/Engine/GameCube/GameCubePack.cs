namespace Couchbox.Launcher.Apps;

public static class GameCubeSystems
{
    public const string Id = "gc";

    /// <summary>The disc image file types standalone Dolphin plays (and tidy-up extracts out of a .zip or .7z, which Dolphin cannot open).</summary>
    public static readonly string[] DiscExtensions = [".iso", ".rvz", ".gcz", ".ciso"];

    public static bool IsDiscFile(string fileName) =>
        DiscExtensions.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase);

    public static bool IsGameCube(GameEntry? game) => game is not null && game.SystemId == Id;
}

/// <summary>
/// The starting GameCube layout for each kind of controller (see <see cref="N64Layouts"/> for how a kind is told). The standard layout is Mark's Xbox pad: A on the bottom
/// button, B on the left one, X on the right one, Y on the top one, Z on the right bumper, L and R on the triggers (analog), Start on Start; the same places hold on a
/// PlayStation, 8BitDo or generic pad. A Switch Pro-style pad starts with Nintendo's own A (right) and B (bottom), X on top and Y on the left.
/// </summary>
public static class GameCubeLayouts
{
    private static readonly IReadOnlyDictionary<string, string> NintendoPlaces = new Dictionary<string, string>
    {
        ["a"] = "right",
        ["b"] = "bottom",
        ["x"] = "top",
        ["y"] = "left",
    };

    public static IReadOnlyDictionary<string, string>? For(string? layout) => layout == N64Layouts.Nintendo ? NintendoPlaces : null;
}

/// <summary>
/// GameCube in Retro Games 1.3: games (.iso, .rvz, .gcz, .ciso) played by standalone Dolphin (<see cref="DolphinEngine"/>), the GameCube page of the Controller
/// map, and the Systems page row (systems-needs-gc.json). The Dolphin program comes from the piece's app.json ("emulators": the Flathub build pinned to a tested commit).
/// </summary>
public sealed class GameCubePack : IGameSystemPack
{
    public string Id => DolphinConfig.EngineId;

    public IReadOnlyList<GameSystem> Systems { get; } =
    [
        new(GameCubeSystems.Id, "GameCube", [.. GameCubeSystems.DiscExtensions], "dolphin", null, DolphinConfig.EngineId),
    ];

    /// <summary>The GameCube page of the Controller map (one shared picture and set of buttons: the engine writes Dolphin's profile from it).</summary>
    public static SystemPad GamePad { get; } = BuildPad();

    public IReadOnlyList<SystemPad> Pads { get; } = [GamePad];

    public string? NeedsJson => RetroArchPack.EmbeddedText("systems-needs-gc.json");

    public IGameEngine CreateEngine(PackContext context) =>
        new DolphinEngine(context.Apps, context.PadMaps, () => Resolution(context.Services));

    /// <summary>The picture size the Systems page suggests for this box ("2x" on a good graphics card), 1 until the hardware has been checked.</summary>
    private static int Resolution(IServiceProvider services)
    {
        try
        {
            var hardware = services.GetService(typeof(Couchbox.Launcher.Hardware.HardwareService)) as Couchbox.Launcher.Hardware.HardwareService;
            var needs = (services.GetService(typeof(Couchbox.Launcher.Hardware.SystemNeedsLoader)) as Couchbox.Launcher.Hardware.SystemNeedsLoader)?.Load();
            if (hardware?.Current is { } profile && needs is not null)
            {
                return N64Cores.Factor(needs.ResolutionFor(GameCubeSystems.Id, needs.TierFor(profile.Gpu)));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
        }

        return 1;
    }

    private static SystemButton Round(string id, string label, int retro, string position, double x, double y, string art, string focus) =>
        new(id, label, retro, position, x, y, false, art, focus, null);

    private static SystemButton Wide(string id, string label, int retro, string position, double x, double y, string art, string focus) =>
        new(id, label, retro, position, x, y, true, art, focus, null);

    private static SystemPad BuildPad() => new(
        GameCubeSystems.Id,
        "GameCube",
        GameCubePadArt.ViewBox,
        GameCubePadArt.Picture,
        GameCubePadArt.Defs,
        [
            Wide("l", "L", 5, "lt", 400, 200, GameCubePadArt.L, GameCubePadArt.LFocus),
            Wide("z", "Z", 7, "rb", 1025, 215, GameCubePadArt.Z, GameCubePadArt.ZFocus),
            Wide("r", "R", 6, "rt", 1650, 200, GameCubePadArt.R, GameCubePadArt.RFocus),
            Round("y", "Y", 3, "top", 1570, 400, GameCubePadArt.Y, GameCubePadArt.YFocus),
            Round("x", "X", 2, "right", 1800, 600, GameCubePadArt.X, GameCubePadArt.XFocus),
            Round("start", "Start", 4, "start", 1025, 520, GameCubePadArt.Start, GameCubePadArt.StartFocus),
            Round("a", "A", 0, "bottom", 1560, 640, GameCubePadArt.A, GameCubePadArt.AFocus),
            Round("b", "B", 1, "left", 1340, 780, GameCubePadArt.B, GameCubePadArt.BFocus),
        ],
        EntryId: "a")
    {
        Layouts = GameCubeLayouts.For,
    };
}
