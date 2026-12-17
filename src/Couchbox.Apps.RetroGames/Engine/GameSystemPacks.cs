namespace Couchbox.Launcher.Apps;

/// <summary>What a pack needs from the app to make its engine.</summary>
public sealed record PackContext(IServiceProvider Services, GamesPaths Games, AppsPaths Apps, ControllerMapStore PadMaps);

/// <summary>
/// One group of systems Retro Games plays and the runner that plays them (0.6.50, Retro Games 1.2). A Retro Games update adds a system by adding a
/// pack: its systems and file extensions, its engine (<see cref="IGameEngine"/>: the program and its settings), its controller pictures, its hardware
/// rating rows and, in the piece's app.json, the emulator it needs installed. Nothing in Couchbox lists systems.
/// </summary>
public interface IGameSystemPack
{
    string Id { get; }

    /// <summary>The cartridge-style systems of the pack, in the order of the filter chips.</summary>
    IReadOnlyList<GameSystem> Systems { get; }

    /// <summary>The Arcade "system" (a pack of its own); null for every other pack.</summary>
    GameSystem? Arcade => null;

    /// <summary>The controller pictures of the pack's systems (Controller map); a system without one has no map.</summary>
    IReadOnlyList<SystemPad> Pads => [];

    /// <summary>The pack's hardware rating rows ({"systems":{...}}), merged into the Systems data; null for none.</summary>
    string? NeedsJson => null;

    IGameEngine CreateEngine(PackContext context);
}

/// <summary>The built-in pack: NES, SNES, Nintendo 64 and Arcade through RetroArch, exactly as they were in the Store list of the image.</summary>
public sealed class RetroArchPack : IGameSystemPack
{
    public string Id => RetroArchEngine.EngineId;

    public IReadOnlyList<GameSystem> Systems { get; } =
    [
        new("nes", "NES", [".nes"], "fceumm_libretro.so"),
        new("snes", "SNES", [".sfc", ".smc"], "snes9x_libretro.so"),
        new("n64", "Nintendo 64", [".z64", ".n64", ".v64"], "parallel_n64_libretro.so", "mupen64plus_next_libretro.so"),
    ];

    public GameSystem? Arcade { get; } = new("arcade", "Arcade", [], "mame2010_libretro.so");

    public string? NeedsJson => EmbeddedText("systems-needs.json");

    public IGameEngine CreateEngine(PackContext context) =>
        new RetroArchEngine(context.Apps, context.PadMaps, game => context.Services.GetService(typeof(N64PlanSource)) is N64PlanSource source ? source.Plan(game) : null);

    internal static string? EmbeddedText(string name)
    {
        using var stream = typeof(RetroArchPack).Assembly.GetManifestResourceStream(name);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>
/// The packs of this Retro Games version, in order: the built-in RetroArch pack, then every other class in this app's assembly that implements
/// <see cref="IGameSystemPack"/> (by id). A Retro Games update that adds a system adds its pack class; nothing else has to list it.
/// </summary>
public static class GameSystemPacks
{
    public static IReadOnlyList<IGameSystemPack> All { get; } = Discover(typeof(GameSystemPacks).Assembly);

    public static IReadOnlyList<IGameSystemPack> Discover(System.Reflection.Assembly assembly)
    {
        var packs = new List<IGameSystemPack> { new RetroArchPack() };
        foreach (var type in assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IGameSystemPack).IsAssignableFrom(t) && t != typeof(RetroArchPack) && t.GetConstructor(Type.EmptyTypes) is not null)
            .OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            if (Activator.CreateInstance(type) is IGameSystemPack pack && packs.All(p => p.Id != pack.Id))
            {
                packs.Add(pack);
            }
        }

        return packs;
    }
}

/// <summary>The systems every pack brings, put together for the library, tidy-up and Systems page.</summary>
public sealed class RetroGamesSystems(IReadOnlyList<IGameSystemPack> packs)
{
    public IReadOnlyList<IGameSystemPack> Packs => packs;

    /// <summary>Cartridge systems of every pack, in order.</summary>
    public IReadOnlyList<GameSystem> Systems { get; } = [.. packs.SelectMany(p => p.Systems)];

    public GameSystem? Arcade { get; } = packs.Select(p => p.Arcade).FirstOrDefault(a => a is not null);
}

/// <summary>The hardware rating rows of every pack, for the Systems data.</summary>
public sealed class RetroGamesNeeds(RetroGamesSystems systems) : ISystemNeedsSource
{
    // One document per pack would need merging here; packs' rows are merged by system id by SystemNeeds.Load, so the packs are joined into one object.
    public string? NeedsJson => Merge(systems.Packs.Select(p => p.NeedsJson));

    public static string? Merge(IEnumerable<string?> documents)
    {
        var rows = new System.Text.Json.Nodes.JsonObject();
        foreach (var text in documents.Where(d => !string.IsNullOrWhiteSpace(d)))
        {
            try
            {
                if (System.Text.Json.Nodes.JsonNode.Parse(text!, documentOptions: new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true }) is System.Text.Json.Nodes.JsonObject { } doc
                    && doc["systems"] is System.Text.Json.Nodes.JsonObject systemRows)
                {
                    foreach (var (id, row) in systemRows.ToList())
                    {
                        systemRows.Remove(id);
                        rows[id] = row;
                    }
                }
            }
            catch (System.Text.Json.JsonException)
            {
            }
        }

        var root = new System.Text.Json.Nodes.JsonObject { ["version"] = 1, ["systems"] = rows };
        return root.ToJsonString();
    }
}

/// <summary>Serves the box art pictures on the launcher's own page (GET /games-art/KEY).</summary>
public sealed class GameArtEndpoints : IAppEndpoints
{
    public void Map(IEndpointRouteBuilder app) => GameArtEndpoint.Map(app);
}
